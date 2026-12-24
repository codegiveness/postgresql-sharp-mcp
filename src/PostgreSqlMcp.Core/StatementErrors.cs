// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using Npgsql;

namespace PostgreSqlMcp.Core;

/// <summary>
/// Classifies PostgreSQL errors: a fixed summary per SQLSTATE, and server text only where PostgreSQL located it inside the
/// caller's own statement.
/// </summary>
public static class StatementErrors
{
    private const string StatementPositionKey = "postgresql-sharp-mcp:statement-position";
    private const string StatementKey = "postgresql-sharp-mcp:statement";
    private const string NameSuggestionsKey = "postgresql-sharp-mcp:name-suggestions";

    /// <summary>
    /// Exception filter for code that sends a caller's statement inside server-owned text: records PostgreSQL's
    /// 1-based cursor position relative to the caller's statement. Always returns false, so nothing is caught.
    /// PostgreSQL counts positions in characters, so the bound is the statement's code-point count, not its UTF-16 length.
    /// </summary>
    public static bool MarkStatementPosition(PostgresException ex, int prefixLength, string statement)
    {
        int position = ex.Position - prefixLength;
        if (position >= 1 && position <= statement.EnumerateRunes().Count())
        {
            ex.Data[StatementPositionKey] = position;
            ex.Data[StatementKey] = statement;
        }
        return false;
    }

    /// <summary>
    /// Position of a wrong column (42703) or relation (42P01) name that PostgreSQL found in the caller's own statement, otherwise
    /// null. An error raised inside a routine or internal query is not about the caller's names.
    /// </summary>
    internal static int? WrongNamePosition(PostgresException ex) =>
        ex.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable && IsDirect(ex) ? ex.Data[StatementPositionKey] as int? : null;

    /// <summary>Attaches real names to a wrong-name error, for <see cref="Describe"/> to report as added fields.</summary>
    internal static async Task AddNameSuggestionsAsync(PostgresException ex, SqlSession session, CancellationToken ct)
    {
        if (WrongNamePosition(ex) is { } position && ex.Data[StatementKey] is string statement)
            ex.Data[NameSuggestionsKey] = await NameSuggestions.FindAsync(session, ex.SqlState, statement, position, ct);
    }

    // Forwarded server text must be anchored to the caller's statement. Class 42 (syntax error or access rule violation)
    // text is forwarded only when PostgreSQL located it inside that statement (position) or it is a privilege error (42501,
    // which names the denied object), and only when neither a routine context (Where) nor an internal query (InternalQuery,
    // e.g. SPI inside query_to_xml) is set. Errors raised while executing, such as current_setting(col), col::regclass or
    // col::regrole, carry no statement position and echo row values, so they stay withheld; so does every other class.
    // The constraint name of class 23 errors is subject to the same routine/internal-query exclusion.
    internal static ToolError Describe(PostgresException ex, bool unrestricted)
    {
        int? position = ex.Data[StatementPositionKey] as int?;
        bool direct = IsDirect(ex);
        bool statementText = direct && ex.SqlState.StartsWith("42", StringComparison.Ordinal) && (position is not null || ex.SqlState == "42501");
        string? constraint = direct && ex.SqlState.StartsWith("23", StringComparison.Ordinal) ? ex.ConstraintName : null;
        var names = ex.Data[NameSuggestionsKey] as SuggestedNames;
        return new(ex.SqlState == "57014" ? "timeout" : "postgresql_error", Summary(ex.SqlState, statementText, unrestricted), ex.SqlState, position,
            statementText ? ToolError.Clip(ex.MessageText, 512) : null,
            statementText && ex.Hint is { Length: > 0 } hint ? ToolError.Clip(hint, 512) : null,
            constraint is null ? null : ToolError.Clip(constraint, 128), names?.Columns, names?.Relations);
    }

    private static bool IsDirect(PostgresException ex) => string.IsNullOrEmpty(ex.Where) && string.IsNullOrEmpty(ex.InternalQuery);

    // MessageText and Hint can contain values even when IncludeErrorDetail is disabled, so the summary never quotes them.
    private static string Summary(string sqlState, bool serverTextReturned, bool unrestricted) => sqlState switch
    {
        "57014" => "PostgreSQL canceled the operation (statement timeout or cancellation).",
        "42501" => "The configured PostgreSQL role does not have permission for this operation.",
        // Tell the agent whether retrying as a write can work on this server at all.
        "25006" => unrestricted
            ? "PostgreSQL rejected a write in a READ ONLY transaction. If a write is intended, retry execute_sql with read_only=false; the target database must also accept writes (not a standby)."
            : "PostgreSQL rejected a write in a READ ONLY transaction. This server is in restricted access mode and refuses writes.",
        "25001" => "PostgreSQL rejected a transaction setting change after the transaction became active.",
        "28P01" or "28000" => "PostgreSQL authentication failed. Check the configured credentials and authentication policy.",
        "3D000" => "The configured PostgreSQL database does not exist.",
        "42601" => "PostgreSQL rejected the SQL syntax. Check the statement using the returned SQLSTATE.",
        "42P01" => "A referenced relation does not exist or is not visible in the current search path.",
        "42703" => "A referenced column does not exist.",
        "42883" => "No matching PostgreSQL function or operator was found. Check argument types and search path.",
        "08P01" => "PostgreSQL rejected the request as a protocol violation. With parameters, supply a value for every $n placeholder in the statement.",
        "42P18" => "PostgreSQL could not determine a parameter's data type. Cast the placeholder, for example $1::int or $1::text. Supplying more values than the highest $n used, or leaving a $n number unused, also causes this: supply exactly the values the statement references.",
        "22P02" => "A value has invalid syntax for its PostgreSQL type. Check input values and casts.",
        "22003" => "A numeric value is outside the PostgreSQL type's range.",
        "22012" => "PostgreSQL rejected division by zero.",
        "23502" => "The operation violates a NOT NULL constraint.",
        "23503" => "The operation violates a foreign key constraint.",
        "23505" => "The operation violates a unique constraint.",
        "23514" => "The operation violates a check constraint.",
        "40001" => "PostgreSQL could not serialize the transaction.",
        "40P01" => "PostgreSQL detected a deadlock and aborted the transaction.",
        "55P03" => "PostgreSQL could not acquire a required lock.",
        "53300" => "PostgreSQL has no available connection slots.",
        "57P01" or "57P02" or "57P03" => "PostgreSQL is shutting down or is not ready to accept connections.",
        _ => serverTextReturned
            ? "PostgreSQL rejected the operation. See server_message and the SQLSTATE."
            : "PostgreSQL rejected the operation. Use the SQLSTATE to investigate; server-provided message and hint are withheld because they may contain sensitive values."
    };
}
