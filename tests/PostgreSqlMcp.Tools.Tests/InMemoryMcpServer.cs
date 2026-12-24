// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

/// <summary>
/// The real tools behind a real MCP client, connected by two in-memory pipes: requests and replies cross the JSON-RPC wire format
/// without a process or a database. The server is built only through the registration API that the application uses.
/// </summary>
internal sealed class InMemoryMcpServer : IAsyncDisposable
{
    private readonly Pipe _clientToServer = new();
    private readonly Pipe _serverToClient = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly ServiceProvider _services;
    private readonly Task _run;
    private McpClient? _client;

    private InMemoryMcpServer(ServerOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(options);
        services.AddSingleton<DatabaseRegistry>();
        services.AddSingleton<SqlExecutor>();
        services.AddPostgreSqlTools(options);
        services.AddMcpServer(server => server.ServerInstructions = ToolRegistration.Instructions(options))
            .WithStreamServerTransport(_clientToServer.Reader.AsStream(), _serverToClient.Writer.AsStream());
        _services = services.BuildServiceProvider(validateScopes: true);
        _run = RunAsync();
    }

    public McpClient Client => _client ?? throw new InvalidOperationException("The client is not connected.");

    /// <summary>Options for one <c>primary</c> profile; the default host is a reserved name that can never resolve.</summary>
    public static ServerOptions Options(bool unrestricted = true, string[]? lockedTo = null, bool strict = false, string server = "Host=db.example.test") => new()
    {
        Targets = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["primary"] = new Npgsql.NpgsqlConnectionStringBuilder(server)
            {
                Database = "app",
                Username = "reader",
                Password = "synthetic-pw"
            }.ConnectionString
        }),
        Unrestricted = unrestricted,
        AllowedDatabases = lockedTo,
        StrictDatabaseLock = strict
    };

    public static async Task<InMemoryMcpServer> StartAsync(ServerOptions options)
    {
        var server = new InMemoryMcpServer(options);
        try
        {
            server._client = await McpClient.CreateAsync(
                new StreamClientTransport(server._clientToServer.Writer.AsStream(), server._serverToClient.Reader.AsStream()),
                cancellationToken: TestContext.Current.CancellationToken);
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    public ValueTask<CallToolResult> CallAsync(string tool, Dictionary<string, object?> arguments) =>
        Client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>Calls a tool that must fail, checks the shape every structured error shares, and returns its <c>error</c> object.</summary>
    public async Task<JsonElement> CallForErrorAsync(string tool, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await CallAsync(tool, arguments);

        Assert.True(result.IsError, tool);
        JsonElement reply = Assert.NotNull(result.StructuredContent);
        // Clients that ignore structured content must read the same error from the text block.
        using var text = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.True(JsonElement.DeepEquals(reply, text.RootElement), tool);
        Assert.Equal(arguments.GetValueOrDefault("database") ?? "", reply.GetProperty("database").GetString());
        return reply.GetProperty("error");
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _clientToServer.Writer.CompleteAsync();
        try { await _run; }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        await _services.DisposeAsync();
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        try { await _services.GetRequiredService<McpServer>().RunAsync(_stop.Token); }
        // A server that stops early ends the client's input, so a test fails at once instead of waiting for a reply.
        finally { await _serverToClient.Writer.CompleteAsync(); }
    }
}
