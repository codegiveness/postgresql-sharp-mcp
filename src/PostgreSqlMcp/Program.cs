// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PostgreSqlMcp;
using PostgreSqlMcp.Core;
using PostgreSqlMcp.Tools;

if (args is [NpmInstaller.Argument]) return await NpmInstaller.RunAsync();
if (args.Contains(HelpText.HelpOption, StringComparer.Ordinal) || args.Contains(HelpText.ShortHelpOption, StringComparer.Ordinal))
{
    Console.WriteLine(HelpText.Text);
    return 0;
}
if (args.Contains(HelpText.VersionOption, StringComparer.Ordinal))
{
    Console.WriteLine("postgresql-sharp-mcp " + Assembly.GetExecutingAssembly().GetName().Version);
    return 0;
}
ServerOptions options;
try { options = ServerOptions.Parse(args, Environment.GetEnvironmentVariable); }
catch (ToolException ex) { await Console.Error.WriteLineAsync($"[startup] {ex.Message}"); return 1; }
var checks = new StartupChecks(options, Console.Error);
if (await checks.ReadLogLevelAsync() is not { } logLevel) return 1;
await checks.WarnTlsAsync();
if (options.Validate) return await checks.ValidateAsync();
if (!await checks.CheckDatabaseLockAsync()) return 1;
// Disable default file watchers/providers; stdout belongs exclusively to MCP.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
builder.Logging.SetMinimumLevel(logLevel).AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
// SDK diagnostics include complete JSON-RPC bodies, including SQL, parameters and results.
// Provider diagnostics may also contain SQL or server-controlled exception text.
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.None).AddFilter("Npgsql", LogLevel.None);
// The host logs a failure with its full exception before RunAsync throws it; the fixed line below replaces that by default.
if (logLevel > LogLevel.Debug) builder.Logging.AddFilter("Microsoft.Extensions.Hosting.Internal.Host", LogLevel.None);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<DatabaseRegistry>();
builder.Services.AddSingleton<SqlExecutor>();
builder.Services.AddPostgreSqlTools(options);
builder.Services.AddMcpServer(o => o.ServerInstructions = ToolRegistration.Instructions(options)).WithStdioServerTransport();
using IHost host = builder.Build();
try { await host.RunAsync(); }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // A failed stdio transport.
{
    await Console.Error.WriteLineAsync($"[startup] The server stopped on an unrecoverable host error ({ex.GetType().Name}).");
    return 1;
}
return 0;
