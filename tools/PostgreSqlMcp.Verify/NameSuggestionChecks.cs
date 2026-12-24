// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PostgreSqlMcp.Verify;

/// <summary>Wrong column and table names report the real names, and nothing uncertain, invisible or late.</summary>
internal static class NameSuggestionChecks
{
    private const string Database = "tenant_names";
    private const string WrongColumn = "select f.id from feature f";
    private const string CrowdedDatabase = "tenant_crowded_names";

    public static async Task RunAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture, string connection)
    {
        await fixture.SqlAsync("postgres", $"CREATE DATABASE {Database};");
        await fixture.SqlAsync(Database, """
            CREATE EXTENSION pg_stat_statements;
            CREATE TABLE feature(feature_id integer DEFAULT 4242, title text, hidden_column text);
            COMMENT ON TABLE feature IS 'sensitive-comment';
            INSERT INTO feature VALUES (1, 'sensitive-row', 'x');
            CREATE TABLE task(task_id integer, feature_id integer);
            CREATE TABLE vault(vault_id integer);
            CREATE SCHEMA work;
            CREATE VIEW work.timesheet AS SELECT 1 AS hours;
            CREATE SCHEMA closed;
            CREATE TABLE closed.feature_closed(id integer);
            CREATE FUNCTION fail_inside() RETURNS integer LANGUAGE plpgsql AS $fn$BEGIN RETURN (SELECT f.id FROM feature f); END$fn$;
            CREATE FUNCTION fail_inside_table() RETURNS integer LANGUAGE plpgsql AS $fn$BEGIN RETURN (SELECT 1 FROM featur); END$fn$;
            SELECT format('CREATE TABLE wide(%s)', string_agg('column_' || n || ' integer', ',' ORDER BY n)) FROM generate_series(1, 130) n \gexec
            GRANT USAGE ON SCHEMA work TO mcp_reader;
            GRANT SELECT (feature_id, title) ON feature TO mcp_reader;
            GRANT SELECT ON task, wide, work.timesheet, closed.feature_closed TO mcp_reader;
            """);
        var names = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { n = connection + Database })
        };
        await using McpClient client = await McpClient.StartAsync(command, names);

        await client.OkAsync("execute_sql", new { database = "n", sql = "SELECT feature_id FROM feature" });
        Check.That(await LookupsAsync(fixture) == 0, "A successful query ran a name lookup.");

        await VerifyColumnsAsync(client);
        await VerifyRelationsAsync(client);
        await VerifyCrowdedCatalogAsync(client, fixture);
        Check.That(await LookupsAsync(fixture) > 0, "The lookup counter does not see lookups, so it cannot prove their absence.");
        await VerifyFailedLookupsAsync(client, fixture);
        await client.StopAsync();
        Console.WriteLine("PASS real names for wrong columns and tables, privileges, limits, routine errors and failed lookups");
    }

    private static async Task VerifyColumnsAsync(McpClient client)
    {
        const string feature = """[{"schema":"public","table":"feature","columns":["feature_id","title"],"truncated":false}]""";
        const string task = """[{"schema":"public","table":"task","columns":["task_id","feature_id"],"truncated":false}]""";
        const string both = """[{"schema":"public","table":"feature","columns":["feature_id","title"],"truncated":false},{"schema":"public","table":"task","columns":["task_id","feature_id"],"truncated":false}]""";

        JsonNode example = await FailAsync(client, "execute_sql", new { database = "n", sql = WrongColumn }, "42703");
        CheckOriginal(example);
        Check.That(example["available_columns"]?["truncated"]?.Flag() == false, "Real columns were not offered, or a complete table list was reported as cut.");

        foreach ((object arguments, string expected) in new (object, string)[]
        {
            (new { database = "n", sql = WrongColumn }, feature),
            (new { database = "n", sql = WrongColumn, limit = 5, offset = 10 }, feature),
            (new { database = "n", sql = WrongColumn, read_only = true }, feature),
            (new { database = "n", sql = "select feature.id from feature" }, feature),
            (new { database = "n", sql = "select id from feature f join task t on t.feature_id = f.feature_id" }, both),
            (new { database = "n", sql = "select t.id from feature f join task t on t.feature_id = f.feature_id" }, task),
            (new { database = "n", sql = "select f.title from feature f where f.id = $1", parameters = new[] { 1 } }, feature),
            (new { database = "n", sql = "update feature set nme = 'x'" }, feature),
            (new { database = "n", sql = "insert into feature (nme) values ('x')" }, feature),
            // The role cannot see vault, so only the other table is listed.
            (new { database = "n", sql = "select id from feature f, vault v" }, feature)
        })
        {
            JsonNode error = await FailAsync(client, "execute_sql", arguments, "42703");
            Check.Equal(error["available_columns"]?["tables"], JsonNode.Parse(expected), "Wrong columns were offered for a wrong column name.");
            Check.Confidential(error.ToJsonString(), "sensitive-", "hidden_column", "vault_id", "4242");
        }
        JsonNode explained = await FailAsync(client, "explain_query", new { database = "n", sql = WrongColumn }, "42703");
        Check.Equal(explained["available_columns"]?["tables"], JsonNode.Parse(feature), "explain_query did not offer the real columns.");

        JsonNode wide = (await FailAsync(client, "execute_sql", new { database = "n", sql = "select w.id from wide w" }, "42703"))["available_columns"]!["tables"]![0]!;
        Check.That(wide["columns"].Array().Count == 100 && wide["columns"]![0].Text() == "column_1" && wide["truncated"].Flag(), "A wide table was not cut at the maximum or did not say so.");

        foreach (string sql in new[]
        {
            "with c as (select feature_id from feature) select c.id from c",
            "with c as (select feature_id from feature) select c.id from c join task t on true",
            "select s.id from (select feature_id from feature) s",
            "select s.id from (select feature_id from feature) s join task t on true",
            "select id from (select feature_id from feature) s",
            "select v.id from vault v",
            "select fail_inside()"
        })
            CheckNoNames(await FailAsync(client, "execute_sql", new { database = "n", sql }, "42703"), "Columns were offered without a certain, visible table.");
    }

    private static async Task VerifyRelationsAsync(McpClient client)
    {
        JsonNode example = await FailAsync(client, "execute_sql", new { database = "n", sql = "select * from featur" }, "42P01");
        Check.Equal(example["similar_relations"], JsonNode.Parse("""{"relations":[{"schema":"public","name":"feature"}],"truncated":false}"""), "A similar table was not offered.");
        Check.That(example["position"].Int() == 15 && example["server_message"].Text() == "relation \"featur\" does not exist"
            && example["message"].Text().StartsWith("A referenced relation does not exist", StringComparison.Ordinal), "The original wrong-table error changed.");

        // The table exists, but in a schema outside the search path.
        foreach (string tool in new[] { "execute_sql", "explain_query" })
            Check.Equal((await FailAsync(client, tool, new { database = "n", sql = "select * from timesheet" }, "42P01"))["similar_relations"]?["relations"],
                JsonNode.Parse("""[{"schema":"work","name":"timesheet"}]"""), $"{tool} did not offer the view's schema.");

        // Nothing similar; similar but no privilege on the table; similar but no privilege on its schema; a missing alias, not a relation.
        foreach (string sql in new[] { "select * from qqqqqqq", "select * from vaul", "select * from feature_closd", "select x.title from feature f", "select fail_inside_table()" })
        {
            JsonNode error = await FailAsync(client, "execute_sql", new { database = "n", sql }, "42P01");
            Check.Confidential(error["similar_relations"]?.ToJsonString() ?? "", "vault", "closed");
            if (sql != "select * from feature_closd") CheckNoNames(error, "Tables were offered for a name without a visible similar table.");
        }
    }

    /// <summary>
    /// The lookup reads at most 5000 candidates. The match is created after more unlike tables than that, so a read in
    /// catalog order stops before it.
    /// </summary>
    private static async Task VerifyCrowdedCatalogAsync(McpClient client, PostgresFixture fixture)
    {
        await fixture.SqlAsync("postgres", $"CREATE DATABASE {CrowdedDatabase};");
        // Committed in parts: one transaction would need more locks than the server's default allows.
        await fixture.SqlAsync(CrowdedDatabase, """
            DO $do$BEGIN
                FOR n IN 1..5100 LOOP
                    EXECUTE format('CREATE TABLE archived_measurement_%s()', n);
                    EXECUTE format('GRANT SELECT ON archived_measurement_%s TO mcp_reader', n);
                    IF n % 500 = 0 THEN COMMIT; END IF;
                END LOOP;
            END$do$;
            CREATE TABLE invoice_line();
            GRANT SELECT ON invoice_line TO mcp_reader;
            """);
        long start = Stopwatch.GetTimestamp();
        JsonNode error = await FailAsync(client, "execute_sql", new { database = CrowdedDatabase, sql = "select * from invoice_lin" }, "42P01");
        long elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        // A lookup that exceeds its own time limit reports no names, so this also proves it stayed within it.
        Check.Equal(error["similar_relations"], JsonNode.Parse("""{"relations":[{"schema":"public","name":"invoice_line"}],"truncated":true}"""),
            $"The closest table was lost among more than 5000 others (call took {elapsed} ms).");
        await fixture.SqlAsync("postgres", $"DROP DATABASE {CrowdedDatabase} WITH (FORCE);");
        Console.WriteLine($"PASS closest table among more than 5000 others; the whole call took {elapsed} ms");
    }

    private static async Task VerifyFailedLookupsAsync(McpClient client, PostgresFixture fixture)
    {
        object wrong = new { database = "n", sql = WrongColumn };
        await fixture.SqlAsync(Database, "REVOKE SELECT ON pg_catalog.pg_attribute FROM PUBLIC;");
        JsonNode refused = await FailAsync(client, "execute_sql", wrong, "42703");
        await fixture.SqlAsync(Database, "GRANT SELECT ON pg_catalog.pg_attribute TO PUBLIC;");
        CheckOriginal(refused);
        CheckNoNames(refused, "A failed lookup still reported names.");
        Check.That((await FailAsync(client, "execute_sql", wrong, "42703"))["available_columns"] is not null, "Lookups did not recover after a failure.");

        // The caller's statement needs only cached namespace entries by now; the lookup scans the locked catalog and waits.
        await VerifyBlockedLookupAsync("SELECT pg_sleep(6);", minimumMilliseconds: 900);
        // The lookup's connection dies while it waits.
        await VerifyBlockedLookupAsync("""
            DO $do$BEGIN
                FOR attempt IN 1..600 LOOP
                    PERFORM pg_stat_clear_snapshot();
                    PERFORM pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'postgresql-sharp-mcp' AND wait_event_type = 'Lock';
                    EXIT WHEN FOUND;
                    PERFORM pg_sleep(0.01);
                END LOOP;
            END$do$;
            """, minimumMilliseconds: 0);

        async Task VerifyBlockedLookupAsync(string whileLocked, int minimumMilliseconds)
        {
            Task<ProcessResult> locker = fixture.SqlAsync(Database, $"BEGIN; LOCK TABLE pg_catalog.pg_namespace IN ACCESS EXCLUSIVE MODE; {whileLocked} COMMIT;");
            JsonNode error;
            long elapsed;
            // Calls succeed with names until the lock is held.
            do
            {
                long start = Stopwatch.GetTimestamp();
                error = await FailAsync(client, "execute_sql", wrong, "42703");
                elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            } while (error["available_columns"] is not null && !locker.IsCompleted);
            CheckOriginal(error);
            CheckNoNames(error, "The lookup was not interrupted, so this scenario proves nothing.");
            Check.That(elapsed >= minimumMilliseconds && elapsed < 2500, $"A blocked lookup took {elapsed} ms.");
            await locker;
            Check.That((await FailAsync(client, "execute_sql", wrong, "42703"))["available_columns"] is not null, "Lookups did not recover after an interruption.");
        }
    }

    private static async Task<JsonNode> FailAsync(McpClient client, string tool, object arguments, string state) =>
        (await client.FailsAsync(tool, arguments, "postgresql_error", state))["error"]!;

    private static void CheckOriginal(JsonNode error)
    {
        var original = new JsonObject();
        foreach ((string name, JsonNode? value) in error.AsObject())
            if (name != "available_columns") original[name] = value?.DeepClone();
        Check.Equal(original, JsonNode.Parse("""{"code":"postgresql_error","message":"A referenced column does not exist.","sql_state":"42703","position":8,"server_message":"column f.id does not exist"}"""),
            "The original wrong-column error changed.");
    }

    private static void CheckNoNames(JsonNode error, string description) =>
        Check.That(error["available_columns"] is null && error["similar_relations"] is null, description);

    private static async Task<int> LookupsAsync(PostgresFixture fixture)
    {
        ProcessResult result = await fixture.SqlAsync(Database, "SELECT 'lookups=' || count(*) FROM pg_stat_statements WHERE query LIKE '%has_column_privilege(c.oid%' AND query NOT LIKE '%lookups=%';");
        string line = result.Output.Split('\n').Select(static text => text.Trim()).Single(static text => text.StartsWith("lookups=", StringComparison.Ordinal));
        return int.Parse(line["lookups=".Length..], System.Globalization.CultureInfo.InvariantCulture);
    }
}
