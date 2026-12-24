// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PostgreSqlMcp.Verify;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string root = RepositoryRoot.Find() ?? throw new VerificationException("Run the verifier from the repository or a child directory.");
            if (args is ["integration"])
                await Integration.RunAsync(root);
            else if (args is ["integration", "--no-build"])
                await Integration.RunAsync(root, build: false);
            else if (args is ["integration", "--server", var server])
                await Integration.RunAsync(root, build: false, Path.GetFullPath(server));
            else if (args is ["coverage", .. var coverageOptions])
                await Coverage.RunAsync(root, coverageOptions);
            else if (args is ["sarif", "--baseline", var baseline, "--candidate", var candidate])
                SarifGate.Run(baseline, candidate, Console.Out);
            else if (args is ["install-tool", var toolName, "--output", var toolOutput])
                Console.WriteLine($"Installed {await PinnedTools.InstallAsync(PinnedTools.Get(toolName), toolOutput)} (SHA-256 verified).");
            else if (args is ["install-tool-regressions"])
                await ToolInstallerRegressions.RunAsync();
            else if (args is ["workflows"])
                await SecurityScans.AuditWorkflowsAsync(root);
            else if (args is ["endpoints"])
                await EndpointAllowlist.RunAsync(root);
            else if (args is ["secret-detectors"])
                await SecurityScans.VerifySecretDetectorsAsync(root);
            else if (args is ["sarif-regressions"])
                SarifRegression.Run();
            else if (args is ["release-regressions"])
                ReleaseRegressions.Run();
            else if (args is ["version"])
                VersionCheck.Run(root);
            else if (args is ["pr-title"])
                PullRequestTitle.Run(Environment.GetEnvironmentVariable("PR_TITLE"));
            else if (args.Length > 0 && args[0] == "package-vulnerabilities")
            {
                string packages = Path.Combine(root, "artifacts", "packages");
                string? archives = null;
                for (int i = 1; i < args.Length;)
                {
                    string option = args[i++];
                    Check.That(i < args.Length, "Missing package-vulnerabilities option value.");
                    string value = Path.GetFullPath(args[i++]);
                    switch (option)
                    {
                        case "--artifacts": packages = value; break;
                        case "--archives": archives = value; break;
                        default: throw new VerificationException("Unknown package-vulnerabilities option.");
                    }
                }
                await PackageVulnerabilities.RunAsync(root, packages, archives);
            }
            else if (args.Length > 0 && args[0] == "packages")
            {
                string artifacts = Path.Combine(root, "artifacts", "packages");
                string? targetsFile = null;
                bool installationOnly = false;
                for (int i = 1; i < args.Length;)
                {
                    string option = args[i++];
                    if (option == "--installation-only")
                    {
                        installationOnly = true;
                        continue;
                    }
                    Check.That(i < args.Length, "Missing verifier option value.");
                    string value = args[i++];
                    switch (option)
                    {
                        case "--artifacts": artifacts = Path.GetFullPath(value); break;
                        case "--targets-file": targetsFile = Path.GetFullPath(value); break;
                        default: throw new VerificationException("Unknown verifier option.");
                    }
                }
                Check.That(!installationOnly || targetsFile is null, "--installation-only cannot be combined with --targets-file.");
                await Packages.RunAsync(root, artifacts, targetsFile, installationOnly);
            }
            else
                throw new VerificationException("Usage: integration [--no-build | --server published-executable] | coverage [--output directory] [--threshold line-percent] | packages [--artifacts directory] [--targets-file disposable-targets.json | --installation-only] | package-vulnerabilities [--artifacts directory] [--archives directory] | sarif --baseline directory --candidate directory | sarif-regressions | release-regressions | version | pr-title (reads PR_TITLE) | " + PinnedTools.Usage + " | install-tool-regressions | workflows | endpoints | secret-detectors");
            return 0;
        }
        catch (Exception ex)
        {
            // Unexpected parser/provider/process exceptions can embed inputs, including credentials.
            await Console.Error.WriteLineAsync(ex is VerificationException ? ex.Message : $"Verification failed ({ex.GetType().Name}); sensitive exception details suppressed.");
            return 1;
        }
    }
}

internal sealed class VerificationException(string message) : Exception(message)
{
}

