// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Nodes;

namespace PostgreSqlMcp.Verify;

internal static class Integration
{
    // server: a published self-contained executable to test instead of the framework-dependent build output.
    public static async Task RunAsync(string root, bool build = true, string? server = null)
    {
        if (build)
            await Processes.RunAsync(new("dotnet", "build", Path.Combine(root, "postgresql-sharp-mcp.slnx"), "-c", "Release"), timeout: 180);
        await using var fixture = new PostgresFixture();
        await fixture.StartAsync();
        Command command = server is null
            ? new("dotnet", Path.Combine(root, "src", "PostgreSqlMcp", "bin", "Release", "net11.0", "PostgreSqlMcp.dll"))
            : new(server);
        string connection = $"Host=127.0.0.1;Port={fixture.Port};Username=mcp_reader;Password=reader-disposable;Database=";
        var targets = new Dictionary<string, string>
        {
            ["a"] = connection + "tenant_a",
            ["b"] = connection + "tenant_b",
            ["a_copy"] = $"Database=tenant_a;Password=reader-disposable;Username=mcp_reader;Port={fixture.Port};Host=127.0.0.1",
            ["denied"] = connection + "tenant_denied",
            ["missing"] = connection + "does_not_exist",
            ["bad_auth"] = connection.Replace("reader-disposable", "wrong", StringComparison.Ordinal) + "tenant_a",
            ["offline"] = "Host=127.0.0.1;Port=1;Username=mcp_reader;Password=reader-disposable;Database=tenant_a;Timeout=1"
        };
        Dictionary<string, string> environment = Processes.CleanEnvironment();
        environment["POSTGRES_TARGETS"] = JsonSerializer.Serialize(targets);
        environment["POSTGRES_ACCESS_MODE"] = "restricted";
        environment["POSTGRES_POOL_SIZE"] = "2";
        environment["POSTGRES_MAX_CONCURRENT_CALLS"] = "8";
        environment["POSTGRES_MAX_RESULT_BYTES"] = "4096";
        environment["POSTGRES_MAX_CELL_CHARS"] = "256";
        environment["POSTGRES_MAX_ROWS"] = "50";
        environment["POSTGRES_QUERY_TIMEOUT"] = "3";
        environment["POSTGRES_LOG_LEVEL"] = "trace";
        await using (McpClient client = await McpClient.StartAsync(command, environment))
        {
            await VerifyToolsAsync(client);
            await VerifyPoolsAsync(client);
            await VerifyBoundariesAsync(client);
            await VerifyPaginationAsync(client);
            await VerifySqlAsync(client);
            await VerifyParametersAsync(client);
            await FuzzChecks.RunAsync(client);
            await VerifyCatalogAsync(client);
            await VerifyOperationsAsync(client, fixture);
            await VerifyPlansAsync(client);
            await client.StopAsync();
            Check.That(client.StandardError.Contains("Tool call failed: tool execute_sql, code postgresql_error, SQLSTATE 22P02, exception PostgresException", StringComparison.Ordinal),
                "A failed tool call was not logged with its code and SQLSTATE.");
            Check.Confidential(client.StandardError, "reader-disposable", "sensitive-error-marker", "sensitive-hint-marker", "sensitive-result-marker");
        }
        Console.WriteLine("PASS PostgreSQL error and trace-level request/result confidentiality");
        await ConnectionRetryChecks.RunAsync(command, environment, fixture, "Username=mcp_reader;Password=reader-disposable;Database=tenant_a");
        await NameSuggestionChecks.RunAsync(command, environment, fixture, connection);
        await VerifyWritesAsync(command, environment, fixture.Port);
        await VerifyConfigurationAsync(command, environment, targets, connection);
        await VerifySecurityWarningsAsync(command, environment, fixture);
        await TlsChecks.RunAsync(command, environment, "Username=mcp_reader;Password=reader-disposable;Database=postgres;Timeout=5");
        await VerifyDiscoveryAsync(command, environment, fixture, connection);
        await VerifyPoolCapacityAsync(command, environment, fixture, connection);
        await VerifyCancellationAsync(command, environment, fixture);
        await VerifyStatementsExtensionVersionsAsync(command, environment, fixture, connection);
        // Last: hardening revokes PUBLIC CONNECT on every fixture database.
        await DatabaseLockChecks.RunAsync(command, fixture);
        Console.WriteLine("ALL MCP INTEGRATION SCENARIOS PASSED");
    }

    private static async Task VerifyToolsAsync(McpClient client)
    {
        JsonArray tools = (await client.RequestAsync("tools/list", new { }))["result"]!["tools"].Array();
        string[] expected = ["list_databases", "list_schemas", "list_objects", "get_object_details", "execute_sql", "explain_query", "get_top_queries", "analyze_indexes", "analyze_db_health"];
        Check.That(tools.Select(tool => tool!["name"].Text()).ToHashSet().SetEquals(expected), "Incorrect shared nine-tool set.");
        string[] titles = ["List databases", "List schemas", "List objects", "Get object details", "Execute SQL", "Explain query", "Get top queries", "Analyze indexes", "Analyze database health"];
        foreach ((string name, string title) in expected.Zip(titles))
            Check.That(tools.Single(tool => tool!["name"].Text() == name)!["title"]?.Text() == title, $"The client was not told the title of {name}.");
        foreach (JsonNode? tool in tools)
        {
            // Restricted mode: no tool may advertise writes or destructive effects.
            Check.That(tool!["annotations"]!["readOnlyHint"].Flag() && !tool["annotations"]!["destructiveHint"].Flag(),
                $"Restricted mode advertised a writable tool: {tool["name"].Text()}.");
            Check.That(tool["inputSchema"]!["properties"]!.AsObject().All(property => property.Value?["description"]?.Text().Length > 0),
                $"Undocumented parameter on {tool["name"].Text()}.");
        }
        JsonNode executeSql = tools.Single(tool => tool!["name"].Text() == "execute_sql")!;
        Check.That(executeSql["description"].Text().Contains("restricted access mode", StringComparison.Ordinal)
            && !executeSql["description"].Text().Contains("allows writes", StringComparison.Ordinal),
            "Restricted-mode execute_sql description did not state that writes are refused.");
        Check.That(client.Initialization["instructions"].Text().Contains("Access mode: restricted", StringComparison.Ordinal)
            && client.Initialization["instructions"].Text().Contains("No database lock", StringComparison.Ordinal),
            "Server instructions did not describe restricted access without a database lock.");
        JsonNode listed = await client.OkAsync("list_databases", new { target = "a", limit = 2 });
        Check.That(listed["access_mode"].Text() == "restricted" && !listed["database_lock"].Flag(), "Explicit restricted access was not retained.");
        Check.That(Check.Rows((await client.OkAsync("list_databases"))["databases"]!).Single(row => row["is_current"].Flag())["name"].Text() == "tenant_a",
            "Default discovery did not select the ordinal-first profile when primary was absent.");
        var discovered = new List<string>();
        int offset = 0;
        do
        {
            JsonNode page = (await client.OkAsync("list_databases", new { target = "a", limit = 2, offset }))["databases"]!;
            discovered.AddRange(Check.Rows(page).Select(row => row["name"].Text()));
            if (page["next_offset"] is null) break;
            int next = page["next_offset"].Int();
            Check.That(next > offset, "Catalog pagination did not advance.");
            offset = next;
        } while (true);
        Check.That(discovered.SequenceEqual(discovered.Distinct().Order(StringComparer.Ordinal))
            && discovered.Contains("tenant_a") && discovered.Contains("tenant_b")
            && !discovered.Contains("tenant_denied") && !discovered.Contains("template0") && !discovered.Contains("template1"),
            "Live catalog pagination omitted accessible databases, included templates/denied databases, or repeated rows.");
        JsonNode missing = await client.RequestAsync("tools/call", new { name = "execute_sql", arguments = new { sql = "SELECT 1" } });
        Check.That(missing["error"] is not null || missing["result"]?["isError"]?.Flag() == true, "Missing database argument was accepted.");
        Console.WriteLine("PASS nine-tool contract, live catalog pagination and explicit restricted access");
    }

