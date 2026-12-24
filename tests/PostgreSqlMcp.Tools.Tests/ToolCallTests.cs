// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

/// <summary>Calls that end before a database session exists, made through a real MCP client.</summary>
public sealed class ToolCallTests
{
    private const string Outside = "outside_db";

    /// <summary>Smallest valid arguments per tool that takes a database.</summary>
    private static Dictionary<string, object?> Arguments(string tool, string database)
    {
        var arguments = new Dictionary<string, object?> { ["database"] = database };
        if (tool is "execute_sql" or "explain_query") arguments["sql"] = "SELECT 1";
        if (tool == "get_object_details") (arguments["schema"], arguments["name"]) = ("public", "orders");
        return arguments;
    }

    private static string Loopback(Socket socket) => $"Host=127.0.0.1;Port={((IPEndPoint)socket.LocalEndPoint!).Port}";

    /// <summary>
    /// A server whose lock excludes <see cref="Outside"/>. Tools validate their own arguments first, so a call for that database
    /// answers <c>invalid_target</c> exactly when every other argument was accepted.
    /// </summary>
    private static Task<InMemoryMcpServer> StartLockedAsync(bool unrestricted = true) =>
        InMemoryMcpServer.StartAsync(InMemoryMcpServer.Options(unrestricted, lockedTo: ["app"]));

    [Theory]
    [InlineData("list_schemas")]
    [InlineData("list_objects")]
    [InlineData("get_object_details")]
    [InlineData("execute_sql")]
    [InlineData("explain_query")]
    [InlineData("analyze_db_health")]
    [InlineData("get_top_queries")]
    [InlineData("analyze_indexes")]
    public async Task A_database_outside_the_lock_is_refused_without_connecting(string tool)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        ServerOptions configured = InMemoryMcpServer.Options(lockedTo: ["app"], server: Loopback(listener.Server));
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(configured);

        foreach (string? target in new[] { null, "primary" })
        {
            Dictionary<string, object?> arguments = Arguments(tool, Outside);
            if (target is not null) arguments["target"] = target;
            JsonElement error = await server.CallForErrorAsync(tool, arguments);

            Assert.Equal("invalid_target", error.GetProperty("code").GetString());
            Assert.Equal("The database is outside this server's configured database lock (POSTGRES_DATABASES).", error.GetProperty("message").GetString());
        }
        Assert.False(listener.Pending(), "The refused call connected to the server.");
    }

    [Fact]
    public async Task An_unreachable_server_is_a_connection_error_without_connection_details()
    {
        // Bound but not listening: the port refuses connections and nothing else can take it during the test.
        using var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        string address = Loopback(closed);
        await using InMemoryMcpServer server = await InMemoryMcpServer.StartAsync(InMemoryMcpServer.Options(server: address));

        JsonElement error = await server.CallForErrorAsync("execute_sql", Arguments("execute_sql", "app"));

        Assert.Equal("connection_error", error.GetProperty("code").GetString());
        string reply = error.GetRawText();
        Assert.DoesNotContain("127.0.0.1", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("reader", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-pw", reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_write_in_restricted_mode_is_refused()
    {
        await using InMemoryMcpServer server = await StartLockedAsync(unrestricted: false);
        Dictionary<string, object?> arguments = Arguments("execute_sql", "app");
        arguments["read_only"] = false;

        JsonElement error = await server.CallForErrorAsync("execute_sql", arguments);

        Assert.Equal("read_only", error.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("list_schemas", "limit", 0, "invalid_limit")]
    [InlineData("list_schemas", "limit", 1001, "invalid_limit")]
    [InlineData("list_objects", "offset", -1, "invalid_offset")]
    [InlineData("list_objects", "offset", 1000001, "invalid_offset")]
    [InlineData("list_objects", "type", "index", "invalid_type")]
    [InlineData("get_object_details", "type", "index", "invalid_type")]
    [InlineData("get_object_details", "section", "rows", "invalid_section")]
    [InlineData("get_object_details", "name", "", "invalid_object")]
    [InlineData("analyze_db_health", "section", "cpu", "invalid_section")]
    [InlineData("get_top_queries", "order_by", "cpu", "invalid_order")]
    [InlineData("explain_query", "format", "xml", "invalid_format")]
    [InlineData("list_schemas", "limit", 1, "invalid_target")]
    [InlineData("list_schemas", "limit", 1000, "invalid_target")]
    [InlineData("list_objects", "offset", 1000000, "invalid_target")]
    [InlineData("list_objects", "type", " Materialized View ", "invalid_target")]
    [InlineData("list_objects", "type", "PROCEDURE", "invalid_target")]
    [InlineData("get_object_details", "section", " Definition ", "invalid_target")]
    [InlineData("analyze_db_health", "section", "Blocking", "invalid_target")]
    [InlineData("get_top_queries", "order_by", "READS", "invalid_target")]
    [InlineData("explain_query", "format", "JSON", "invalid_target")]
    public async Task An_argument_value_is_checked_before_the_database_is_selected(string tool, string argument, object value, string code)
    {
        await using InMemoryMcpServer server = await StartLockedAsync();
        Dictionary<string, object?> arguments = Arguments(tool, Outside);
        arguments[argument] = value;

        JsonElement error = await server.CallForErrorAsync(tool, arguments);

        Assert.Equal(code, error.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("CREATE INDEX ON orders (id)", 16, false, "invalid_target")]
    [InlineData("create unique index on orders (id)", 1, false, "invalid_target")]
    [InlineData("CREATE INDEX ON orders (id)", 17, false, "invalid_index")]
    [InlineData("DROP INDEX orders_id", 1, false, "invalid_index")]
    [InlineData("CREATE INDEX ON orders (id)", 1, true, "invalid_options")]
    public async Task Index_candidates_are_checked_before_the_database_is_selected(string candidate, int count, bool analyze, string code)
    {
        await using InMemoryMcpServer server = await StartLockedAsync();
        Dictionary<string, object?> arguments = Arguments("explain_query", Outside);
        arguments["indexes"] = Enumerable.Repeat(candidate, count).ToArray();
        arguments["analyze"] = analyze;

        JsonElement error = await server.CallForErrorAsync("explain_query", arguments);

        Assert.Equal(code, error.GetProperty("code").GetString());
    }
}