internal static class Check
{
    public static void That(bool condition, string description)
    {
        if (!condition) throw new VerificationException(description);
    }

    public static void Equal(JsonNode? actual, object? expected, string description) =>
        That(JsonNode.DeepEquals(actual, JsonSerializer.SerializeToNode(expected)), description);

    public static string Text(this JsonNode? node) => node!.GetValue<string>();
    public static int Int(this JsonNode? node) => node!.GetValue<int>();
    public static long Long(this JsonNode? node) => node!.GetValue<long>();
    public static double Number(this JsonNode? node) => node!.GetValue<double>();
    public static bool Flag(this JsonNode? node) => node!.GetValue<bool>();
    public static JsonArray Array(this JsonNode? node) => node!.AsArray();
    public static IEnumerable<Dictionary<string, JsonNode?>> Rows(JsonNode page)
    {
        string[] names = [.. page["columns"].Array().Select(c => c!["name"].Text())];
        return page["rows"].Array().Select(row => names.Zip(row.Array()).ToDictionary(pair => pair.First, pair => pair.Second));
    }

    public static void Confidential(string text, params string[] secrets) =>
        That(secrets.All(secret => !text.Contains(secret, StringComparison.Ordinal)), "Diagnostic output exposed sensitive input or result data.");
}

internal sealed record Command(string File, params string[] Arguments)
{
    public string? WorkingDirectory { get; init; }
    public int InitializationTimeoutSeconds { get; init; } = 20;
    public Command With(params string[] arguments) => this with { Arguments = [.. Arguments, .. arguments] };
}

internal static class Processes
{
    public static Dictionary<string, string> CleanEnvironment() => Environment.GetEnvironmentVariables()
        .Cast<System.Collections.DictionaryEntry>()
        .Where(static entry => !((string)entry.Key).StartsWith("POSTGRES_", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(static entry => (string)entry.Key, static entry => (string)entry.Value!, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static ProcessSpec Spec(Command command, IReadOnlyDictionary<string, string>? environment, string? directory, TimeSpan timeout) =>
        new(command.File, command.Arguments)
        {
            Timeout = timeout,
            // Output is never echoed: it can contain credentials, so callers inspect it deliberately.
            Output = OutputPolicy.Capture,
            RedirectInput = true,
            WorkingDirectory = directory ?? command.WorkingDirectory,
            Environment = environment?.ToDictionary(static pair => pair.Key, static pair => (string?)pair.Value),
            ClearEnvironment = environment is not null
        };

    public static Process Start(Command command, IReadOnlyDictionary<string, string>? environment = null, string? directory = null)
    {
        try { return ProcessRunner.Start(Spec(command, environment, directory, Timeout.InfiniteTimeSpan)); }
        catch (ArgumentException exception) { throw new VerificationException(exception.Message); }
    }

    public static async Task<ProcessResult> RunAsync(Command command, IReadOnlyDictionary<string, string>? environment = null,
        int? expected = 0, string? input = null, int timeout = 45, string? directory = null)
    {
        ProcessResult result;
        try { result = await ProcessRunner.RunAsync(Spec(command, environment, directory, TimeSpan.FromSeconds(timeout)) with { Input = input }); }
        catch (ArgumentException exception) { throw new VerificationException(exception.Message); }
        if (expected is not null)
            Check.That(result.ExitCode == expected, $"{Path.GetFileName(command.File)} exited with status {result.ExitCode}; expected {expected}. Captured output suppressed to protect credentials.");
        return result;
    }

    public static string FindExecutable(string name)
    {
        string[] suffixes = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (string suffix in suffixes)
            {
                string file = Path.Combine(directory, name + suffix);
                if (File.Exists(file)) return Path.GetFullPath(file);
            }
        throw new VerificationException($"Required executable not found: {name}.");
    }
}

internal static partial class Unix
{
    [LibraryImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int kill(int pid, int signal);
    [LibraryImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial uint geteuid();
    public static bool IsRoot => !OperatingSystem.IsWindows() && geteuid() == 0;
    public static void Terminate(Process process) => Check.That(kill(process.Id, 15) == 0, "Could not deliver SIGTERM to native MCP process.");
}

internal sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("postgresql-mcp-verify-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
