// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

/// <summary>
/// The npm main package's postinstall step. It is part of the server because each platform package carries one runtime trimmed
/// to what this application uses; a second program could not share it (docs/adr/0007).
/// </summary>
internal static class NpmInstaller
{
    /// <summary>The only argument npm/package.json's postinstall script passes. Internal, so --help does not list it.</summary>
    internal const string Argument = "--npm-postinstall";

    internal static async Task<int> RunAsync()
    {
        try
        {
            await InstallAsync();
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or
            PlatformNotSupportedException or InvalidOperationException or Win32Exception)
        {
            await Console.Error.WriteLineAsync($"postgresql-sharp-mcp: {exception.Message}");
            return 1;
        }
    }

    private static async Task InstallAsync()
    {
        Architecture processArchitecture = RuntimeInformation.ProcessArchitecture;
        string architecture = processArchitecture == Architecture.X64 ? "x64" :
            processArchitecture == Architecture.Arm64 ? "arm64" :
            throw new PlatformNotSupportedException("Only x64 and arm64 are supported.");
        string platform = OperatingSystem.IsWindows() ? "win" :
            OperatingSystem.IsMacOS() ? "osx" :
            OperatingSystem.IsLinux() && !RuntimeInformation.RuntimeIdentifier.StartsWith("linux-musl", StringComparison.Ordinal) ? "linux" :
            throw new PlatformNotSupportedException("Supported platforms are Windows x64, glibc Linux x64/arm64, and macOS x64/arm64.");
        // The main package's postinstall runs this from the matching platform package's bin link, with the main
        // package as working directory. The payload (this executable's directory) is that platform package's runtime.
        string root = Environment.CurrentDirectory;
        string payload = AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(root, "package.json")) || !File.Exists(Path.Combine(root, "bin", "postgresql-sharp-mcp.exe")))
            throw new InvalidOperationException("Run this installer only through the npm package's postinstall script.");
        string source = Path.Combine(payload, OperatingSystem.IsWindows() ? "PostgreSqlMcp.exe" : "PostgreSqlMcp");
        if (!File.Exists(source))
            throw new InvalidDataException($"The packaged server executable is missing for {platform}-{architecture}.");

        foreach (string name in new[] { "PostgreSqlMcp.dll", "PostgreSqlMcp.deps.json", "PostgreSqlMcp.runtimeconfig.json" })
            if (!File.Exists(Path.Combine(payload, name)))
                throw new InvalidDataException($"The package is incomplete: {name} is missing from the {platform}-{architecture} runtime.");

        string bin = Path.Combine(root, "bin");
        foreach (string file in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
        {
            if (file == source)
                continue;
            string destination = Path.Combine(bin, Path.GetRelativePath(payload, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }

        // npm links bins before postinstall. Replace the real seed executable in place;
        // Unix symlinks and Windows cmd-shims continue to target this exact path.
        string executable = Path.Combine(bin, "postgresql-sharp-mcp.exe");
        File.Copy(source, executable, overwrite: true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        // Exercise the installed self-contained command, including its bundled runtime.
        using Process process = Process.Start(new ProcessStartInfo(executable, ["--version"]) { RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new InvalidOperationException("The bundled executable could not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await output;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            if (!string.IsNullOrWhiteSpace(error))
                await Console.Error.WriteAsync(error);
            throw new InvalidOperationException("The bundled executable could not start. Check that this OS supports the packaged .NET runtime and its native library prerequisites.");
        }
    }
}
