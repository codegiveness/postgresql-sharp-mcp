// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PostgreSqlMcp.Verify;

/// <summary>An upstream Linux x64 release archive and the one executable taken from it.</summary>
internal sealed record PinnedTool(string Name, string Version, string Url, string Sha256, string Member);

/// <summary>Installs CI scanners from content-pinned upstream release archives; any mismatch fails closed.</summary>
internal static class PinnedTools
{
    // Review URL and hash together on every update. Hash sources: gitleaks, trivy and actionlint from their
    // release checksum files; zizmor and shellcheck publish none, so the GitHub release asset digest (for
    // zizmor also its release provenance attestation subject). Each was confirmed by downloading the asset.
    public static readonly IReadOnlyList<PinnedTool> All =
    [
        new("gitleaks", "8.30.1", "https://github.com/gitleaks/gitleaks/releases/download/v8.30.1/gitleaks_8.30.1_linux_x64.tar.gz",
            "551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb", "gitleaks"),
        new("trivy", "0.77.0", "https://github.com/aquasecurity/trivy/releases/download/v0.77.0/trivy_0.77.0_Linux-64bit.tar.gz",
            "c9504e6ff8184b91e8e7266c84ad8538f76347f1e5488e07cb083855883cd9a6", "trivy"),
        new("zizmor", "1.33.1", "https://github.com/zizmorcore/zizmor/releases/download/v1.33.1/zizmor-x86_64-unknown-linux-gnu.tar.gz",
            "3e6a301c7a820a2501915f5a9de8c0486da82bdec7965f068477538a98743d43", "zizmor"),
        new("actionlint", "1.7.12", "https://github.com/rhysd/actionlint/releases/download/v1.7.12/actionlint_1.7.12_linux_amd64.tar.gz",
            "8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8", "actionlint"),
        new("shellcheck", "0.12.0", "https://github.com/koalaman/shellcheck/releases/download/v0.12.0/shellcheck-v0.12.0.linux.x86_64.tar.gz",
            "11b3672390576d2dc9d7172d52d51a90f917100b07e0f840a1a96bcc6bc9294e", "shellcheck-v0.12.0/shellcheck")
    ];

    public static string Usage => $"install-tool <{string.Join('|', All.Select(static tool => tool.Name))}> --output directory";

    public static PinnedTool Get(string name) =>
        All.SingleOrDefault(tool => tool.Name == name) ?? throw new VerificationException($"Unknown pinned tool. Usage: {Usage}");

    /// <summary>Downloads, verifies and extracts the tool into <paramref name="outputDirectory"/>; returns the executable path.</summary>
    public static async Task<string> InstallAsync(PinnedTool tool, string outputDirectory)
    {
        var url = new Uri(tool.Url);
        Check.That(url.Scheme == Uri.UriSchemeHttps, "Pinned tool URLs must use HTTPS.");
        Check.That(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64,
            "Pinned tool archives are Linux x64 builds (the CI runner platform).");
        using var staging = new TemporaryDirectory();
        string archive = Path.Combine(staging.Path, "release.tar.gz");
        await DownloadAsync(tool, url, archive);
        return await InstallArchiveAsync(tool, archive, outputDirectory);
    }

