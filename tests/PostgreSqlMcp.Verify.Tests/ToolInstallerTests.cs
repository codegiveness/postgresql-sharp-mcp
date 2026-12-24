// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>The pinned-tool installer rejects tampered or hostile archives and URLs before it writes any output.</summary>
public sealed class ToolInstallerTests : IDisposable
{
    private const string Member = "bin/tool";
    private static readonly byte[] Payload = "#!/bin/sh\nexit 0\n"u8.ToArray();
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    private string Output => Path.Combine(_temporary.Path, "out");

    private static PaxTarEntry Regular(string name) => new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Payload) };

    private static PaxTarEntry Link(TarEntryType type, string name, string target) => new(type, name) { LinkName = target };

    private string Archive(params TarEntry[] entries)
    {
        string archive = Path.Combine(_temporary.Path, "archive.tar.gz");
        using FileStream file = File.Create(archive);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true);
        foreach (TarEntry entry in entries) writer.WriteEntry(entry);
        return archive;
    }

    private static PinnedTool PinnedTo(string archive) => new("fixture", "0", "https://example.invalid/fixture.tar.gz",
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive))), Member);

    private async Task RejectsAsync(string archive, PinnedTool tool, string expected)
    {
        VerificationException exception = await Assert.ThrowsAsync<VerificationException>(() => PinnedTools.InstallArchiveAsync(tool, archive, Output));

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Output), "Output was created despite the rejection.");
    }

    private Task RejectsAsync(string expected, params TarEntry[] entries)
    {
        string archive = Archive(entries);
        return RejectsAsync(archive, PinnedTo(archive), expected);
    }

    [Fact]
    public async Task A_valid_archive_is_installed_with_its_content_and_executable_bit()
    {
        string archive = Archive(Regular(Member));

        string installed = await PinnedTools.InstallArchiveAsync(PinnedTo(archive), archive, Output);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(installed, TestContext.Current.CancellationToken));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(installed).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public Task One_flipped_digit_in_the_expected_hash_is_rejected()
    {
        string archive = Archive(Regular(Member));
        PinnedTool exact = PinnedTo(archive);
        char first = exact.Sha256[0] == '0' ? '1' : '0';

        return RejectsAsync(archive, exact with { Sha256 = first + exact.Sha256[1..] }, "SHA-256 verification failed");
    }

    [Fact]
    public Task An_empty_expected_hash_is_rejected()
    {
        string archive = Archive(Regular(Member));

        return RejectsAsync(archive, PinnedTo(archive) with { Sha256 = "" }, "SHA-256 verification failed");
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("/tmp/escape")]
    public Task An_entry_outside_the_archive_root_is_rejected(string name) => RejectsAsync("unsafe path", Regular(Member), Regular(name));

    [Fact]
    public Task A_symbolic_link_is_rejected() =>
        RejectsAsync("link or special entry", Regular(Member), Link(TarEntryType.SymbolicLink, "link", "/etc/passwd"));

    [Fact]
    public Task A_hard_link_is_rejected() => RejectsAsync("link or special entry", Regular(Member), Link(TarEntryType.HardLink, "hard", Member));

    [Fact]
    public Task A_member_that_is_a_link_is_rejected() => RejectsAsync("link or special entry", Link(TarEntryType.SymbolicLink, Member, "/bin/sh"));

    [Fact]
    public Task A_duplicate_member_is_rejected() => RejectsAsync("duplicated", Regular(Member), Regular(Member));

    [Fact]
    public Task A_missing_member_is_rejected() => RejectsAsync("does not contain", Regular("other/tool"));

    [Fact]
    public Task A_member_that_is_a_directory_is_rejected() => RejectsAsync("not a regular file", new PaxTarEntry(TarEntryType.Directory, Member));

    [Fact]
    public async Task A_plain_http_url_is_refused()
    {
        PinnedTool insecure = new("fixture", "0", "http://example.invalid/fixture.tar.gz", new string('0', 64), Member);

        VerificationException exception = await Assert.ThrowsAsync<VerificationException>(() => PinnedTools.InstallAsync(insecure, Output));

        Assert.Contains("HTTPS", exception.Message, StringComparison.Ordinal);
    }
}
