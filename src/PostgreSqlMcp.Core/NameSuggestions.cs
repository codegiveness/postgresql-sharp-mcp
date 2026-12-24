// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Data;
using System.Text.Json;
using Npgsql;

namespace PostgreSqlMcp.Core;

public sealed record TableColumns(string Schema, string Table, IReadOnlyList<string> Columns, bool Truncated);
public sealed record AvailableColumns(IReadOnlyList<TableColumns> Tables, bool Truncated);
public sealed record SimilarRelation(string Schema, string Name);
public sealed record SimilarRelations(IReadOnlyList<SimilarRelation> Relations, bool Truncated);

/// <summary>What a lookup found: columns for a wrong column name, relations for a wrong relation name, or neither.</summary>
internal sealed record SuggestedNames(AvailableColumns? Columns, SimilarRelations? Relations);

/// <summary>
/// Real names for a wrong column (42703) or relation (42P01) in a caller's statement. The catalog queries return only
/// identifiers the connected role has a privilege on, never data, defaults or comments.
/// </summary>
internal static class NameSuggestions
{
    public const int ServerTimeoutMilliseconds = 1000;
    public const int ClientTimeoutMilliseconds = 1500;
    public const int MaxTables = 8;
    public const int MaxColumnsPerTable = 100;
    public const int MaxRelations = 10;
    private const int MaxCandidates = 5000;
    private const int MaxNameBytes = 4096;

    // A candidate table that already has the "wrong" column proves the statement was misread, so nothing is returned then.
    // Privileges are checked per column: a role may see only part of a table.
    private const string ColumnsSql = """
        SELECT r.position::int, n.nspname::text, c.relname::text, a.attname
        FROM pg_catalog.unnest($1::text[]) WITH ORDINALITY AS r(name, position)
        JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(r.name)
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace AND pg_catalog.has_schema_privilege(n.oid, 'USAGE')
        CROSS JOIN LATERAL (
            SELECT attname::text, attnum FROM pg_catalog.pg_attribute
            WHERE attrelid = c.oid AND attnum > 0 AND NOT attisdropped
                AND pg_catalog.has_column_privilege(c.oid, attnum, 'SELECT,INSERT,UPDATE,REFERENCES')
            ORDER BY attnum LIMIT $3) a
        WHERE r.position <= $4 AND NOT EXISTS (
            SELECT 1 FROM pg_catalog.unnest($1::text[]) AS x(name)
            WHERE pg_catalog.to_regclass(x.name) IS NULL OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_attribute
                WHERE attrelid = pg_catalog.to_regclass(x.name) AND attname = $2::text AND NOT attisdropped))
        ORDER BY r.position, a.attnum
        """;

    // Partitions are left out: they repeat their parent's name. System schemas are read only for a system-looking name.
    // The order makes the limit drop the names least likely to match: the difference in length is the least possible edit
    // distance. A match found only by containment ("feature" in "project_feature") differs more and can still be dropped.
    private const string RelationsSql = """
        SELECT n.nspname::text, c.relname::text
        FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r','p','v','m','f') AND NOT c.relispartition
            AND CASE WHEN n.nspname IN ('pg_catalog','information_schema') THEN $1::boolean ELSE n.nspname !~ '^pg_' END
            AND pg_catalog.has_schema_privilege(n.oid, 'USAGE')
            AND (pg_catalog.has_table_privilege(c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')
                OR pg_catalog.has_any_column_privilege(c.oid, 'SELECT,INSERT,UPDATE,REFERENCES'))
        ORDER BY pg_catalog.abs(pg_catalog.length(c.relname::text) - pg_catalog.length($3::text)), c.relname, n.nspname
        LIMIT $2
        """;

    /// <summary>Runs the lookup that fits the error, if the statement identifies its subject. Returns nothing when there is nothing certain to add.</summary>
    public static async Task<SuggestedNames> FindAsync(SqlSession session, string sqlState, string statement, int position, CancellationToken ct)
    {
        if (sqlState == PostgresErrorCodes.UndefinedColumn)
            return new(StatementNames.FindColumn(statement, position) is { } column ? await ColumnsAsync(session, column, ct) : null, null);
        return new(null, StatementNames.FindRelation(statement, position) is { } relation ? await RelationsAsync(session, relation, ct) : null);
    }

