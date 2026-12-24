// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PostgreSqlMcp.Tools.Tests;

/// <summary>
/// The public tool contract as an MCP client receives it. The expected data is written by hand: a failure here means that a tool
/// name, title, hint or argument changed for every client, so update it only for an approved contract change.
/// </summary>
public sealed class ToolContractTests
{
    // One line per argument: name, "required" or "= default", and the JSON types a client may send.
    private const string Limit = "limit: integer|null = null";
    private const string Offset = "offset: integer = 0";
    private const string Target = "target: string|null = null";
    private const string Database = "database: string required";
    private const string Sql = "sql: string required";
    private const string Schema = "schema: string|null = null";
    private const string IncludeSystem = "include_system: boolean = false";
    private const string Values = "parameters: array|null = null";

    private static readonly Dictionary<string, (string Title, string[] Arguments)> Contract = new(StringComparer.Ordinal)
    {
        ["list_databases"] = ("List databases", [Limit, Offset, Target]),
        ["list_schemas"] = ("List schemas", [Database, "prefix: string|null = null", Limit, Offset, IncludeSystem, Target]),
        ["list_objects"] = ("List objects",
            [Database, Schema, "type: string|null = null", "search: string|null = null", Limit, Offset, IncludeSystem, Target]),
        ["get_object_details"] = ("Get object details",
            [Database, "schema: string required", "name: string required", "section: string = \"columns\"", Limit, Offset,
                "identity_arguments: string|null = null", "type: string|null = null", IncludeSystem, Target]),
        ["execute_sql"] = ("Execute SQL", [Database, Sql, Limit, Offset, "read_only: boolean = true", Target, Values]),
        ["explain_query"] = ("Explain query",
            [Database, Sql, "format: string = \"summary\"", "analyze: boolean = false", "indexes: array|null of string|null = null", Target, Values]),
        ["analyze_db_health"] = ("Analyze database health", [Database, "section: string = \"summary\"", Schema, Limit, Offset, Target]),
        ["get_top_queries"] = ("Get top queries", [Database, "order_by: string = \"total_time\"", Limit, Offset, Target]),
        ["analyze_indexes"] = ("Analyze indexes", [Database, Schema, "table: string|null = null", Limit, Offset, Target])
    };

    public static TheoryData<string> ToolNames => [.. Contract.Keys];

    private static async Task<Dictionary<string, Tool>> ListAsync(InMemoryMcpServer server)
    {
        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        return tools.ToDictionary(static tool => tool.Name, static tool => tool.ProtocolTool, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_client_lists_exactly_the_nine_tools_with_their_titles()
    {
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(InMemoryMcpServer.Options());

        Dictionary<string, Tool> tools = await ListAsync(server);

        Assert.Equal(9, Contract.Count);
        Assert.Equal(Contract.Select(static tool => $"{tool.Key}: {tool.Value.Title}").Order(StringComparer.Ordinal),
            tools.Select(static tool => $"{tool.Key}: {tool.Value.Title}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ToolNames))]
    public async Task Input_schema_has_exactly_the_documented_arguments(string name)
    {
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(InMemoryMcpServer.Options());

        JsonElement schema = (await ListAsync(server))[name].InputSchema;

        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal(Contract[name].Arguments.Order(StringComparer.Ordinal), Arguments(schema).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hints_announce_a_write_only_for_execute_sql_in_unrestricted_mode(bool unrestricted)
    {
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(InMemoryMcpServer.Options(unrestricted));

        foreach ((string name, Tool tool) in await ListAsync(server))
        {
            bool execute = name == "execute_sql";
            ToolAnnotations hints = Assert.IsType<ToolAnnotations>(tool.Annotations);
            Assert.Equal((name, !(execute && unrestricted), execute && unrestricted, !execute, false),
                (name, hints.ReadOnlyHint, hints.DestructiveHint, hints.IdempotentHint, hints.OpenWorldHint));
        }
    }

    [Theory]
    [InlineData(true, false, false, "Access mode: unrestricted.", "No database lock:")]
    [InlineData(false, false, false, "Access mode: restricted.", "No database lock:")]
    [InlineData(true, true, false, "Access mode: unrestricted.", "Lock mode advisory:")]
    [InlineData(false, true, true, "Access mode: restricted.", "Lock mode strict:")]
    public async Task Server_instructions_reach_the_client_and_match_the_mode(bool unrestricted, bool locked, bool strict, string access, string databaseLock)
    {
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(
            InMemoryMcpServer.Options(unrestricted, locked ? ["app"] : null, strict));

        string instructions = Assert.IsType<string>(server.Client.ServerInstructions);

        Assert.StartsWith("PostgreSQL server tools. Discover with list_databases", instructions, StringComparison.Ordinal);
        Assert.Contains(access, instructions, StringComparison.Ordinal);
        Assert.Contains(databaseLock, instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-pw", instructions, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Arguments(JsonElement schema)
    {
        HashSet<string?> required = schema.TryGetProperty("required", out JsonElement names)
            ? [.. names.EnumerateArray().Select(static item => item.GetString())] : [];
        foreach (JsonProperty property in schema.GetProperty("properties").EnumerateObject())
        {
            string items = property.Value.TryGetProperty("items", out JsonElement item) && item.ValueKind == JsonValueKind.Object && item.TryGetProperty("type", out _)
                ? " of " + Types(item) : "";
            string presence = (required.Contains(property.Name) ? " required" : "")
                + (property.Value.TryGetProperty("default", out JsonElement value) ? " = " + value.GetRawText() : "");
            yield return $"{property.Name}: {Types(property.Value)}{items}{presence}";
        }
    }

    private static string Types(JsonElement schema) => schema.TryGetProperty("type", out JsonElement type)
        ? type.ValueKind == JsonValueKind.Array ? string.Join('|', type.EnumerateArray().Select(static item => item.GetString())) : type.GetString()!
        : "any";
}