    /// <summary>Fail-closed: the archive is hashed before any byte of it is decompressed or parsed.</summary>
    internal static async Task<string> InstallArchiveAsync(PinnedTool tool, string archive, string outputDirectory)
    {
        await using (FileStream stream = File.OpenRead(archive))
            Check.That(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream)) == tool.Sha256,
                $"SHA-256 verification failed for {tool.Name} {tool.Version}; refusing to install it.");
        using var staging = new TemporaryDirectory();
        string executable = Path.Combine(staging.Path, tool.Name);
        await using (var tar = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
            ExtractMember(tar, tool.Member, executable);
        Directory.CreateDirectory(outputDirectory);
        string target = Path.Combine(Path.GetFullPath(outputDirectory), tool.Name);
        File.Move(executable, target, overwrite: true);
        return target;
    }

    internal const int DownloadAttempts = 3;
    internal static readonly TimeSpan DownloadAttemptTimeout = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan DownloadRetryDelay = TimeSpan.FromSeconds(2);
    private const int TooManyRequests = 429;

    /// <summary>
    /// Downloads with a per-attempt timeout and bounded retries. Only transient failures are retried: a timeout or
    /// socket failure while fetching or streaming the body, or HTTP 408/429/5xx. A stalled connection surfaces as a
    /// timeout instead of hanging the job, and a non-transient status fails on the first attempt. Integrity is still
    /// decided by the SHA-256 check in <see cref="InstallArchiveAsync"/>, which runs after this completes.
    /// </summary>
    internal static Task DownloadAsync(PinnedTool tool, Uri url, string destination) =>
        DownloadAsync(tool, url, destination, static () => new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
            DownloadAttempts, DownloadAttemptTimeout, DownloadRetryDelay);

    /// <summary>Test seam: the client factory and delays are replaceable; the retry rules are not.</summary>
    internal static async Task DownloadAsync(PinnedTool tool, Uri url, string destination, Func<HttpClient> createClient,
        int attempts, TimeSpan attemptTimeout, TimeSpan retryDelay, CancellationToken cancellationToken = default)
    {
        Exception? lastFailure = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            if (attempt > 1) await Task.Delay(retryDelay, cancellationToken);
            try
            {
                await DownloadOnceAsync(tool, url, destination, createClient, attemptTimeout, cancellationToken);
                return;
            }
            catch (Exception exception) when (IsTransient(exception, cancellationToken))
            {
                lastFailure = exception;
            }
        }
        throw new VerificationException(
            $"Pinned tool download failed for {tool.Name} {tool.Version} after {attempts} attempts (last error: {lastFailure?.GetType().Name}).");
    }

    private static async Task DownloadOnceAsync(PinnedTool tool, Uri url, string destination, Func<HttpClient> createClient,
        TimeSpan attemptTimeout, CancellationToken cancellationToken)
    {
        // A per-attempt deadline also covers a connection that stalls mid-body, not just the response headers.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(attemptTimeout);
        // HttpClient refuses HTTPS-to-HTTP redirects; the final check keeps that guarantee explicit.
        using HttpClient client = createClient();
        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        int status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            if (status is 408 or TooManyRequests or >= 500) throw new HttpRequestException($"transient HTTP {status}", null, response.StatusCode);
            throw new VerificationException($"Pinned tool download failed with HTTP {status}.");
        }
        Check.That(response.RequestMessage?.RequestUri?.Scheme == Uri.UriSchemeHttps, "Pinned tool download left HTTPS.");
        await using (Stream input = await response.Content.ReadAsStreamAsync(deadline.Token))
        await using (FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            await input.CopyToAsync(output, deadline.Token);
        Check.That(new FileInfo(destination).Length > 0, $"Pinned tool download for {tool.Name} {tool.Version} was empty.");
    }

    /// <summary>Timeouts, socket failures and truncated bodies are transient; a cancelled caller token is not.</summary>
    private static bool IsTransient(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        if (exception is HttpRequestException http)
            return http.StatusCode is null || (int)http.StatusCode is 408 or TooManyRequests or >= 500;
        return exception is IOException or OperationCanceledException;
    }

    /// <summary>
    /// Extracts exactly one regular-file member. The whole archive must be plain relative data: any absolute or
    /// parent-traversing name, link or device entry rejects it, even when it is not the member being extracted.
    /// </summary>
    internal static void ExtractMember(Stream tar, string member, string destination)
    {
        using var reader = new TarReader(tar);
        bool found = false;
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes) continue;
            string name = entry.Name;
            Check.That(name.Length > 0 && name is not ['/', ..] && !name.Contains('\\', StringComparison.Ordinal) && !name.Split('/').Contains(".."),
                "Pinned tool archive contains an unsafe path.");
            Check.That(entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory,
                "Pinned tool archive contains a link or special entry.");
            if (name != member) continue;
            Check.That(!found && entry.EntryType != TarEntryType.Directory && entry.DataStream is not null,
                "Pinned tool archive member is duplicated or not a regular file.");
            using (FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write))
                entry.DataStream!.CopyTo(output);
            found = true;
        }
        Check.That(found, "Pinned tool archive does not contain the expected executable.");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
