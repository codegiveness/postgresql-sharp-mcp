// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>A blocked child process must fail with its own deadline, and an owned child must not outlive it.</summary>
public sealed class ProcessDeadlineTests : IDisposable
{
    // The child must have written its PID before the deadline; Windows PowerShell needs seconds to start.
    private static readonly int Deadline = OperatingSystem.IsWindows() ? 15 : 2;
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    private string PidFile => Path.Combine(_temporary.Path, "child.pid");

    private string ShellPidFile => "'" + PidFile.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";

    private string PowerShellPidFile => "'" + PidFile.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A child that blocks on its pipes: a POSIX shell script, or its PowerShell equivalent on Windows.</summary>
    private static Command Child(string shell, string powerShell) => OperatingSystem.IsWindows()
        ? new("powershell.exe", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(powerShell)))
        : new("/bin/sh", "-c", shell);

    [Fact]
    public async Task Blocked_stdin_ends_at_the_deadline_and_the_child_is_killed()
    {
        try
        {
            // More input than a pipe can hold: the child intentionally never reads it.
            await ExpectDeadlineAsync(Processes.RunAsync(Child($"echo $$ > {ShellPidFile}; exec sleep 30",
                $"Set-Content -LiteralPath {PowerShellPidFile} -Value $PID; Start-Sleep 30"),
                input: new string('x', 1_048_576), timeout: Deadline), Deadline + 8);

            Assert.False(IsRunning(await ReadPidAsync()), "Timed-out stdin writer left its child running.");
        }
        finally { await TerminateAsync(); }
    }

    [Fact]
    public async Task Output_pipes_kept_open_by_a_descendant_end_at_the_deadline()
    {
        try
        {
            // The parent exits, but its descendant retains both redirected output pipes.
            await ExpectDeadlineAsync(Processes.RunAsync(Child($"sleep 30 & echo $! > {ShellPidFile}; exit 0",
                $"$child = Start-Process ping.exe -ArgumentList '-n','31','127.0.0.1' -NoNewWindow -PassThru; Set-Content -LiteralPath {PowerShellPidFile} -Value $child.Id; exit 0"),
                timeout: Deadline), Deadline + 8);
        }
        finally
        {
            // An already-orphaned descendant is no longer in Process.Kill's owned tree.
            await TerminateAsync();
        }
    }

    [Fact]
    public async Task A_blocked_mcp_request_ends_at_the_deadline_and_disposal_is_bounded()
    {
        const string initialized = """{"jsonrpc":"2.0","id":1,"result":{"serverInfo":{"name":"blocked-input","version":"1"}}}""";
        McpClient? client = null;
        try
        {
            client = await McpClient.StartAsync(Child(
                $"echo $$ > {ShellPidFile}; read -r request; printf '%s\\n' '{initialized}'; read -r notification; exec sleep 60",
                $"Set-Content -LiteralPath {PowerShellPidFile} -Value $PID; $null = [Console]::In.ReadLine(); [Console]::Out.WriteLine('{initialized}'); $null = [Console]::In.ReadLine(); Start-Sleep 60"),
                Processes.CleanEnvironment());
            await ExpectDeadlineAsync(client.RequestAsync("tools/call", new { payload = new string('x', 1_048_576) }), 35);
            McpClient connected = client;
            // Keep the test responsive even if stdin disposal regresses to a synchronous flush.
            await ExpectDeadlineAsync(Task.Run(async () => await connected.DisposeAsync(), TestContext.Current.CancellationToken), 15);
            client = null;

            Assert.False(IsRunning(await ReadPidAsync()), "Failed MCP writer cleanup left its child running.");
        }
        finally
        {
            await TerminateAsync();
            if (client is not null) await client.DisposeAsync();
        }
    }

    /// <summary>The operation itself must fail with a timeout; running into the outer limit is a failure.</summary>
    private static async Task ExpectDeadlineAsync(Task operation, int timeout = 10)
    {
        await Assert.ThrowsAsync<TimeoutException>(() => operation.WaitAsync(TimeSpan.FromSeconds(timeout), TestContext.Current.CancellationToken));

        Assert.True(operation.IsFaulted, "The blocked subprocess did not fail with its own deadline.");
        Assert.IsType<TimeoutException>(operation.Exception?.InnerException, exactMatch: false);
    }

    private async Task<int> ReadPidAsync() =>
        int.Parse(await File.ReadAllTextAsync(PidFile, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private async Task TerminateAsync()
    {
        if (!File.Exists(PidFile)) return;
        try
        {
            using var process = Process.GetProcessById(await ReadPidAsync());
            await ProcessRunner.KillTreeAsync(process);
        }
        catch (ArgumentException) { }
    }
}
