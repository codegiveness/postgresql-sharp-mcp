// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>
/// The shared runner's per-call output policy decides what reaches the console; a credential must never be echoed.
/// These tests replace the process-wide <see cref="Console"/> writers, so nothing may run beside them.
/// </summary>
[CollectionDefinition(nameof(OutputPolicyTests), DisableParallelization = true)]
[Collection(nameof(OutputPolicyTests))]
public sealed class OutputPolicyTests
{
    private const string Secret = "synthetic-credential-0123456789";

    private static async Task<(ProcessResult Result, string Echoed)> RunAsync(OutputPolicy policy)
    {
        (string shell, string[] arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", (string[])["/d", "/c", $"echo out:{Secret}& echo err:{Secret} 1>&2& exit 3"])
            : ("/bin/sh", ["-c", $"echo out:{Secret}; echo err:{Secret} >&2; exit 3"]);
        TextWriter originalOut = Console.Out, originalError = Console.Error;
        using StringWriter echoedOut = new(), echoedError = new();
        Console.SetOut(echoedOut);
        Console.SetError(echoedError);
        try
        {
            ProcessResult result = await ProcessRunner.RunAsync(new(shell, arguments) { Timeout = TimeSpan.FromSeconds(10), Output = policy });
            return (result, echoedOut.ToString() + echoedError);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Capture_returns_the_raw_output_without_an_echo()
    {
        (ProcessResult result, string echoed) = await RunAsync(OutputPolicy.Capture);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains(Secret, result.Output, StringComparison.Ordinal);
        Assert.Contains(Secret, result.Error, StringComparison.Ordinal);
        Assert.Empty(echoed);
    }

    [Fact]
    public async Task Suppress_discards_the_output_without_an_echo()
    {
        (ProcessResult result, string echoed) = await RunAsync(OutputPolicy.Suppress);

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Empty(result.Error);
        Assert.Empty(echoed);
    }

    [Fact]
    public async Task Redact_returns_and_echoes_the_output_without_the_secret()
    {
        (ProcessResult result, string echoed) = await RunAsync(OutputPolicy.Redact([Secret, null, ""]));

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("out:***", result.Output, StringComparison.Ordinal);
        Assert.Contains("err:***", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Output + result.Error, StringComparison.Ordinal);
        Assert.Contains("out:***", echoed, StringComparison.Ordinal);
        Assert.Contains("err:***", echoed, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, echoed, StringComparison.Ordinal);
    }
}