    private static async Task<AvailableColumns?> ColumnsAsync(SqlSession session, ColumnReference wrong, CancellationToken ct)
    {
        var command = new NpgsqlBatchCommand(ColumnsSql);
        command.Parameters.Add(new() { Value = wrong.Relations.Select(relation => relation.Quoted).ToArray() });
        command.Parameters.Add(new() { Value = wrong.Column });
        command.Parameters.Add(new() { Value = MaxColumnsPerTable + 1 });
        command.Parameters.Add(new() { Value = MaxTables });
        var tables = new List<(string Schema, string Table, List<string> Columns)>();
        await using (SessionReader result = await session.ExecuteReaderAsync([command], CommandBehavior.Default, ct).ConfigureAwait(false))
        {
            int current = 0;
            while (await result.Reader.ReadAsync(ct).ConfigureAwait(false))
            {
                int table = result.Reader.GetInt32(0);
                if (table != current) tables.Add((result.Reader.GetString(1), result.Reader.GetString(2), []));
                current = table;
                tables[^1].Columns.Add(result.Reader.GetString(3));
            }
        }
        return Bound(tables, wrong.Relations.Count > MaxTables);
    }

    /// <summary>Applies the size limits; every table gets an equal share of the byte budget so one wide table cannot hide the others.</summary>
    internal static AvailableColumns? Bound(IReadOnlyList<(string Schema, string Table, List<string> Columns)> tables, bool truncated)
    {
        if (tables.Count == 0) return null;
        int share = MaxNameBytes / tables.Count;
        var bounded = new List<TableColumns>(tables.Count);
        foreach ((string schema, string table, List<string> columns) in tables)
        {
            int budget = share - JsonBytes(schema) - JsonBytes(table);
            int kept = 0;
            while (kept < columns.Count && kept < MaxColumnsPerTable && (budget -= JsonBytes(columns[kept])) >= 0) kept++;
            bounded.Add(new(schema, table, columns.GetRange(0, kept), kept < columns.Count));
        }
        return new(bounded, truncated);
    }

    private static int JsonBytes(string name) => JsonEncodedText.Encode(name).EncodedUtf8Bytes.Length + 3;

    private static async Task<SimilarRelations?> RelationsAsync(SqlSession session, RelationName wrong, CancellationToken ct)
    {
        var command = new NpgsqlBatchCommand(RelationsSql);
        command.Parameters.Add(new() { Value = wrong.Schema is "pg_catalog" or "information_schema" || wrong.Name.StartsWith("pg_", StringComparison.Ordinal) });
        command.Parameters.Add(new() { Value = MaxCandidates + 1 });
        command.Parameters.Add(new() { Value = wrong.Name });
        var candidates = new List<SimilarRelation>();
        await using (SessionReader result = await session.ExecuteReaderAsync([command], CommandBehavior.Default, ct).ConfigureAwait(false))
            while (await result.Reader.ReadAsync(ct).ConfigureAwait(false))
                candidates.Add(new(result.Reader.GetString(0), result.Reader.GetString(1)));
        bool incomplete = candidates.Count > MaxCandidates;
        return Rank(wrong, candidates, incomplete);
    }

    internal static SimilarRelations? Rank(RelationName wrong, IEnumerable<SimilarRelation> candidates, bool incomplete)
    {
        string name = Fold(wrong.Name);
        SimilarRelation[] ranked = [.. candidates.Select(candidate => (Candidate: candidate, Score: Score(name, Fold(candidate.Name))))
            .Where(item => item.Score >= 0)
            .OrderBy(item => item.Score)
            .ThenBy(item => item.Candidate.Schema != wrong.Schema)
            .ThenBy(item => item.Candidate.Schema, StringComparer.Ordinal)
            .ThenBy(item => item.Candidate.Name, StringComparer.Ordinal)
            .Select(item => item.Candidate)
            .Take(MaxRelations + 1)];
        if (ranked.Length == 0) return null;
        bool cut = ranked.Length > MaxRelations;
        return new(cut ? ranked[..MaxRelations] : ranked, cut || incomplete);
    }

    /// <summary>
    /// 0 for the same name (another schema or letter case), then the edit distance up to a third of the longer name, then
    /// containment of a name of four or more characters ("feature" in "project_feature"). -1 means not similar.
    /// </summary>
    private static int Score(string wrong, string candidate)
    {
        int shorter = Math.Min(wrong.Length, candidate.Length), longer = Math.Max(wrong.Length, candidate.Length);
        int limit = Math.Min(Math.Max(1, longer / 3), shorter - 1);
        if (longer - shorter <= limit || wrong == candidate)
        {
            int distance = Distance(wrong, candidate);
            if (distance == 0 || distance <= limit) return distance;
        }
        bool contains = shorter >= 4 && (wrong.Contains(candidate, StringComparison.Ordinal) || candidate.Contains(wrong, StringComparison.Ordinal));
        return contains ? 100 + longer - shorter : -1;
    }

    private static int Distance(string a, string b)
    {
        Span<int> row = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int substitution = diagonal + (a[i - 1] == b[j - 1] ? 0 : 1);
                diagonal = row[j];
                row[j] = Math.Min(substitution, Math.Min(row[j], row[j - 1]) + 1);
            }
        }
        return row[b.Length];
    }

    // PostgreSQL limits both names to 63 bytes, so the comparison and its stack buffer stay small.
    private static string Fold(string name) => name.ToUpperInvariant();
}
