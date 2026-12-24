// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace PostgreSqlMcp.Verify;

/// <summary>
/// Fails when a tracked file names a network host that is not in the reviewed list, so a new host is a visible change to that
/// list. Hosts are read from literal URLs, and from image references in Dockerfiles and workflows. A host that is built at run
/// time or written without a URL scheme is not seen: this supports review and is not an egress control.
/// </summary>
internal static partial class EndpointAllowlist
{
    private const string ListPath = ".github/endpoint-allowlist.txt";
    private static readonly string[] ReservedDomains = ["localhost", "example", "invalid", "test", "example.com", "example.net", "example.org"];

    public static async Task RunAsync(string root)
    {
        HashSet<string> allowed = Parse(await File.ReadAllLinesAsync(Path.Combine(root, ListPath)));
        ProcessResult listed = await Processes.RunAsync(new("git", "ls-files", "-z") { WorkingDirectory = root });
        string[] files = [.. listed.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(InScope)];
        Check.That(files.Length > 0, "No tracked files were found to scan for network hosts.");
        var findings = new List<string>();
        foreach (string file in files)
        {
            string path = Path.Combine(root, file);
            if (!File.Exists(path)) continue; // Deleted in the working tree but not yet committed.
            int number = 0;
            await foreach (string line in File.ReadLinesAsync(path))
            {
                number++;
                findings.AddRange(Unlisted(file, line, allowed).Select(host => $"{file}:{number}: {host}"));
            }
        }
        Check.That(findings.Count == 0, $"Network hosts that are not in {ListPath}:\n{string.Join('\n', findings)}");
        Console.WriteLine($"Every network host in {files.Length} tracked files is in the reviewed list ({allowed.Count} hosts).");
    }

    // Documentation and license texts only link; nothing runs them.
    private static bool InScope(string path) =>
        !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("LICENSES/", StringComparison.Ordinal);

    /// <summary>One exact host per line; <c>#</c> starts a comment.</summary>
    internal static HashSet<string> Parse(IEnumerable<string> lines) =>
        lines.Select(static line => line.Split('#')[0].Trim()).Where(static host => host.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<string> Unlisted(string file, string line, IReadOnlySet<string> allowed)
    {
        IEnumerable<string> hosts = Url().Matches(line).Select(match => match.Groups["host"].Value.TrimEnd('.'));
        // Elsewhere a line that starts with FROM is SQL.
        if (Path.GetFileName(file).StartsWith("Dockerfile", StringComparison.Ordinal) || file.StartsWith(".github/workflows/", StringComparison.Ordinal))
            hosts = hosts.Concat(Image().Matches(line).Select(match => Registry(match.Groups["image"].Value)).OfType<string>());
        return hosts.Where(host => !IsLocalOrReserved(host) && !allowed.Contains(host)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    // Docker's rule: the first path component is a registry only when it has a dot or a port; otherwise the image is on Docker Hub.
    // A bare word can also be an earlier build stage, which needs no network.
    private static string? Registry(string image)
    {
        string first = image.Split('/')[0];
        if (first.Length < image.Length && (first.Contains('.', StringComparison.Ordinal) || first.Contains(':', StringComparison.Ordinal))) return first.Split(':')[0];
        return image.AsSpan().ContainsAny('/', ':', '@') ? "docker.io" : null;
    }

    private static bool IsLocalOrReserved(string host) =>
        host is "127.0.0.1" or "[::1]" || ReservedDomains.Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("""(?:https?|wss?|s?ftp|ftps|ssh|git|docker)://(?:[^\s/@"'<>]*@)?(?<host>\[[0-9a-f:.]+\]|[a-z0-9][a-z0-9._-]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex("""^\s*(?:FROM\s+(?:--\S+\s+)*|(?:-\s+)?image:\s*["']?)(?<image>[a-z0-9][^\s"']*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Image();
}
