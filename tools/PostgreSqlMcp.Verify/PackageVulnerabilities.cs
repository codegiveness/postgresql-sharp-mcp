// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace PostgreSqlMcp.Verify;

/// <summary>
/// Gates the .NET runtime bundled in self-contained artifacts. The container image scan cannot see the runtime
/// packed into the npm platform packages, per-RID NuGet tool packages or release archives, and .NET runtime
/// advisories reach those artifacts first. Every artifact is extracted and its .deps.json manifests are scanned by
/// the same SHA-256-pinned Trivy and HIGH/CRITICAL, unfixed-included policy as the container gate.
/// </summary>
internal static class PackageVulnerabilities
{
    public static async Task RunAsync(string root, string packages, string? archives)
    {
        JsonNode metadata = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "npm", "package.json")))!;
        var project = XDocument.Load(Path.Combine(root, "src", "PostgreSqlMcp", "PostgreSqlMcp.csproj"));
        string version = project.Descendants("Version").Single().Value;
        string packageId = project.Descendants("PackageId").Single().Value;
        string npmName = metadata["name"].Text();
        Check.That(metadata["version"].Text() == version, "npm and NuGet package versions disagree.");

        var artifacts = new List<string>();
        artifacts.AddRange(NpmPlatform.All.Select(platform => Path.Combine(packages, NpmPlatform.TarballName(platform.PackageName(npmName), version))));
        artifacts.AddRange(NuGetTool.Rids.Select(rid => Path.Combine(packages, $"{packageId}.{rid}.{version}.nupkg")));
        if (archives is not null)
            artifacts.AddRange(NpmPlatform.All.Select(platform => Path.Combine(archives, ArchiveName(platform.Rid))));
        string[] missing = [.. artifacts.Where(artifact => !File.Exists(artifact)).Select(Path.GetFileName)!];
        Check.That(missing.Length == 0,
            $"Build the version {version} npm platform packages, per-RID NuGet packages{(archives is null ? "" : " and release archives")} before scanning; missing: {string.Join(", ", missing)}.");

        using var tools = new TemporaryDirectory();
        string extraction = Path.Combine(tools.Path, "artifacts");
        Directory.CreateDirectory(extraction);
        var manifests = new List<string>();
        foreach (string artifact in artifacts)
        {
            string destination = Path.Combine(extraction, Path.GetFileName(artifact)!);
            Directory.CreateDirectory(destination);
            ExtractArchive(artifact, destination);
            string[] found = [.. Directory.EnumerateFiles(destination, "*.deps.json", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(extraction, file).Replace('\\', '/')).Order(StringComparer.Ordinal)];
            Check.That(found.Length > 0, $"Artifact {Path.GetFileName(artifact)} contains no .NET dependency manifest to scan.");
            manifests.AddRange(found);
        }

        string trivy = await PinnedTools.InstallAsync(PinnedTools.Get("trivy"), Path.Combine(tools.Path, "bin"));
        string reportPath = Path.Combine(tools.Path, "trivy.json");
        ProcessResult scan = await Processes.RunAsync(new Command(trivy,
            ["fs", "--config", "", "--ignorefile", "", "--scanners", "vuln", "--pkg-types", "os,library",
                "--severity", "HIGH,CRITICAL", "--ignore-unfixed=false", "--exit-code", "1",
                "--db-repository", "ghcr.io/aquasecurity/trivy-db:2", "--timeout", "10m", "--no-progress",
                "--disable-telemetry", "--skip-version-check", "--format", "json", "--list-all-pkgs=false",
                "--output", reportPath, extraction])
        { WorkingDirectory = root }, expected: null, timeout: 900);
        string? report = File.Exists(reportPath) ? await File.ReadAllTextAsync(reportPath) : null;
        Evaluate(report, scan.ExitCode, manifests);
        Console.WriteLine($"PASS package artifact runtime scan: {manifests.Count} .NET dependency manifest(s) in {artifacts.Count} artifact(s), no HIGH or CRITICAL vulnerabilities.");
    }

    private static string ArchiveName(string rid) => "postgresql-sharp-mcp-" + rid + (rid == "win-x64" ? ".zip" : ".tar.gz");

    /// <summary>Evaluates one Trivy JSON report; any finding, failed exit, unreadable report or unanalyzed manifest fails closed.</summary>
    internal static void Evaluate(string? reportJson, int exitCode, IReadOnlyCollection<string> manifests)
    {
        if (reportJson is null)
            throw new VerificationException($"Package artifact vulnerability scan failed (Trivy exit {exitCode}) without producing a JSON report.");
        JsonNode root;
        try
        {
            root = JsonNode.Parse(reportJson) ?? throw new VerificationException("Package artifact vulnerability scan report is not a JSON object.");
        }
        catch (JsonException)
        {
            throw new VerificationException("Package artifact vulnerability scan report is not valid JSON.");
        }
        Check.That(root is JsonObject && root["SchemaVersion"] is not null, "Package artifact vulnerability scan report has no schema version.");
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var findings = new List<string>();
        if (root["Results"] is JsonArray results)
        {
            foreach (JsonNode? result in results)
            {
                Check.That(result is JsonObject, "Package artifact vulnerability scan report has a malformed Results entry.");
                string target = result!["Target"]?.Text() ?? throw new VerificationException("Package artifact vulnerability scan report has a result without a target.");
                targets.Add(target);
                if (result["Vulnerabilities"] is not JsonArray vulnerabilities) continue;
                foreach (JsonNode? vulnerability in vulnerabilities)
                {
                    Check.That(vulnerability is JsonObject, "Package artifact vulnerability scan report has a malformed vulnerability entry.");
                    string id = vulnerability!["VulnerabilityID"]?.Text() ?? "unknown";
                    string package = vulnerability["PkgName"]?.Text() ?? "unknown";
                    string installed = vulnerability["InstalledVersion"]?.Text() ?? "unknown";
                    string fixedVersion = vulnerability["FixedVersion"]?.Text() ?? "";
                    string severity = vulnerability["Severity"]?.Text() ?? "UNKNOWN";
                    string fix = fixedVersion.Length == 0 ? "no fixed version" : $"fixed in {fixedVersion}";
                    findings.Add($"  {id} [{severity}] {package} {installed} ({fix}) in {target}");
                }
            }
        }
        string[] unanalyzed = [.. manifests.Where(manifest => !targets.Contains(manifest)).Order(StringComparer.Ordinal)];
        Check.That(unanalyzed.Length == 0,
            $"Trivy did not analyze every extracted .NET dependency manifest; missing: {string.Join(", ", unanalyzed)}.");
        if (findings.Count > 0)
            throw new VerificationException($"Package artifact vulnerability scan found {findings.Count} HIGH/CRITICAL finding(s)"
                + (exitCode == 0 ? "" : $" (Trivy exit {exitCode})") + ":" + Environment.NewLine + string.Join(Environment.NewLine, findings.Order(StringComparer.Ordinal)));
        Check.That(exitCode == 0, $"Package artifact vulnerability scan failed (Trivy exit {exitCode}) without reporting findings; the scan did not complete.");
    }

    /// <summary>Extracts an .tgz/.tar.gz, .nupkg or .zip artifact, rejecting links, special entries and paths outside the destination.</summary>
    internal static void ExtractArchive(string archive, string destination)
    {
        if (archive.EndsWith(".tgz", StringComparison.Ordinal) || archive.EndsWith(".tar.gz", StringComparison.Ordinal))
            ExtractTarGz(archive, destination);
        else
            ExtractZip(archive, destination);
    }

    private static void ExtractTarGz(string archive, string destination)
    {
        using FileStream file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        string root = Path.GetFullPath(destination);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes) continue;
            CheckEntryName(entry.Name, archive);
            // Containment is checked inline at each sink with StartsWith alone: CodeQL's cs/zipslip does not see guards
            // inside a helper or behind another condition. An entry resolving to the root itself (".") is rejected too.
            string target = Path.GetFullPath(Path.Combine(root, entry.Name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw OutsideDestination(archive);
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Check.That(entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile,
                $"Package artifact {Path.GetFileName(archive)} contains a link or special entry.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using FileStream output = File.Create(target);
            entry.DataStream?.CopyTo(output);
        }
    }

    private static void ExtractZip(string archive, string destination)
    {
        using ZipArchive zip = ZipFile.OpenRead(archive);
        string root = Path.GetFullPath(destination);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            bool isDirectory = entry.FullName.Length > 0 && entry.FullName[^1] == '/';
            string name = isDirectory ? entry.FullName.TrimEnd('/') : entry.FullName;
            CheckEntryName(name, archive);
            string target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw OutsideDestination(archive);
            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Check.That(((entry.ExternalAttributes >> 16) & 0xF000) != 0xA000, $"Package artifact {Path.GetFileName(archive)} contains a link entry.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using Stream input = entry.Open();
            using FileStream output = File.Create(target);
            input.CopyTo(output);
        }
    }

    private static void CheckEntryName(string name, string archive) =>
        Check.That(name.Length > 0 && !Path.IsPathRooted(name) && !name.Contains('\\', StringComparison.Ordinal) && !name.AsSpan().Contains('\0'),
            $"Package artifact {Path.GetFileName(archive)} contains an unsafe path.");

    private static VerificationException OutsideDestination(string archive) =>
        new($"Package artifact {Path.GetFileName(archive)} contains a path outside the extraction directory.");
}
