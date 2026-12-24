// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.IO.Compression;
using System.Text;

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>A release re-run compares the built package with the one on the registry entry by entry.</summary>
public sealed class NuGetPayloadTests : IDisposable
{
    private static readonly (string Entry, string Content) Spec = ("tool.nuspec", "spec");
    private static readonly (string Entry, string Content) Binary = ("tools/net11.0/any/app.dll", "binary");
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    private string Package(string name, params (string Entry, string Content)[] entries)
    {
        string path = Path.Combine(_temporary.Path, name);
        using FileStream file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach ((string entry, string content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return path;
    }

    private IReadOnlyList<string> Differences(params (string Entry, string Content)[] registry) =>
        NuGetRegistry.ComparePayload(Package("local.nupkg", Spec, Binary), Package("registry.nupkg", registry));

    [Fact]
    public void Identical_payloads_match_in_any_entry_order() => Assert.Empty(Differences(Binary, Spec));

    [Fact]
    public void The_repository_signature_is_not_a_difference() =>
        Assert.Empty(Differences(Spec, Binary, (".signature.p7s", "repository countersignature")));

    [Fact]
    public void A_rebuilt_entry_is_reported() =>
        Assert.Contains("app.dll", Assert.Single(Differences(Spec, (Binary.Entry, "rebuilt"))), StringComparison.Ordinal);

    [Fact]
    public void An_entry_missing_from_the_registry_package_is_reported() => Assert.Single(Differences(Spec));

    [Fact]
    public void An_entry_only_in_the_registry_package_is_reported() => Assert.Single(Differences(Spec, Binary, ("tools/extra.dll", "x")));
}
