// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

/// <summary>Arguments that cannot be passed to a tool are named to the caller; everything a tool accepted before is still accepted.</summary>
public sealed class ArgumentErrorTests
{
    private const string Secret = "synthetic-secret-value";

    [Theory]
    [InlineData("execute_sql", """{"database":"other"}""", "Missing required argument 'sql'.")]
    [InlineData("execute_sql", """{"database":"other","SQL":"SELECT 1"}""", "Missing required argument 'sql'.")]
    [InlineData("get_object_details", """{"database":"other","schema":"public"}""", "Missing required argument 'name'.")]
    [InlineData("execute_sql", """{"database":"other","sql":5}""", "Argument 'sql' has a wrong type or value; expected string.")]
    [InlineData("execute_sql", """{"database":"other","sql":{"text":"synthetic-secret-value"}}""", "Argument 'sql' has a wrong type or value; expected string.")]
    [InlineData("execute_sql", """{"database":"other","sql":["synthetic-secret-value"]}""", "Argument 'sql' has a wrong type or value; expected string.")]
    [InlineData("list_objects", """{"database":"other","schema":true}""", "Argument 'schema' has a wrong type or value; expected string or null.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","limit":"synthetic-secret-value"}""", "Argument 'limit' has a wrong type or value; expected integer or null.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","limit":2.5}""", "Argument 'limit' has a wrong type or value; expected integer or null.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","limit":99999999999}""", "Argument 'limit' has a wrong type or value; expected integer or null.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","offset":null}""", "Argument 'offset' has a wrong type or value; expected integer.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","read_only":"false"}""", "Argument 'read_only' has a wrong type or value; expected boolean.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","read_only":null}""", "Argument 'read_only' has a wrong type or value; expected boolean.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","parameters":"synthetic-secret-value"}""", "Argument 'parameters' has a wrong type or value; expected array or null.")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","parameters":{"synthetic-secret-value":1}}""", "Argument 'parameters' has a wrong type or value; expected array or null.")]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","indexes":"synthetic-secret-value"}""", "Argument 'indexes' has a wrong type or value; expected array of (string or null) or null.")]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","indexes":[7]}""", "Argument 'indexes' has a wrong type or value; expected array of (string or null) or null.")]
    public async Task An_argument_that_cannot_be_bound_is_named_with_its_expected_type(string tool, string arguments, string message)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        JsonElement reply = await host.FailAsync(tool, arguments);

        Assert.Equal("other", reply.GetProperty("database").GetString());
        Assert.Equal(["database", "error"], reply.EnumerateObject().Select(static item => item.Name));
        JsonElement error = reply.GetProperty("error");
        Assert.Equal(["code", "message"], error.EnumerateObject().Select(static item => item.Name));
        Assert.Equal("invalid_arguments", error.GetProperty("code").GetString());
        Assert.Equal(message, error.GetProperty("message").GetString());
        Assert.DoesNotContain(Secret, reply.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"sql":"SELECT 1"}""", "Missing required argument 'database'.")]
    [InlineData("{}", "Missing required argument 'database'.")]
    [InlineData("""{"database":null,"sql":"SELECT 1"}""", "Argument 'database' has a wrong type or value; expected string.")]
    [InlineData("""{"database":5,"sql":"SELECT 1"}""", "Argument 'database' has a wrong type or value; expected string.")]
    public async Task The_reply_names_no_database_when_none_was_supplied_as_a_string(string arguments, string message)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        JsonElement reply = await host.FailAsync("execute_sql", arguments);

        Assert.Equal(JsonValueKind.Null, reply.GetProperty("database").ValueKind);
        Assert.Equal("invalid_arguments", reply.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(message, reply.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_tool_without_a_database_argument_reports_the_empty_name_of_its_other_errors()
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        JsonElement unbound = await host.FailAsync("list_databases", """{"limit":[]}""");
        JsonElement refused = await host.FailAsync("list_databases", """{"limit":-1}""");

        Assert.Equal("invalid_arguments", unbound.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("", refused.GetProperty("database").GetString());
        Assert.Equal("", unbound.GetProperty("database").GetString());
    }

    /// <summary>These passed argument binding before argument errors were reported, so each still reaches the tool and gets the tool's own answer.</summary>
    [Theory]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","limit":"2","offset":"3"}""", "invalid_target")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","limit":null,"target":null,"parameters":null}""", "invalid_target")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT $1","parameters":[1,"a",null,true]}""", "invalid_target")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT 1","unknown":{"a":1}}""", "invalid_target")]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","indexes":[]}""", "invalid_target")]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","indexes":[null]}""", "invalid_index")]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","format":"xml"}""", "invalid_format")]
    [InlineData("explain_query", """{"database":"other","sql":null}""", "invalid_sql")]
    [InlineData("execute_sql", """{"database":"other","sql":"SELECT $1","parameters":[{"k":1}]}""", "invalid_parameters")]
    [InlineData("get_object_details", """{"database":"other","schema":"a","name":"b","section":null}""", "invalid_section")]
    public async Task Arguments_the_binder_accepts_still_reach_the_tool(string tool, string arguments, string code)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        JsonElement reply = await host.FailAsync(tool, arguments);

        Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("explain_query", """{"database":"other","sql":"SELECT 1","format":null}""", "format")]
    [InlineData("analyze_db_health", """{"database":"other","section":null}""", "section")]
    [InlineData("get_top_queries", """{"database":"other","order_by":null}""", "order_by")]
    public async Task A_null_option_is_an_argument_error_and_not_a_server_failure(string tool, string arguments, string argument)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        JsonElement reply = await host.FailAsync(tool, arguments);

        Assert.Equal("other", reply.GetProperty("database").GetString());
        Assert.Equal("invalid_arguments", reply.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal($"Argument '{argument}' has a wrong type or value; expected string.", reply.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(LogLevel.Information, Assert.Single(host.Logs.Own).Level);
    }

    [Fact]
    public async Task An_unknown_tool_keeps_the_protocol_error()
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(async () => await host.CallAsync("no_such_tool", "{}"));
    }

    public static TheoryData<Exception> Bugs => new() { new ArgumentException(Secret), new JsonException(Secret) };

    [Theory]
    [MemberData(nameof(Bugs), DisableDiscoveryEnumeration = true)]
    public async Task An_exception_thrown_inside_a_tool_is_not_an_argument_error(Exception bug)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync(configure: services =>
            services.AddSingleton(McpServerTool.Create(string (string value) => throw bug, new McpServerToolCreateOptions { Name = "broken" })));

        AssertSdkError(await host.CallAsync("broken", """{"value":"x"}"""), "broken");
    }

    [Theory]
    [MemberData(nameof(Bugs), DisableDiscoveryEnumeration = true)]
    public async Task An_exception_from_resolving_the_services_of_a_tool_is_not_an_argument_error(Exception bug)
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync(configure: services =>
            services.AddSingleton<SqlExecutor>(_ => throw bug));

        AssertSdkError(await host.CallAsync("execute_sql", """{"database":"other","sql":"SELECT 1"}"""), "execute_sql");
    }

    private static void AssertSdkError(CallToolResult result, string tool)
    {
        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        Assert.Equal($"An error occurred invoking '{tool}'.", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }
}
