// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

/// <summary>Each failed call leaves one log entry that says what kind of failure it was and nothing about the data.</summary>
public sealed class FailureLogTests
{
    private const string Secret = "synthetic-secret-value";

    private static LogEntry AssertOneEntry(LogCapture logs, LogLevel level, string message)
    {
        LogEntry entry = Assert.Single(logs.Own);
        Assert.Equal(message, entry.Message);
        Assert.Equal(level, entry.Level);
        // A logger prints an attached exception with its message, so none may be attached.
        Assert.Null(entry.Exception);
        return entry;
    }

    public static TheoryData<Exception, LogLevel, string> Failures => new()
    {
        { new InvalidOperationException(Secret), LogLevel.Error, "code internal_error, SQLSTATE none, exception InvalidOperationException" },
        { new ToolException("invalid_target", Secret), LogLevel.Information, "code invalid_target, SQLSTATE none, exception ToolException" },
        { new PostgresException(Secret, "ERROR", "ERROR", "42601", detail: Secret, hint: Secret), LogLevel.Information, "code postgresql_error, SQLSTATE 42601, exception PostgresException" },
        { new PostgresException(Secret, "ERROR", "ERROR", "57014"), LogLevel.Information, "code timeout, SQLSTATE 57014, exception PostgresException" },
        { new NpgsqlException(Secret, new TimeoutException(Secret)), LogLevel.Information, "code timeout, SQLSTATE none, exception NpgsqlException" },
        { new NpgsqlException(Secret), LogLevel.Information, "code connection_error, SQLSTATE none, exception NpgsqlException" }
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task A_failure_logs_its_code_state_and_type_only(Exception failure, LogLevel level, string expected)
    {
        using var logs = new LogCapture();
        using var factory = new LoggerFactory([logs]);
        var reply = new ToolReply(ToolCallHost.Options(null), factory.CreateLogger<ToolReply>());

        await reply.Run("execute_sql", Secret, () => throw failure);

        AssertOneEntry(logs, level, "Tool call failed: tool execute_sql, " + expected);
    }

    [Fact]
    public async Task Success_and_cancellation_log_nothing_and_an_oversized_result_is_a_failure()
    {
        using var logs = new LogCapture();
        using var factory = new LoggerFactory([logs]);
        var reply = new ToolReply(ToolCallHost.Options(null), factory.CreateLogger<ToolReply>());

        await reply.Run("execute_sql", "app", static () => Task.FromResult<object>(new { value = 1 }));
        await Assert.ThrowsAsync<OperationCanceledException>(() => reply.Run("execute_sql", "app", static () => throw new OperationCanceledException()));
        Assert.Empty(logs.Own);
        await reply.Run("execute_sql", "app", static () => Task.FromResult<object>(new { value = new string('x', 65536) }));

        AssertOneEntry(logs, LogLevel.Information, "Tool call failed: tool execute_sql, code result_too_large, SQLSTATE none, exception none");
    }

    [Fact]
    public async Task An_argument_error_is_logged_without_the_argument()
    {
        await using ToolCallHost host = await ToolCallHost.StartAsync();

        await host.FailAsync("execute_sql", """{"database":"synthetic-secret-value","sql":{"synthetic-secret-value":1}}""");

        AssertOneEntry(host.Logs, LogLevel.Information, "Tool call failed: tool execute_sql, code invalid_arguments, SQLSTATE none, exception none");
    }

    [Theory]
    [InlineData("list_databases", "{}")]
    [InlineData("list_schemas", """{"database":"app"}""")]
    [InlineData("list_objects", """{"database":"app"}""")]
    [InlineData("get_object_details", """{"database":"app","schema":"synthetic-secret-value","name":"synthetic-secret-value"}""")]
    [InlineData("execute_sql", """{"database":"app","sql":"SELECT $1 AS \"synthetic-secret-value\"","parameters":["synthetic-secret-value"]}""")]
    [InlineData("explain_query", """{"database":"app","sql":"SELECT 'synthetic-secret-value'"}""")]
    [InlineData("analyze_db_health", """{"database":"app"}""")]
    [InlineData("get_top_queries", """{"database":"app"}""")]
    [InlineData("analyze_indexes", """{"database":"app"}""")]
    public async Task An_unreachable_server_logs_the_tool_but_no_connection_detail(string tool, string arguments)
    {
        // A bound socket that does not listen keeps the port reserved and refuses every connection.
        using var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        string server = $"Host=127.0.0.1;Port={((IPEndPoint)closed.LocalEndPoint!).Port}";
        await using ToolCallHost host = await ToolCallHost.StartAsync(ToolCallHost.Options(null, server));

        JsonElement reply = await host.FailAsync(tool, arguments);

        Assert.Equal("connection_error", reply.GetProperty("error").GetProperty("code").GetString());
        LogEntry entry = AssertOneEntry(host.Logs, LogLevel.Information, $"Tool call failed: tool {tool}, code connection_error, SQLSTATE none, exception NpgsqlException");
        Assert.All([Secret, "127.0.0.1", "synthetic-user", "synthetic-pw", "app", "primary"], value => Assert.DoesNotContain(value, entry.Message, StringComparison.Ordinal));
    }
}
