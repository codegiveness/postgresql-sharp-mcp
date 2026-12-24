// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>Exit behavior of the built server process. It opens no database connection before a tool call.</summary>
public sealed class ServerExitTests : IDisposable
{
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    [Fact]
    public async Task Failed_stdio_transport_exits_1_with_one_redacted_line()
    {
        // Reading a write-only handle fails, which is what makes the transport's background service fault.
        using SafeFileHandle unreadable = File.OpenHandle(Path.Combine(_temporary.Path, "stdin"), FileMode.Create, FileAccess.Write);

        (int exitCode, string output, string error) = await RunServerAsync(unreadable);

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        // Which of the two handled types the runtime throws for this handle depends on the operating system.
        Assert.Matches(@"\A\[startup\] The server stopped on an unrecoverable host error \((UnauthorizedAccess|IO)Exception\)\.\r?\n\z", error);
    }

    [Fact]
    public async Task End_of_input_exits_0_silently()
    {
        (int exitCode, string output, string error) = await RunServerAsync(input: null);

        Assert.Equal(0, exitCode);
        Assert.Empty(output);
        Assert.Empty(error);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunServerAsync(SafeFileHandle? input)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "PostgreSqlMcp.dll")])
        {
            RedirectStandardInput = input is null,
            StandardInputHandle = input,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string name in start.Environment.Keys.Where(static name => name.StartsWith("POSTGRES_", StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(name);
        start.Environment["POSTGRES_CONNECTION_STRING"] = "Host=127.0.0.1;Port=1;Username=synthetic;Database=synthetic";

        using Process process = Process.Start(start)!;
        try
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            if (input is null) process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
