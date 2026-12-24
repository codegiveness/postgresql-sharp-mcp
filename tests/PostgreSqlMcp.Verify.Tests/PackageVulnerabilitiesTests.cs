// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.IO.Compression;

namespace PostgreSqlMcp.Verify.Tests;

public sealed class PackageVulnerabilitiesTests : IDisposable
{
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    [Fact]
    public void Findings_fail_the_gate_with_identity_and_fix()
    {
        const string report = """
            {"SchemaVersion":2,"Results":[{"Target":"pkg/PostgreSqlMcp.deps.json","Vulnerabilities":[
              {"VulnerabilityID":"CVE-2026-1","PkgName":"Microsoft.NETCore.App.Runtime.linux-x64","InstalledVersion":"11.0.0","FixedVersion":"11.0.1","Severity":"HIGH"}]}]}
            """;

        VerificationException exception = Assert.Throws<VerificationException>(static () =>
            PackageVulnerabilities.Evaluate(report, 0, ["pkg/PostgreSqlMcp.deps.json"]));

        Assert.Contains("CVE-2026-1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Microsoft.NETCore.App.Runtime.linux-x64 11.0.0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("fixed in 11.0.1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_report_passes_only_when_every_manifest_was_analyzed()
    {
        const string report = """{"SchemaVersion":2,"Results":[{"Target":"pkg/PostgreSqlMcp.deps.json","Type":"dotnet-core"}]}""";

        PackageVulnerabilities.Evaluate(report, 0, ["pkg/PostgreSqlMcp.deps.json"]);

        VerificationException exception = Assert.Throws<VerificationException>(static () =>
            PackageVulnerabilities.Evaluate(report, 0, ["pkg/PostgreSqlMcp.deps.json", "other/PostgreSqlMcp.deps.json"]));
        Assert.Contains("other/PostgreSqlMcp.deps.json", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("not json", 0)]
    [InlineData("{}", 0)]
    public void Missing_or_malformed_report_fails_closed(string? report, int exitCode) =>
        Assert.Throws<VerificationException>(() => PackageVulnerabilities.Evaluate(report, exitCode, []));

    [Fact]
    public void Nonzero_exit_without_findings_fails_closed() =>
        Assert.Throws<VerificationException>(static () => PackageVulnerabilities.Evaluate("""{"SchemaVersion":2}""", 2, []));

    [Fact]
    public void Zip_entries_cannot_escape_the_extraction_directory()
    {
        string archive = Path.Combine(_temporary.Path, "hostile.zip");
        using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = zip.CreateEntry("../escape.txt");
            using StreamWriter writer = new(entry.Open());
            writer.Write("escape");
        }

        Assert.Throws<VerificationException>(() => PackageVulnerabilities.ExtractArchive(archive, Path.Combine(_temporary.Path, "out")));
        Assert.False(File.Exists(Path.Combine(_temporary.Path, "escape.txt")));
    }
}
