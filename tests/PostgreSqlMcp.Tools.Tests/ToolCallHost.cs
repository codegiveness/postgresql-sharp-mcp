// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

internal sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

/// <summary>Keeps every log entry of any category, unfiltered.</summary>
internal sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    /// <summary>Entries of this application's own categories; the SDK's are switched off in the real host.</summary>
    public LogEntry[] Own => [.. _entries.Where(static entry => entry.Category.StartsWith("PostgreSqlMcp", StringComparison.Ordinal))];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose() { }

    private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue(new(category, logLevel, formatter(state, exception), exception));
    }
}

/// <summary>
/// The registered tools behind a real MCP client over in-memory pipes, with the logs captured. The default options lock the server to
/// <c>app</c>, so a call for another database answers <c>invalid_target</c> without connecting once its arguments are accepted.
/// </summary>
internal sealed class ToolCallHost : IAsyncDisposable
{
    private readonly Pipe _requests = new();
    private readonly Pipe _replies = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly ServiceProvider _services;
    private readonly Task _run;
    private McpClient? _client;

    private ToolCallHost(ServerOptions options, Action<IServiceCollection>? configure)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        services.AddSingleton(options);
        services.AddSingleton<DatabaseRegistry>();
        services.AddSingleton<SqlExecutor>();
        services.AddPostgreSqlTools(options);
        services.AddMcpServer().WithStreamServerTransport(_requests.Reader.AsStream(), _replies.Writer.AsStream());
        configure?.Invoke(services);
        _services = services.BuildServiceProvider(validateScopes: true);
        _run = RunAsync();
    }

    public LogCapture Logs { get; } = new();

    public static ServerOptions Options(string[]? lockedTo, string server = "Host=db.example.test") => new()
    {
        Targets = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["primary"] = new Npgsql.NpgsqlConnectionStringBuilder(server)
            {
                Database = "app",
                Username = "synthetic-user",
                Password = "synthetic-pw"
            }.ConnectionString
        }),
        AllowedDatabases = lockedTo
    };

    public static async Task<ToolCallHost> StartAsync(ServerOptions? options = null, Action<IServiceCollection>? configure = null)
    {
        var host = new ToolCallHost(options ?? Options(["app"]), configure);
        try
        {
            host._client = await McpClient.CreateAsync(
                new StreamClientTransport(host._requests.Writer.AsStream(), host._replies.Reader.AsStream()),
                cancellationToken: TestContext.Current.CancellationToken);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Calls a tool with the arguments of a JSON object, exactly as written.</summary>
    public ValueTask<CallToolResult> CallAsync(string tool, string arguments) =>
        _client!.CallToolAsync(new CallToolRequestParams
        {
            Name = tool,
            Arguments = JsonElement.Parse(arguments).EnumerateObject().ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)
        }, TestContext.Current.CancellationToken);

    /// <summary>Calls a tool that must fail with the structured error shape, and returns the whole reply.</summary>
    public async Task<JsonElement> FailAsync(string tool, string arguments)
    {
        CallToolResult result = await CallAsync(tool, arguments);

        Assert.True(result.IsError);
        JsonElement reply = Assert.NotNull(result.StructuredContent);
        string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(JsonElement.DeepEquals(reply, JsonElement.Parse(text)), text);
        return reply;
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _requests.Writer.CompleteAsync();
        try { await _run; }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        await _services.DisposeAsync();
        Logs.Dispose();
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        try { await _services.GetRequiredService<McpServer>().RunAsync(_stop.Token); }
        // A server that stops early ends the client's input, so a test fails at once instead of waiting for a reply.
        finally { await _replies.Writer.CompleteAsync(); }
    }
}
