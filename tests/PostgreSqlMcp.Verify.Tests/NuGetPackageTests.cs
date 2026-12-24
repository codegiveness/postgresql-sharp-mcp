// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PostgreSqlMcp.Verify.Tests;

public sealed partial class NuGetPackageTests : IDisposable
{
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    [GeneratedRegex(@"\Atool\.(win|linux|osx)-(x64|arm64)\.1\.2\.3\.nupkg\z")]
    private static partial Regex RidPackageFileName();

    // The pointer package names the RID packages, so a registry must hold them first.
    [Fact]
    public void The_tool_is_one_package_per_rid_and_then_the_pointer()
    {
        string[] names = [.. NuGetTool.FileNames("tool", "1.2.3")];

        Assert.Equal(6, names.Length);
        Assert.Equal("tool.1.2.3.nupkg", names[^1]);
        Assert.All(names[..^1], static name => Assert.Matches(RidPackageFileName(), name));
        Assert.Distinct(names);
        Assert.Equal(names.Length, NuGetTool.PackageIds("tool").Count());
    }

    // Packs a dependency-free probe twice, more than the 2-second ZIP time resolution apart, with the property the package builder passes.
    [Fact]
    public async Task Packing_twice_with_the_fixed_timestamp_gives_identical_bytes()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Directory.CreateDirectory(Path.Combine(_temporary.Path, "probe")).FullName;
        await File.WriteAllTextAsync(Path.Combine(project, "Probe.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><PackageId>Probe</PackageId><Version>1.0.0</Version></PropertyGroup></Project>", cancellation);
        await File.WriteAllTextAsync(Path.Combine(project, "Probe.cs"), "internal sealed class Probe { }", cancellation);

        string first = await PackAsync(project, "first");
        await Task.Delay(TimeSpan.FromSeconds(2.5), cancellation);
        string second = await PackAsync(project, "second");

        Assert.Equal(await File.ReadAllBytesAsync(first, cancellation), await File.ReadAllBytesAsync(second, cancellation));
        await using ZipArchive package = await ZipFile.OpenReadAsync(first, cancellation);
        Assert.NotEmpty(package.Entries);
        Assert.All(package.Entries, static entry => Assert.Equal(ReleaseArchive.ZipTimestamp.DateTime, entry.LastWriteTime.DateTime));
    }

    private async Task<string> PackAsync(string project, string name)
    {
        string output = Path.Combine(_temporary.Path, name);
        foreach (string folder in new[] { "bin", "obj" })
            if (Directory.Exists(Path.Combine(project, folder))) Directory.Delete(Path.Combine(project, folder), recursive: true);
        await Processes.RunAsync(new(Processes.FindExecutable("dotnet"), "pack", "Probe.csproj", "-c", "Release", "-o", output,
            "-p:DeterministicTimestamp=" + ReleaseArchive.ZipTimestamp.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)), timeout: 300, directory: project);
        return Path.Combine(output, "Probe.1.0.0.nupkg");
    }
}