    private static async Task VerifyPoolsAsync(McpClient client)
    {
        (string Alias, Task<JsonNode> Task)[] requests = [.. Enumerable.Range(0, 24).Select(index =>
        {
            string alias = index % 2 == 0 ? "a" : "b";
            return (Alias: alias, Task: client.OkAsync("execute_sql", new
            {
                database = alias,
                sql = "SELECT current_database() AS db, value, pg_backend_pid() AS pid FROM marker CROSS JOIN LATERAL (SELECT pg_sleep(0.03)) s"
            }));
        })];
        JsonNode[] results = await Task.WhenAll(requests.Select(item => item.Task));
        var pids = new Dictionary<string, HashSet<int>> { ["a"] = [], ["b"] = [] };
        for (int index = 0; index < results.Length; index++)
        {
            string alias = requests[index].Alias;
            Dictionary<string, JsonNode?> row = Check.Rows(results[index]).Single();
            Check.That(results[index]["database"].Text() == alias && row["db"].Text() == (alias == "a" ? "tenant_a" : "tenant_b")
                && row["value"].Text() == (alias == "a" ? "A_ONLY" : "B_ONLY"), "Concurrent requests crossed database boundaries.");
            pids[alias].Add(row["pid"].Int());
        }
        Check.That(!pids["a"].Overlaps(pids["b"]) && pids.Values.All(set => set.Count <= 2), "Backend pools exceeded bounds or crossed targets.");
        JsonNode[] copies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.OkAsync("execute_sql", new
        {
            database = "a_copy",
            sql = "SELECT current_database(),value,pg_backend_pid() FROM marker"
        })));
        foreach (JsonNode result in copies)
        {
            JsonNode row = result["rows"]![0]!;
            Check.That(result["database"].Text() == "a_copy" && row[0].Text() == "tenant_a" && row[1].Text() == "A_ONLY" && pids["a"].Contains(row[2].Int()), "Equivalent aliases did not reuse the bounded pool.");
        }
        Console.WriteLine("PASS 24 concurrent alternating requests, per-target bounded pools and equivalent alias reuse");
    }

    private static async Task VerifyBoundariesAsync(McpClient client)
    {
        foreach ((string target, string code, string? state) in new (string, string, string?)[]
        {
            ("unconfigured", "postgresql_error", "3D000"), ("denied", "postgresql_error", "42501"),
            ("missing", "postgresql_error", "3D000"), ("bad_auth", "postgresql_error", "28P01"),
            ("offline", "connection_error", null)
        })
            await client.FailsAsync("execute_sql", new { database = target, sql = "SELECT 1" }, code, state);
        await client.FailsAsync("execute_sql", new { database = "tenant_a", target = "unconfigured", sql = "SELECT 1" }, "invalid_target");
        await client.FailsAsync("list_databases", new { target = "unconfigured" }, "invalid_target");
        await client.FailsAsync("list_databases", new { target = "offline" }, "connection_error");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT * FROM secret" }, "postgresql_error", "42501");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "b", sql = "SELECT value FROM marker" }))["rows"], ExpectedRows.BOnly, "Denied targets fell back to another database.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT id FROM scoped_rows ORDER BY id" }))["rows"], ExpectedRows.One, "RLS was bypassed.");
        Console.WriteLine("PASS unknown, denied, missing, bad-auth, offline targets, permissions and RLS");
    }

    private static async Task VerifyPaginationAsync(McpClient client)
    {
        foreach (string alias in new[] { "a", "b" })
        {
            var seen = new List<int>();
            int offset = 0;
            while (true)
            {
                JsonNode page = await client.OkAsync("execute_sql", new { database = alias, sql = "SELECT g FROM generate_series(1,11) g ORDER BY g", limit = 3, offset });
                seen.AddRange(page["rows"].Array().Select(static row => row![0].Int()));
                if (page["next_offset"] is null)
                {
                    Check.That(!page["truncated"].Flag(), "Final row page reported truncation.");
                    break;
                }
                Check.That(page["truncated"].Flag() && page["truncation_reason"].Text() == "row_limit", "Row limit did not report explicit truncation.");
                int next = page["next_offset"].Int();
                Check.That(next > offset, "Row pagination did not advance.");
                offset = next;
            }
            Check.That(seen.SequenceEqual(Enumerable.Range(1, 11)), "Pagination omitted or duplicated rows.");
        }
        const string byteSql = "SELECT g,g*2,g*3,g*4,g*5,g*6,g*7,g*8 FROM generate_series(1000000000::bigint,1000000500::bigint) g ORDER BY g";
        JsonNode bytes = await client.OkAsync("execute_sql", new { database = "a", sql = byteSql, limit = 50 });
        Check.That(bytes["truncated"].Flag() && bytes["truncation_reason"].Text() == "byte_limit", "Byte budget did not truncate explicitly.");
        JsonNode nextPage = await client.OkAsync("execute_sql", new { database = "a", sql = byteSql, limit = 50, offset = bytes["next_offset"].Int() });
        Check.That(nextPage["rows"]![0]![0].Long() == bytes["rows"].Array().Last()![0].Long() + 1, "Byte pagination omitted or repeated a row.");
        foreach (string expression in new[] { "repeat('x',100000)", "decode(repeat('61',100000),'hex')", "repeat('😀',1000)" })
        {
            JsonNode clipped = await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT " + expression + " AS value" });
            Check.Equal(clipped["clipped_cells"], new[] { new { row = 0, column = 0 } }, "Cell clipping coordinates were incorrect.");
            Check.That(clipped["rows"]![0]![0].Text().EnumerateRunes().Count() <= 256, "Clipped cell exceeded Unicode character budget.");
        }
        foreach ((string sql, string code) in new[] { ("SELECT ARRAY[1,2]", "unsupported_result_type"), ("SELECT interval '1 month'", "unsupported_result_value"), ("SELECT 1e100::numeric", "unsupported_result_value") })
            await client.FailsAsync("execute_sql", new { database = "a", sql }, code);
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT 1e100::numeric::text" }))["rows"], new[] { new[] { "1" + new string('0', 100) } }, "Explicit numeric text conversion changed the value.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT extract(month FROM interval '1 month')::integer" }))["rows"], ExpectedRows.One, "Explicit interval conversion changed the value.");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT 1", limit = 51 }, "invalid_limit");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT 1", offset = -1 }, "invalid_offset");
        Console.WriteLine("PASS row/byte pagination, text/binary/Unicode clipping, unsupported values and limits");
    }

    private static async Task VerifySqlAsync(McpClient client)
    {
        foreach (string sql in new[] { "SELECT 1; SELECT 2", "/*outer /*nested*/ */ COMMIT", "ROLLBACK", "SET transaction_read_only=off", "DO $$BEGIN END$$", "SELECT 'bad" })
            await client.FailsAsync("execute_sql", new { database = "a", sql }, "invalid_sql");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "WITH x AS (DELETE FROM marker RETURNING *) SELECT * FROM x" }, "postgresql_error");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT set_config('transaction_read_only','off',true)" }, "postgresql_error");
        JsonNode refused = await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ('BAD')", read_only = false }, "read_only");
        Check.That(refused["error"]!["message"].Text().Contains("restricted access mode", StringComparison.Ordinal), "Restricted write refusal did not name the access mode.");
        JsonNode readOnlyWrite = await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ('BAD')" }, "postgresql_error", "25006");
        Check.That(readOnlyWrite["error"]!["message"].Text().Contains("refuses writes", StringComparison.Ordinal), "Restricted read-only rejection suggested a write retry.");
        // Statement-level class 42 errors return PostgreSQL's text and a position relative to the caller's SQL, not the paging wrapper.
        JsonNode syntax = (await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT FROM WHERE" }, "postgresql_error", "42601"))["error"]!;
        Check.That(syntax["position"].Int() == 13 && syntax["server_message"].Text().Contains("syntax error", StringComparison.Ordinal),
            "Syntax error did not report its position in the submitted statement.");
        JsonNode column = (await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT missing_column FROM marker" }, "postgresql_error", "42703"))["error"]!;
        Check.That(column["position"].Int() == 8 && column["server_message"].Text().Contains("missing_column", StringComparison.Ordinal),
            "Undefined-column error did not name the column and its position.");
        JsonNode hinted = (await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT valu FROM marker" }, "postgresql_error", "42703"))["error"]!;
        Check.That(hinted["position"].Int() == 8 && hinted["server_hint"].Text().Contains("value", StringComparison.Ordinal),
            "Undefined-column hint was not returned.");
        JsonNode denied = (await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT * FROM pg_authid" }, "postgresql_error", "42501"))["error"]!;
        Check.That(denied["server_message"].Text().Contains("pg_authid", StringComparison.Ordinal), "Privilege error did not name the denied object.");
        // PostgreSQL counts positions in code points: an error in the paging wrapper must not map into the statement, even with non-BMP text.
        JsonNode wrapper = (await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT '\U0001F600\U0001F600' AS a WHERE" }, "postgresql_error", "42601"))["error"]!;
        Check.That(wrapper["position"] is null && wrapper["server_message"] is null, "Error located in the paging wrapper was mapped into the submitted statement.");
        JsonNode explained = (await client.FailsAsync("explain_query", new { database = "a", sql = "SELECT * FROM missing_relation" }, "postgresql_error", "42P01"))["error"]!;
        Check.That(explained["position"].Int() == 15 && explained["server_message"].Text().Contains("missing_relation", StringComparison.Ordinal),
            "explain_query did not map the error position past its EXPLAIN prefix.");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT pg_sleep(10)::text" }, "timeout");
        await client.FailsAsync("execute_sql", new { database = "a" }, "invalid_arguments");
        JsonNode mistyped = await client.FailsAsync("execute_sql", new { database = "a", sql = new { text = "sensitive-error-marker" } }, "invalid_arguments");
        Check.Confidential(mistyped.ToJsonString(), "sensitive-");
        JsonNode quoted = await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT $$a;b$$ AS d, E'escaped\\';still-string' AS e, 'ordinary;string' AS s; -- tail" });
        Check.Equal(quoted["rows"], ExpectedRows.QuotedValues, "Quoted SQL single-statement parsing changed values.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT value FROM marker" }))["rows"], ExpectedRows.AOnly, "Read-only protection changed fixture data.");
        // Class-42 errors raised while executing (current_setting, reg* input functions, SPI inside query_to_xml) echo row values; only
        // errors positioned in the caller's statement may forward server text.
        foreach ((string sql, string state) in new[] { ("SELECT CAST('sensitive-error-marker' AS integer)", "22P02"), ("SELECT app.fail_with_sensitive_diagnostic()", "P0001"),
            ("SELECT app.fail_with_sensitive_access_error()", "42501"),
            ("SELECT current_setting(v) FROM (VALUES ('sensitive-error-marker')) s(v)", "42704"),
            ("SELECT v::regclass FROM (VALUES ('sensitive-error-marker')) s(v)", "42P01"),
            ("SELECT v::regrole FROM (VALUES ('sensitive-error-marker')) s(v)", "42704"),
            ("SELECT query_to_xml(v,true,false,'') FROM (VALUES ('sensitive-error-marker')) s(v)", "42601") })
        {
            JsonNode diagnostic = await client.FailsAsync("execute_sql", new { database = "a", sql }, "postgresql_error", state);
            Check.Confidential(diagnostic.ToJsonString(), "sensitive-");
            Check.That(diagnostic["error"]?["hint"] is null && diagnostic["error"]?["server_hint"] is null && diagnostic["error"]?["server_message"] is null,
                "PostgreSQL message or hint leaked in error envelope.");
        }
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT 'sensitive-result-marker'" }))["rows"], ExpectedRows.SensitiveMarker, "Result confidentiality probe did not return the marker.");
        Console.WriteLine("PASS SQL guards, read-only DML/CTE protection, quoted literals, syntax errors and timeout");
    }

    private static async Task VerifyParametersAsync(McpClient client)
    {
        // Values are bound, never interpolated: a statement-shaped string comes back verbatim.
        const string hostile = "x'); DROP TABLE marker; -- \\ \"$1\"";
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT $1 AS v, '@named' AS literal", parameters = new object[] { hostile } }))["rows"],
            new[] { new[] { hostile, "@named" } }, "A bound string or literal @-text was altered.");
        // Untyped values take their type from context, like quoted literals; null and booleans bind as SQL values.
        Check.Equal((await client.OkAsync("execute_sql", new
        {
            database = "a",
            sql = "SELECT count(*)::int AS c, $3::int IS NULL AS n, $4::bool AS b FROM orders WHERE id > $1 AND id <= $2",
            parameters = new object?[] { 1, "3", null, true }
        }))["rows"], new[] { new object[] { 2, true, true } }, "Context-typed parameters returned the wrong rows.");
        JsonNode paged = await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT g FROM generate_series(1, $1::int) g ORDER BY g", parameters = new object[] { 5 }, limit = 2, offset = 2 });
        Check.That(Check.Rows(paged).Select(static row => row["g"]!.GetValue<int>()).SequenceEqual([3, 4]) && paged["next_offset"]!.GetValue<int>() == 4,
            "Parameterized pagination did not re-bind values for the next page.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT $1::jsonb->>'k' AS k", parameters = new object[] { "{\"k\":\"v\"}" } }))["rows"],
            ExpectedRows.JsonCastValue, "A JSON document passed as a string did not cast to jsonb.");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT $1", parameters = new object[] { new { k = 1 } } }, "invalid_parameters");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT $1", parameters = Enumerable.Repeat<object>(1, 257).ToArray() }, "invalid_parameters");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT $1, $2", parameters = new object[] { 1 } }, "postgresql_error", "08P01");
        // Surplus values and skipped placeholders leave a parameter untypeable, so PostgreSQL answers 42P18, not 08P01.
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT $1", parameters = new object[] { 1, 2 } }, "postgresql_error", "42P18");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT $2", parameters = new object[] { 1, 2 } }, "postgresql_error", "42P18");
        // Parameters do not bypass the read-only transaction.
        await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ($1)", parameters = new object[] { "BAD" } }, "postgresql_error", "25006");
        JsonNode plan = await client.OkAsync("explain_query", new { database = "a", sql = "SELECT * FROM orders WHERE id = $1", parameters = new object[] { 1 } });
        Check.That(plan["plan"]?["node_count"]?.GetValue<int>() >= 1, "explain_query did not plan a parameterized statement.");
        Console.WriteLine("PASS bound parameters: verbatim strings, context typing, NULL/boolean, re-bound pages, jsonb, limits, count mismatch, read-only and EXPLAIN");
    }

    private static async Task VerifyCatalogAsync(McpClient client)
    {
        IEnumerable<string> schemas = Check.Rows(await client.OkAsync("list_schemas", new { database = "a", prefix = "app" })).Select(static row => row["schema_name"].Text());
        Check.That(schemas.SequenceEqual(["app"]), "Schema prefix filter returned incorrect schemas.");
        var objects = Check.Rows(await client.OkAsync("list_objects", new { database = "a", schema = "public", type = "table", limit = 50 })).Select(static row => row["name"].Text()).ToHashSet();
        Check.That(objects.Contains("orders") && !objects.Contains("secret"), "Catalog object privilege filtering failed.");
        Check.Equal((await client.OkAsync("list_objects", new { database = "a", schema = "public' OR 1=1 --" }))["rows"], Array.Empty<int[]>(), "Schema filter accepted SQL injection.");
        var allObjects = new List<Dictionary<string, JsonNode?>>();
        int offset = 0;
        while (true)
        {
            JsonNode page = await client.OkAsync("list_objects", new { database = "a", schema = "app", limit = 2, offset });
            allObjects.AddRange(Check.Rows(page));
            if (page["next_offset"] is null) break;
            int next = page["next_offset"].Int();
            Check.That(next > offset, "Object pagination did not advance.");
            offset = next;
        }
        Check.That(allObjects.Select(static row => row["type"].Text()).ToHashSet().IsSupersetOf(["function", "procedure", "view", "sequence"]), "Paged object discovery lost an object type.");
        JsonNode columns = await client.OkAsync("get_object_details", new { database = "a", schema = "public", name = "orders", section = "columns", limit = 2 });
        Check.That(Check.Rows(columns["page"]!).Select(static row => row["name"].Text()).SequenceEqual(["id", "customer"]), "First detail column page incorrect.");
        JsonNode more = await client.OkAsync("get_object_details", new { database = "a", schema = "public", name = "orders", section = "columns", limit = 2, offset = columns["page"]!["next_offset"].Int() });
        Check.That(Check.Rows(more["page"]!).Select(static row => row["name"].Text()).SequenceEqual(["note"]), "Second detail column page incorrect.");
        foreach (string section in new[] { "constraints", "indexes", "triggers", "definition" })
        {
            JsonNode detail = await client.OkAsync("get_object_details", new { database = "a", schema = "public", name = "orders", section, limit = 2 });
            Check.That(detail["section"].Text() == section && detail["page"]!["rows"].Array().Count > 0, "Object detail section lost fixture evidence.");
        }
        await client.OkAsync("get_object_details", new { database = "a", schema = "app", name = "marker_view", section = "definition" });
        await client.OkAsync("get_object_details", new { database = "a", schema = "app", name = "counter", section = "definition" });
        await client.FailsAsync("get_object_details", new { database = "a", schema = "app", name = "lookup", section = "parameters" }, "ambiguous_object");
        string identity = allObjects.Single(static row => row["name"].Text() == "lookup" && row["identity_arguments"].Text().Contains("integer", StringComparison.Ordinal))["identity_arguments"].Text();
        foreach (string section in new[] { "parameters", "definition" })
            await client.OkAsync("get_object_details", new { database = "a", schema = "app", name = "lookup", section, identity_arguments = identity });
        await client.OkAsync("get_object_details", new { database = "a", schema = "app", name = "noop", section = "parameters" });
        await client.FailsAsync("get_object_details", new { database = "a", schema = "public", name = "does_not_exist" }, "object_not_found");
        await client.FailsAsync("get_object_details", new { database = "a", schema = "app", name = "counter", section = "columns" }, "unsupported_section");
        Console.WriteLine("PASS focused schemas, paged objects/details, all sections, routine overloads and privilege filtering");
    }

    private static async Task VerifyOperationsAsync(McpClient client, PostgresFixture fixture)
    {
        foreach (string section in new[] { "summary", "vacuum", "index", "constraints", "sequences", "replication", "blocking" })
        {
            JsonNode result = await client.OkAsync("analyze_db_health", new { database = "a", section, limit = 2 });
            Check.That(result["database"].Text() == "a" && result["section"].Text() == section, "Health section returned incorrect identity.");
        }
        JsonNode indexes = await client.OkAsync("analyze_indexes", new { database = "a", schema = "public", table = "orders", limit = 3 });
        Dictionary<string, JsonNode?>[] duplicates = [.. Check.Rows(indexes["result"]!).Where(static row => row["index_name"].Text().StartsWith("orders_customer_duplicate", StringComparison.Ordinal))];
        Check.That(duplicates.Length == 2 && duplicates.All(static row => row["duplicate_count"].Int() == 1), "Structural duplicate index evidence incorrect.");
        // Reset fixture-owned statistics and create timed probes: setup call counts do not prove ranking.
        await fixture.SqlAsync("tenant_a", "SELECT extensions.pg_stat_statements_reset(); SELECT pg_sleep(0.15) AS a_timed_workload_marker;");
        await fixture.SqlAsync("tenant_b", "SELECT pg_sleep(0.35) AS b_timed_workload_marker;");
        JsonNode workload = await client.OkAsync("get_top_queries", new { database = "a", order_by = "total_time", limit = 2 });
        Dictionary<string, JsonNode?>[] workloadRows = [.. Check.Rows(workload["result"]!)];
        Check.That(workloadRows.Any(static row => (row["query_text"]?.Text() ?? "").Contains("a_timed_workload_marker", StringComparison.Ordinal)), "Timed local workload probe absent from ranking.");
        Check.That(workloadRows.All(static row => !(row["query_text"]?.Text() ?? "").Contains("b_timed_workload_marker", StringComparison.Ordinal)), "Workload evidence crossed database boundaries.");
        // The fixture installs the server's default extension version: toplevel exists from PostgreSQL 14 (1.9) and is null before.
        Check.That(workloadRows.All(static row => row.ContainsKey("toplevel") && (row["toplevel"] is null) == (PostgresFixture.Major < 14)),
            "toplevel availability did not follow the installed pg_stat_statements version.");
        foreach (string order in new[] { "mean_time", "calls", "rows", "reads" })
        {
            JsonNode ordered = await client.OkAsync("get_top_queries", new { database = "a", order_by = order, limit = 2 });
            Check.That(ordered["order_by"].Text() == order && Check.Rows(ordered["result"]!).All(static row => !(row["query_text"]?.Text() ?? "").Contains("b_timed_workload_marker", StringComparison.Ordinal)), "Workload ordering lost database scope.");
        }
        await client.FailsAsync("get_top_queries", new { database = "a", order_by = "invalid" }, "invalid_order");
        await client.FailsAsync("get_top_queries", new { database = "b" }, "extension_missing");
        Console.WriteLine("PASS health sections, duplicate indexes, timed database-filtered workload and missing extension");
    }

    private static async Task VerifyPlansAsync(McpClient client)
    {
        const string sql = "SELECT * FROM tuning WHERE customer=42";
        JsonNode baseline = await client.OkAsync("explain_query", new { database = "a", sql });
        double baselineCost = baseline["plan"]!["total_cost"].Number();
        Check.That(baselineCost > 0, "Estimated plan did not return a cost.");
        JsonNode full = await client.OkAsync("explain_query", new { database = "a", sql, format = "json" });
        Check.That(full["plan"]![0]!["Plan"]!["Node Type"].Text() == "Seq Scan", "Unindexed fixture plan was not a sequential scan.");
        JsonNode actual = await client.OkAsync("explain_query", new { database = "a", sql = "SELECT * FROM orders WHERE id=1", analyze = true });
        Check.That(actual["analyzed"].Flag() && actual["plan"]!["execution_time_ms"].Number() >= 0, "ANALYZE did not report execution timing.");
        await client.FailsAsync("explain_query", new { database = "a", sql = "DELETE FROM marker", analyze = true }, "postgresql_error", "25006");
        string[] candidate = ["CREATE INDEX ON public.tuning(customer)"];
        JsonNode whatIf = await client.OkAsync("explain_query", new { database = "a", sql, indexes = candidate });
        Check.That(whatIf["comparison"]!["with_indexes_total_cost"].Number() < whatIf["comparison"]!["baseline_total_cost"].Number() && whatIf["hypothetical_indexes"].Array().Count > 0, "HypoPG candidate did not improve fixture planner cost.");
        await client.FailsAsync("explain_query", new { database = "b", sql, indexes = candidate }, "extension_missing");
        await client.FailsAsync("explain_query", new { database = "a", sql, indexes = new[] { candidate[0], "CREATE INDEX ON public.no_such_table(customer)" } }, "postgresql_error");
        JsonNode[] recovered = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.OkAsync("explain_query", new { database = "a", sql })));
        Check.That(recovered.All(plan => plan["plan"]!["total_cost"].Number() == baselineCost), "Hypothetical indexes leaked after partial failure or success.");
        JsonNode combined = await client.OkAsync("explain_query", new { database = "a", sql, indexes = new[] { candidate[0], "CREATE INDEX ON public.tuning(id)" } });
        Check.That(combined["hypothetical_indexes"].Array().Select(item => item!["candidate"].Int()).SequenceEqual([0, 1]), "Combined candidates lost attribution.");
        Check.That(combined["comparison"]!["with_indexes_total_cost"].Number() == whatIf["comparison"]!["with_indexes_total_cost"].Number(), "Independent hypothetical candidate unexpectedly changed selected fixture plan.");
        await client.FailsAsync("explain_query", new { database = "a", sql = "SELECT * FROM tuning", analyze = true, indexes = candidate }, "invalid_options");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT count(*) AS n FROM pg_indexes WHERE tablename='tuning'" }))["rows"], ExpectedRows.Zero, "HypoPG created a permanent index.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT value FROM marker" }))["rows"], ExpectedRows.AOnly, "Plan analysis mutated fixture data.");
        Console.WriteLine("PASS estimated/JSON/ANALYZE plans, HypoPG cost comparison, candidate attribution and partial-failure cleanup");
    }

    private static async Task VerifyWritesAsync(Command command, Dictionary<string, string> environment, int port)
    {
        var writerEnvironment = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { a = $"Host=127.0.0.1;Port={port};Username=mcp_writer;Password=writer-disposable;Database=tenant_a" })
        };
        writerEnvironment.Remove("POSTGRES_ACCESS_MODE");
        await using McpClient client = await McpClient.StartAsync(command, writerEnvironment);
        JsonNode executeSql = await client.ToolAsync("execute_sql");
        Check.That(!executeSql["annotations"]!["readOnlyHint"].Flag() && executeSql["annotations"]!["destructiveHint"].Flag()
            && executeSql["description"].Text().Contains("read_only=false commits", StringComparison.Ordinal),
            "Unrestricted execute_sql did not advertise its enforced write capability.");
        JsonNode explain = await client.ToolAsync("explain_query");
        Check.That(explain["annotations"]!["readOnlyHint"].Flag() && !explain["annotations"]!["destructiveHint"].Flag(),
            "A read-only tool advertised writes in unrestricted mode.");
        Check.That(client.Initialization["instructions"].Text().Contains("Access mode: unrestricted", StringComparison.Ordinal),
            "Server instructions did not describe unrestricted access.");
        JsonNode readOnlyWrite = await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ('WRITE_OK')" }, "postgresql_error", "25006");
        Check.That(readOnlyWrite["error"]!["message"].Text().Contains("read_only=false", StringComparison.Ordinal),
            "Unrestricted read-only rejection did not name the write opt-in.");
        JsonNode mutation = await client.OkAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ('WRITE_OK')", read_only = false });
        Check.That(mutation["rows_affected"].Int() == 1, "Write opt-in did not report affected rows.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT value FROM marker ORDER BY value" }))["rows"], ExpectedRows.AOnlyThenWriteOk, "Write transaction did not commit.");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "DELETE FROM marker RETURNING *", offset = 1, read_only = false }, "invalid_offset");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "SELECT * FROM secret", read_only = false }, "postgresql_error", "42501");
        await client.OkAsync("execute_sql", new { database = "a", sql = "DELETE FROM marker WHERE value='WRITE_OK'", read_only = false });
        // A bound value is written verbatim and committed like a literal.
        const string quoted = "O'Brien \\ $1";
        Check.That((await client.OkAsync("execute_sql", new { database = "a", sql = "INSERT INTO marker VALUES ($1)", parameters = new object[] { quoted }, read_only = false }))["rows_affected"].Int() == 1,
            "Parameterized write did not report affected rows.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "DELETE FROM marker WHERE value = $1 RETURNING value", parameters = new object[] { quoted }, read_only = false }))["rows"],
            new[] { new[] { quoted } }, "Parameterized write did not store the value verbatim.");
        await client.OkAsync("execute_sql", new { database = "a", sql = "CREATE TABLE mcp_write_test(id integer CONSTRAINT mcp_write_test_pk PRIMARY KEY)", read_only = false });
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT to_regclass('public.mcp_write_test')::text" }))["rows"], ExpectedRows.WriteTestTable, "Destructive DDL did not commit.");
        await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO mcp_write_test SELECT 100/(g-2) FROM generate_series(1,3) g", read_only = false }, "postgresql_error", "22012");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT count(*) FROM mcp_write_test" }))["rows"], ExpectedRows.Zero, "Failed write transaction did not roll back.");
        JsonNode returning = await client.OkAsync("execute_sql", new { database = "a", sql = "INSERT INTO mcp_write_test SELECT g FROM generate_series(1,10) g RETURNING id", limit = 3, read_only = false });
        Check.That(returning["truncated"].Flag() && returning["next_offset"] is null, "Write RETURNING incorrectly advertised replay pagination.");
        Check.Equal((await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT count(*) FROM mcp_write_test" }))["rows"], ExpectedRows.Ten, "Truncated RETURNING did not commit all writes.");
        // Integrity errors name the violated constraint, never the conflicting key values.
        JsonNode duplicate = (await client.FailsAsync("execute_sql", new { database = "a", sql = "INSERT INTO mcp_write_test VALUES (7)", read_only = false }, "postgresql_error", "23505"))["error"]!;
        Check.That(duplicate["constraint"].Text() == "mcp_write_test_pk" && duplicate["server_message"] is null,
            "Unique violation did not name only its constraint.");
        await client.OkAsync("execute_sql", new { database = "a", sql = "DROP TABLE mcp_write_test", read_only = false });
        await client.StopAsync();
        Check.Confidential(client.StandardError, "writer-disposable");
        Console.WriteLine("PASS default unrestricted write opt-in, DML/DDL commit, rollback, credential boundaries and no write replay");
    }

    private static async Task VerifyDiscoveryAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture, string connection)
    {
        using var temporary = new TemporaryDirectory();
        string path = Path.Combine(temporary.Path, "seed.json");
        string seed = JsonSerializer.Serialize(new { primary = connection + "tenant_a" });
        await File.WriteAllTextAsync(path, seed);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var fileEnvironment = new Dictionary<string, string>(environment) { ["POSTGRES_TARGETS_FILE"] = path };
        fileEnvironment.Remove("POSTGRES_TARGETS");
        await using (McpClient client = await McpClient.StartAsync(command, fileEnvironment))
        {
            Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_b", target = "primary", sql = "SELECT current_database(),value FROM marker" }))["rows"],
                ExpectedRows.TenantBWithBOnly, "Optional seed file did not select another physical database.");
            Check.That(await File.ReadAllTextAsync(path) == seed, "Dynamic selection rewrote the protected seed file.");
            await client.StopAsync();
            Check.Confidential(client.StandardError, "reader-disposable", path);
        }
        foreach ((string key, string value, Command validationCommand) in new[]
        {
            ("POSTGRES_TARGETS", seed, command.With("--validate")),
            ("POSTGRES_TARGETS_FILE", path, command.With("--validate")),
            ("", path, command.With("--targets-file", path, "--validate"))
        })
        {
            var conflictEnvironment = new Dictionary<string, string>(environment)
            {
                ["POSTGRES_CONNECTION_STRING"] = connection + "tenant_a"
            };
            conflictEnvironment.Remove("POSTGRES_TARGETS");
            if (key.Length != 0) conflictEnvironment[key] = value;
            ProcessResult conflict = await Processes.RunAsync(validationCommand, conflictEnvironment, expected: 1);
            Check.That(conflict.Output.Length == 0, "Conflicting environment/profile configuration contaminated stdout.");
            Check.Confidential(conflict.Error, "reader-disposable", connection + "tenant_a", path);
        }
        var discoveryEnvironment = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_CONNECTION_STRING"] = connection + "tenant_a"
        };
        discoveryEnvironment.Remove("POSTGRES_TARGETS");
        await using (McpClient client = await McpClient.StartAsync(command, discoveryEnvironment))
        {
            JsonNode listed = await client.OkAsync("list_databases");
            Dictionary<string, JsonNode?>[] initial = [.. Check.Rows(listed["databases"]!)];
            Check.That(initial.Any(row => row["name"].Text() == "tenant_a" && row["is_current"].Flag())
                && initial.Any(row => row["name"].Text() == "tenant_b" && !row["is_current"].Flag()),
                "Environment-only primary seed did not discover other physical databases or mark the bootstrap database.");
            (string Database, Task<JsonNode> Task)[] requests = [.. Enumerable.Range(0, 24).Select(index =>
            {
                string database = index % 2 == 0 ? "tenant_a" : "tenant_b";
                return (Database: database, Task: client.OkAsync("execute_sql", new
                {
                    database,
                    sql = "SELECT current_database(),value FROM marker CROSS JOIN LATERAL (SELECT pg_sleep(0.02)) s"
                }));
            })];
            JsonNode[] results = await Task.WhenAll(requests.Select(request => request.Task));
            for (int index = 0; index < results.Length; index++)
                Check.Equal(results[index]["rows"], new[] { new[] { requests[index].Database,
                    requests[index].Database == "tenant_a" ? "A_ONLY" : "B_ONLY" } }, "Concurrent physical-name selection crossed a database boundary.");
            await VerifyOptionalTargetAsync(client);
            await fixture.CreateDatabaseAsync(PostgresFixture.PunctuationDatabase);
            await fixture.CreateDatabaseAsync("tenant_after_start");
            await fixture.CreateDatabaseAsync("tenant_no_connections");
            await fixture.SqlAsync("postgres", "ALTER DATABASE tenant_no_connections ALLOW_CONNECTIONS false;");
            var fresh = Check.Rows((await client.OkAsync("list_databases"))["databases"]!).Select(row => row["name"].Text()).ToHashSet();
            Check.That(fresh.Contains("tenant_after_start") && fresh.Contains(PostgresFixture.PunctuationDatabase)
                && !fresh.Contains("tenant_no_connections"), "Live discovery cached the catalog or included a nonconnectable database.");
            Check.Equal((await client.OkAsync("execute_sql", new
            {
                database = PostgresFixture.PunctuationDatabase,
                target = "primary",
                sql = "SELECT current_database(),value FROM marker"
            }))["rows"],
                new[] { new[] { PostgresFixture.PunctuationDatabase, "DYNAMIC_ONLY" } }, "Punctuation in a physical name escaped its connection-string boundary.");
            await fixture.SqlAsync("postgres", "REVOKE CONNECT ON DATABASE tenant_after_start FROM PUBLIC,mcp_reader;");
            Check.That(Check.Rows((await client.OkAsync("list_databases"))["databases"]!).All(row => row["name"].Text() != "tenant_after_start"),
                "Revoked CONNECT remained visible in discovery.");
            await client.FailsAsync("execute_sql", new { database = "tenant_after_start", sql = "SELECT 1" }, "postgresql_error", "42501");
            await client.FailsAsync("execute_sql", new { database = "physical_missing", target = "primary", sql = "SELECT 1" }, "postgresql_error", "3D000");
            await client.FailsAsync("execute_sql", new { database = "tenant_b", target = "unknown_profile", sql = "SELECT 1" }, "invalid_target");
            Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_b", sql = "SELECT value FROM marker" }))["rows"],
                ExpectedRows.BOnly, "Failed dynamic selection fell back or poisoned another database.");
            await client.StopAsync();
            Check.Confidential(client.StandardError, "reader-disposable");
        }
        var precedenceEnvironment = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["a"] = connection + "tenant_b",
                ["primary"] = connection + "tenant_a",
                ["tenant_b"] = connection + "tenant_a"
            })
        };
        await using (McpClient client = await McpClient.StartAsync(command, precedenceEnvironment))
        {
            Check.That(Check.Rows((await client.OkAsync("list_databases"))["databases"]!).Single(row => row["is_current"].Flag())["name"].Text() == "tenant_a",
                "Default profile did not prefer primary.");
            Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_b", sql = "SELECT current_database()" }))["rows"],
                ExpectedRows.TenantA, "Exact configured alias no longer selected its bootstrap database.");
            Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_b", target = "primary", sql = "SELECT current_database()" }))["rows"],
                ExpectedRows.TenantB, "Explicit profile treated a physical database name as an alias.");
        }
        Console.WriteLine("PASS optional immutable protected seed file, env/profile conflict rejection, environment-only primary seed, concurrent physical selection, nine optional targets, live create/revoke, profile precedence and punctuation-safe names");
    }

    private static async Task VerifyOptionalTargetAsync(McpClient client)
    {
        Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_b", target = "primary", sql = "SELECT value FROM marker" }))["rows"],
            ExpectedRows.BOnly, "Explicit target failed to select another physical database.");
        Check.That(Check.Rows((await client.OkAsync("list_databases", new { target = "primary" }))["databases"]!).Any(static row => row["name"].Text() == "tenant_b"),
            "Explicit discovery profile lost an accessible database.");
        Check.That(Check.Rows(await client.OkAsync("list_schemas", new { database = "tenant_b", target = "primary", prefix = "app" }))
            .Select(static row => row["schema_name"].Text()).SequenceEqual(["app"]), "Explicit profile schema discovery failed.");
        Check.That(Check.Rows(await client.OkAsync("list_objects", new { database = "tenant_b", target = "primary", schema = "public", type = "table" }))
            .Any(static row => row["name"].Text() == "marker"), "Explicit profile object discovery failed.");
        Check.That(Check.Rows((await client.OkAsync("get_object_details", new { database = "tenant_b", target = "primary", schema = "public", name = "marker", section = "columns" }))["page"]!)
            .Single()["name"].Text() == "value", "Explicit profile object details failed.");
        JsonNode plan = await client.OkAsync("explain_query", new { database = "tenant_b", target = "primary", sql = "SELECT value FROM marker", format = "json" });
        Check.That(plan["plan"]![0]!["Plan"]!["Relation Name"].Text() == "marker", "Explicit profile plan selected the wrong relation.");
        await client.FailsAsync("get_top_queries", new { database = "tenant_b", target = "primary" }, "extension_missing");
        JsonNode indexes = await client.OkAsync("analyze_indexes", new { database = "tenant_b", target = "primary", schema = "public", table = "orders" });
        Check.That(Check.Rows(indexes["result"]!).Count(static row => row["index_name"].Text().StartsWith("orders_customer_duplicate", StringComparison.Ordinal)) == 2,
            "Explicit profile index analysis lost database evidence.");
        JsonNode health = await client.OkAsync("analyze_db_health", new { database = "tenant_b", target = "primary", section = "summary" });
        Check.That(Check.Rows(health["result"]!).Single()["database_name"].Text() == "tenant_b", "Explicit profile health evidence crossed databases.");
    }

    // An upgraded cluster keeps its old extension version until ALTER EXTENSION UPDATE: the tool must adapt or say what to do.
    private static async Task VerifyStatementsExtensionVersionsAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture, string connection)
    {
        var singleProfile = new Dictionary<string, string>(environment) { ["POSTGRES_CONNECTION_STRING"] = connection + "tenant_a" };
        singleProfile.Remove("POSTGRES_TARGETS");
        foreach (string database in new[] { "stats_ext_v18", "stats_ext_v17" }) await fixture.CreateDatabaseAsync(database);
        // 1.8 is the oldest supported layout (PostgreSQL 13) and has no toplevel; 1.7 predates total_exec_time. Both install on 13-19.
        await fixture.SqlAsync("stats_ext_v18", "CREATE EXTENSION pg_stat_statements VERSION '1.8'; SELECT pg_sleep(0.02) AS stats_ext_v18_marker;");
        await fixture.SqlAsync("stats_ext_v17", "CREATE EXTENSION pg_stat_statements VERSION '1.7'; SELECT pg_sleep(0.02) AS stats_ext_v17_marker;");
        await using McpClient client = await McpClient.StartAsync(command, singleProfile);
        foreach (string order in new[] { "total_time", "mean_time", "calls", "rows", "reads" })
        {
            JsonNode ranked = await client.OkAsync("get_top_queries", new { database = "stats_ext_v18", order_by = order, limit = 5 });
            Dictionary<string, JsonNode?>[] rows = [.. Check.Rows(ranked["result"]!)];
            Check.That(rows.Length > 0 && rows.All(static row => row.ContainsKey("toplevel") && row["toplevel"] is null),
                "Extension 1.8 must return a consistently null toplevel column.");
            Check.That(ranked["notes"].Text().Contains("toplevel is null", StringComparison.Ordinal), "Missing toplevel was not explained.");
        }
        Check.That(Check.Rows((await client.OkAsync("get_top_queries", new { database = "stats_ext_v18", limit = 5 }))["result"]!)
            .Any(static row => (row["query_text"]?.Text() ?? "").Contains("stats_ext_v18_marker", StringComparison.Ordinal)), "Extension 1.8 ranking lost the workload probe.");
        JsonNode outdated = await client.FailsAsync("get_top_queries", new { database = "stats_ext_v17" }, "extension_outdated");
        string message = outdated["error"]!["message"].Text();
        Check.That(message.Contains("ALTER EXTENSION pg_stat_statements UPDATE", StringComparison.Ordinal) && message.Contains("1.7", StringComparison.Ordinal)
            && outdated["error"]!["sql_state"] is null, "Outdated-extension error was not specific and actionable.");
        await fixture.SqlAsync("stats_ext_v17", "ALTER EXTENSION pg_stat_statements UPDATE TO '1.8'; SELECT pg_sleep(0.02) AS stats_ext_v17_updated_marker;");
        await client.OkAsync("get_top_queries", new { database = "stats_ext_v17", limit = 5 });
        Console.WriteLine("PASS pg_stat_statements 1.8 without toplevel, outdated 1.7 guidance and recovery after ALTER EXTENSION UPDATE");
    }

    private static async Task VerifyPoolCapacityAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture, string connection)
    {
        string[] databases = [.. Enumerable.Range(0, 10).Select(index => "pool_churn_" + index)];
        foreach (string database in databases) await fixture.CreateDatabaseAsync(database);
        var poolEnvironment = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_CONNECTION_STRING"] = connection + "tenant_a",
            ["POSTGRES_POOL_SIZE"] = "32",
            ["POSTGRES_MAX_CONCURRENT_CALLS"] = "16"
        };
        poolEnvironment.Remove("POSTGRES_TARGETS");
        await using (McpClient client = await McpClient.StartAsync(command, poolEnvironment))
        {
            foreach (string database in databases)
            {
                Check.Equal((await client.OkAsync("execute_sql", new { database, sql = "SELECT current_database(),value FROM marker" }))["rows"],
                    new[] { new[] { database, "DYNAMIC_ONLY" } }, "Pool churn changed physical database selection.");
                Check.That(await fixture.RuntimeBackendCountAsync() <= 8, "Idle pool eviction did not bound runtime backend retention.");
            }
            for (int index = 0; index < 10; index++)
                await client.FailsAsync("execute_sql", new { database = "failed_pool_" + index, sql = "SELECT 1" }, "postgresql_error", "3D000");
            Task<JsonNode>[] active = [.. databases.Take(8).Select(database =>
                client.FailsAsync("execute_sql", new { database, sql = "SELECT pg_sleep(10)::text" }, "timeout"))];
            bool saturated = false;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (await fixture.RuntimeBackendCountAsync(activeOnly: true) == 8) { saturated = true; break; }
                await Task.Delay(50);
            }
            Check.That(saturated, "Active-capacity fixture never reached eight simultaneous physical pools.");
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            Task<JsonNode> waiting = client.FailsAsync("execute_sql", new { database = databases[8], sql = "SELECT pg_sleep(2)::text" }, "timeout");
            await Task.Delay(100);
            Check.That(await fixture.RuntimeBackendCountAsync() <= 8, "A busy pool was evicted or active capacity was exceeded.");
            await waiting;
            Check.That(elapsed.Elapsed < TimeSpan.FromSeconds(4.5), "Capacity waiting reset the original query deadline.");
            await Task.WhenAll(active);
            Check.Equal((await client.OkAsync("execute_sql", new { database = databases[9], sql = "SELECT value FROM marker" }))["rows"],
                ExpectedRows.DynamicOnly, "Timed-out capacity wait leaked a lease or poisoned later selection.");
        }
        Check.That(await fixture.RuntimeBackendCountAsync() == 0, "Runtime disposal retained physical-database backends.");
        Console.WriteLine("PASS environment-only bounded idle churn, failed-name recovery, busy-pool capacity, original-deadline cancellation and deterministic disposal");
    }

    private static async Task VerifyCancellationAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture)
    {
        // The query timeout and sleep far exceed every bound below, so only cancellation can stop the backend,
        // and a timeout error cannot be mistaken for the (deliberately absent) response to the cancelled request.
        var cancellationEnvironment = new Dictionary<string, string>(environment) { ["POSTGRES_QUERY_TIMEOUT"] = "60" };
        await using McpClient client = await McpClient.StartAsync(command, cancellationEnvironment);
        try
        {
            Check.That(await fixture.RuntimeBackendCountAsync(activeOnly: true) == 0, "Cancellation scenario started with an active runtime backend.");
            InFlightRequest request = await client.StartRequestAsync("tools/call", new { name = "execute_sql", arguments = new { database = "a", sql = "SELECT pg_sleep(50)::text" } });
            async Task<bool> WaitForActiveBackendsAsync(int expected, TimeSpan limit)
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (waited.Elapsed < limit)
                {
                    if (await fixture.RuntimeBackendCountAsync(activeOnly: true) == expected) return true;
                    await Task.Delay(100);
                }
                return false;
            }
            Check.That(await WaitForActiveBackendsAsync(1, TimeSpan.FromSeconds(10)), "The long-running query never became active.");
            await client.CancelAsync(request, "verifier cancellation");
            Check.That(await WaitForActiveBackendsAsync(0, TimeSpan.FromSeconds(10)), "A cancelled MCP request left its PostgreSQL backend running.");
            // MCP: receivers should not answer a cancelled request. The server's observed behavior is silence, not an error envelope.
            using var silenceWindow = new CancellationTokenSource();
            Task first = await Task.WhenAny(request.Response, Task.Delay(TimeSpan.FromSeconds(2), silenceWindow.Token));
            await silenceWindow.CancelAsync();
            Check.That(first != request.Response, "The server answered a cancelled MCP request.");
            // Hold every pooled connection (POSTGRES_POOL_SIZE=2) at once: a single leaked connection or lease from the cancelled call would leave
            // one slot unavailable, so the second sleep could never become active alongside the first.
            Task<JsonNode>[] saturating = [.. Enumerable.Range(0, 2).Select(_ => client.OkAsync("execute_sql", new { database = "a", sql = "SELECT pg_sleep(2)::text" }))];
            Check.That(await WaitForActiveBackendsAsync(2, TimeSpan.FromSeconds(10)), "After MCP cancellation the pool could not run POSTGRES_POOL_SIZE queries concurrently; a pooled connection or lease leaked.");
            await Task.WhenAll(saturating);
            JsonNode followUp = await client.OkAsync("execute_sql", new { database = "a", sql = "SELECT value FROM marker" });
            Check.Equal(followUp["rows"], ExpectedRows.AOnly, "A call after MCP cancellation returned unexpected data.");
            Check.That(!request.Response.IsCompleted, "The cancelled MCP request was answered after later calls completed.");
            client.Abandon(request);
        }
        catch
        {
            // A server still running the uncancelled query would not exit on stdin close; stopping it keeps the original failure visible.
            await client.StopAsync(terminate: true).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        Console.WriteLine("PASS MCP cancellation stops the PostgreSQL backend within 10 s of a 60 s timeout, sends no response and leaves every pooled connection available");
    }

    private static async Task VerifyConfigurationAsync(Command command, Dictionary<string, string> environment, Dictionary<string, string> targets, string connection)
    {
        var validationEnvironment = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { a = targets["a"], b = targets["b"] })
        };
        ProcessResult preflight = await Processes.RunAsync(command.With("--validate"), validationEnvironment);
        Check.That(preflight.Output.Length == 0, "Validation contaminated protocol stdout.");
        Check.That(!preflight.Error.Contains("[warning]", StringComparison.Ordinal), "An unprivileged login over loopback produced a security warning.");
        JsonNode[] reports = [.. preflight.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => JsonNode.Parse(line)!)];
        Check.That(reports.Select(static report => report["database"].Text()).ToHashSet().SetEquals(["a", "b"])
            && reports.Select(static report => report["rows"]![0]![0].Text()).ToHashSet().SetEquals(["tenant_a", "tenant_b"]), "Preflight did not validate both configured targets.");
        var baseEnvironment = new Dictionary<string, string>(environment);
        baseEnvironment.Remove("POSTGRES_TARGETS");
        baseEnvironment["POSTGRES_CONNECTION_STRING"] = connection[..^"Database=".Length];
        await using (McpClient client = await McpClient.StartAsync(command, baseEnvironment))
        {
            Check.That(Check.Rows((await client.OkAsync("list_databases"))["databases"]!).Single(static row => row["is_current"].Flag())["name"].Text() == "postgres",
                "Connection string without Database did not bootstrap postgres.");
            Check.Equal((await client.OkAsync("execute_sql", new { database = "tenant_a", sql = "SELECT value FROM marker" }))["rows"],
                ExpectedRows.AOnly, "Default postgres bootstrap prevented physical selection.");
        }
        ProcessResult unsafeCli = await Processes.RunAsync(command.With("--sensitive-cli-marker"), environment, expected: 1);
        Check.That(unsafeCli.Output.Length == 0, "Unknown CLI input contaminated stdout.");
        Check.Confidential(unsafeCli.Error, "sensitive-cli-marker");
        if (!OperatingSystem.IsWindows() && !Unix.IsRoot)
        {
            using var temporary = new TemporaryDirectory();
            string path = Path.Combine(temporary.Path, "sensitive-target-file-marker.json");
            await File.WriteAllTextAsync(path, "{}");
            File.SetUnixFileMode(path, UnixFileMode.None);
            try
            {
                ProcessResult denied = await Processes.RunAsync(command.With("--targets-file", path, "--validate"), Processes.CleanEnvironment(), expected: 1);
                Check.That(denied.Output.Length == 0, "Denied targets file contaminated stdout.");
                Check.That(denied.Error.Contains("Cannot read the targets file", StringComparison.Ordinal), "An unreadable targets file was not named as the cause.");
                Check.Confidential(denied.Error, path, "Exception");
            }
            finally { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        }
        string[] invalidTargets = ["{\"a\":\"Host=localhost;Username=test\"}", "{", "[]", "{}", "{\"a\":\"Host=localhost;Database=test;Password=sensitive-configuration-marker;No Reset On Close=true\"}"];
        foreach (string invalid in invalidTargets)
        {
            var invalidEnvironment = new Dictionary<string, string>(environment) { ["POSTGRES_TARGETS"] = invalid };
            ProcessResult bad = await Processes.RunAsync(command.With("--validate"), invalidEnvironment, expected: 1);
            Check.That(bad.Output.Length == 0, "Invalid configuration contaminated stdout.");
            Check.Confidential(bad.Error, "sensitive-configuration-marker", "reader-disposable");
        }
        // Common first-run mistakes get a specific remedy, never the rejected value.
        var unset = new Dictionary<string, string>(environment);
        unset.Remove("POSTGRES_TARGETS");
        (string Key, string Value, string Expected)[] mistakes =
        [
            // The marker sits in the URL's user part: still checked for non-echo, but not a credential-shaped literal.
            ("POSTGRES_CONNECTION_STRING", "postgresql://sensitive-configuration-marker@localhost:5432/postgres", "is a postgres:// URL"),
            ("POSTGRES_CONNECTION_STRING", "Host=localhost;Password=\"sensitive-configuration-marker", "not a valid Npgsql key=value connection string"),
            ("POSTGRES_TARGETS", "{\"a\":\"postgres://sensitive-configuration-marker@localhost/postgres\"}", "not postgres:// URLs"),
        ];
        foreach ((string key, string value, string expected) in mistakes)
        {
            ProcessResult bad = await Processes.RunAsync(command.With("--validate"), new Dictionary<string, string>(unset) { [key] = value }, expected: 1);
            Check.That(bad.Output.Length == 0 && bad.Error.Contains(expected, StringComparison.Ordinal), $"Configuration mistake was not explained: {expected}.");
            Check.Confidential(bad.Error, "sensitive-configuration-marker", "reader-disposable");
        }
        ProcessResult notJson = await Processes.RunAsync(command.With("--validate"), new Dictionary<string, string>(environment) { ["POSTGRES_DATABASES"] = "app_db" }, expected: 1);
        Check.That(notJson.Error.Contains("must be a JSON array of database names", StringComparison.Ordinal), "A non-JSON POSTGRES_DATABASES was not explained.");
        foreach ((string key, string value) in new[] { ("POSTGRES_POOL_SIZE", "0"), ("POSTGRES_MAX_CONCURRENT_CALLS", "0"), ("POSTGRES_MAX_RESULT_BYTES", "4095"), ("POSTGRES_MAX_ROWS", "0"), ("POSTGRES_MAX_CELL_CHARS", "0"), ("POSTGRES_QUERY_TIMEOUT", "0"), ("POSTGRES_ACCESS_MODE", "invalid") })
        {
            var invalidEnvironment = new Dictionary<string, string>(validationEnvironment) { [key] = value };
            ProcessResult bad = await Processes.RunAsync(command.With("--validate"), invalidEnvironment, expected: 1);
            Check.That(bad.Output.Length == 0, "Invalid resource configuration contaminated stdout.");
            Check.Confidential(bad.Error, "reader-disposable");
        }
        foreach ((bool cli, string expected) in new[] { (true, "--query-timeout must be 1..600."), (false, "POSTGRES_QUERY_TIMEOUT must be 1..600.") })
        {
            Dictionary<string, string> rangeEnvironment = cli ? validationEnvironment : new Dictionary<string, string>(validationEnvironment) { ["POSTGRES_QUERY_TIMEOUT"] = "0" };
            ProcessResult bad = await Processes.RunAsync(cli ? command.With("--query-timeout", "0", "--validate") : command.With("--validate"), rangeEnvironment, expected: 1);
            Check.That(bad.Error.Contains(expected, StringComparison.Ordinal), $"Range error did not name the setting that was used: {expected}");
        }
        Console.WriteLine("PASS preflight, unreadable targets, unknown options and invalid configuration");
    }

    // Warnings name configurations whose real exposure exceeds what tools advertise; they never block startup.
    private static async Task VerifySecurityWarningsAsync(Command command, Dictionary<string, string> environment, PostgresFixture fixture)
    {
        // Reuses the fixture's synthetic reader password, which the secret-scanner configuration already allows here.
        await fixture.SqlAsync("postgres", "CREATE ROLE mcp_signal LOGIN PASSWORD 'reader-disposable' IN ROLE pg_signal_backend; GRANT CONNECT ON DATABASE tenant_a TO mcp_signal;");
        try
        {
            var privileged = new Dictionary<string, string>(environment)
            {
                ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { a = $"Host=127.0.0.1;Port={fixture.Port};Username=mcp_signal;Password=reader-disposable;Database=tenant_a" })
            };
            ProcessResult result = await Processes.RunAsync(command.With("--validate"), privileged);
            Check.That(result.Output.Length == 0, "Privilege warning contaminated protocol stdout.");
            Check.That(result.Error.Contains("[warning] target a: login is a member of pg_signal_backend.", StringComparison.Ordinal),
                "--validate did not warn about a login whose privileges exceed READ ONLY transactions.");
            Check.Confidential(result.Error, "reader-disposable");
        }
        finally { await fixture.SqlAsync("postgres", "DROP OWNED BY mcp_signal; DROP ROLE mcp_signal;"); }
        // Name resolution of .invalid fails without network traffic; the warning comes from configuration alone.
        // The login name is the marker: no part of the connection string may appear in a warning.
        const string remote = "Host=tls-warning.invalid;Username=sensitive-tls-marker;Database=d;Timeout=2";
        foreach ((string mode, bool warns) in new[] { ("", true), (";SSL Mode=Prefer", true), (";SSL Mode=Require", true), (";SSL Mode=VerifyFull", false) })
        {
            var tls = new Dictionary<string, string>(environment) { ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { remote = remote + mode }) };
            ProcessResult result = await Processes.RunAsync(command.With("--validate"), tls, expected: 1);
            Check.That(result.Error.Contains("[warning] profile remote: SSL Mode=", StringComparison.Ordinal) == warns,
                $"Unverified-TLS warning was {(warns ? "missing" : "emitted")} for '{mode}'.");
            Check.Confidential(result.Error, "sensitive-tls-marker");
        }
        // An omitted SSL Mode is the unverified Prefer default, so grouping is exercised with it.
        const string unverified = remote;
        // Profiles on the same host but different ports are different servers: both are named. A connection-string lock's
        // aliases share one connection, so they share one line instead of repeating it per locked name.
        var ports = new Dictionary<string, string>(environment)
        {
            ["POSTGRES_TARGETS"] = JsonSerializer.Serialize(new { one = unverified, two = unverified + ";Port=6543" })
        };
        ProcessResult grouped = await Processes.RunAsync(command.With("--validate"), ports, expected: 1);
        Check.That(grouped.Error.Contains("[warning] profile one: SSL Mode=", StringComparison.Ordinal)
            && grouped.Error.Contains("[warning] profile two: SSL Mode=", StringComparison.Ordinal),
            "A remote profile on another port was not named in an unverified-TLS warning.");
        var locked = new Dictionary<string, string>(environment) { ["POSTGRES_CONNECTION_STRING"] = unverified, ["POSTGRES_DATABASES"] = "[\"d1\",\"d2\"]" };
        locked.Remove("POSTGRES_TARGETS");
        ProcessResult shared = await Processes.RunAsync(command.With("--validate"), locked, expected: 1);
        Check.That(shared.Error.Contains("[warning] profiles d1, d2: SSL Mode=", StringComparison.Ordinal),
            "Lock aliases of one connection string did not share one unverified-TLS warning.");
        Check.Confidential(grouped.Error + shared.Error, "sensitive-tls-marker");
        Console.WriteLine("PASS privileged-login and unverified-TLS warnings, non-blocking and credential-free");
    }
}
