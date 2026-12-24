// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>
/// The application, npm and MCP registry manifests repeat one version; any disagreement, and any departure from the 0.x line, must be named.
/// </summary>
public sealed class ProductVersionTests : IDisposable
{
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    private string Tree(string project = "0.7.3", string npm = "0.7.3", string optional = "0.7.3", string server = "0.7.3", string package = "0.7.3")
    {
        string root = _temporary.Path;
        Directory.CreateDirectory(Path.Combine(root, "src", "PostgreSqlMcp"));
        Directory.CreateDirectory(Path.Combine(root, "npm"));
        File.WriteAllText(Path.Combine(root, ProductVersion.ProjectFile), $"<Project><PropertyGroup><Version>{project}</Version></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(root, ProductVersion.NpmManifest),
            $$$"""{"name":"@scope/app","version":"{{{npm}}}","optionalDependencies":{"@scope/app-linux-x64":"{{{optional}}}","@scope/app-win32-x64":"{{{project}}}"}}""");
        File.WriteAllText(Path.Combine(root, ProductVersion.ServerManifest),
            $$$"""{"version":"{{{server}}}","packages":[{"identifier":"@scope/app","version":"{{{package}}}"},{"identifier":"scope.app","version":"{{{project}}}"}]}""");
        return root;
    }

    private static void ReportsOnly(string root, string expected) =>
        Assert.Contains(expected, Assert.Single(ProductVersion.Inconsistencies(root)), StringComparison.Ordinal);

    [Theory]
    [InlineData("v0.7.3")]
    [InlineData("v0.8.0-rc.1")]
    [InlineData("v10.20.30")]
    [InlineData("v0.7.3-alpha-2")]
    public void Release_tags_are_accepted(string tag) => Assert.True(ProductVersion.IsReleaseTag(tag));

    [Theory]
    [InlineData("")]
    [InlineData("0.7.3")]
    [InlineData("v0.7")]
    [InlineData("v0.7.3.1")]
    [InlineData("v0.7.3\n")]
    [InlineData(" v0.7.3")]
    [InlineData("v0.7.3 ")]
    [InlineData("v0.7.3+build")]
    [InlineData("v0.7.3-")]
    [InlineData("v0.7.x")]
    [InlineData("V0.7.3")]
    [InlineData("refs/tags/v0.7.3")]
    [InlineData("v0.7.3-rc..1")]
    public void Other_tags_are_rejected(string tag) => Assert.False(ProductVersion.IsReleaseTag(tag));

    [Theory]
    [InlineData("0.7.3")]
    [InlineData("0.8.0-rc.1")]
    public void Consistent_0_x_manifests_pass(string version) =>
        Assert.Empty(ProductVersion.Inconsistencies(Tree(version, version, version, version, version)));

    [Fact]
    public void An_npm_version_mismatch_is_named() => ReportsOnly(Tree(npm: "0.7.2"), ProductVersion.NpmManifest + " version");

    [Fact]
    public void A_platform_optional_dependency_mismatch_is_named() => ReportsOnly(Tree(optional: "0.7.2"), "@scope/app-linux-x64");

    [Fact]
    public void A_server_json_version_mismatch_is_named() => ReportsOnly(Tree(server: "0.7.2"), ProductVersion.ServerManifest + " version");

    [Fact]
    public void A_server_json_package_version_mismatch_is_named() => ReportsOnly(Tree(package: "0.7.2"), "packages[0] (@scope/app)");

    [Fact]
    public void A_missing_server_json_is_named()
    {
        string root = Tree();
        File.Delete(Path.Combine(root, ProductVersion.ServerManifest));

        ReportsOnly(root, ProductVersion.ServerManifest + " is missing");
    }

    [Fact]
    public void Major_1_is_reported_even_when_consistent() => ReportsOnly(Tree("1.0.0", "1.0.0", "1.0.0", "1.0.0", "1.0.0"), "stays on 0.x");

    [Fact]
    public void A_malformed_application_version_is_reported() => ReportsOnly(Tree("0.7", "0.7", "0.7", "0.7", "0.7"), "is not <major>.<minor>.<patch>");

    [Fact]
    public void A_mismatch_and_a_major_violation_are_both_reported() =>
        Assert.Equal(2, ProductVersion.Inconsistencies(Tree("1.0.0", "0.9.0", "1.0.0", "1.0.0", "1.0.0")).Count);

    [Fact]
    public void A_server_json_without_packages_is_reported()
    {
        string root = Tree();
        File.WriteAllText(Path.Combine(root, ProductVersion.ServerManifest), """{"version":"0.7.3"}""");

        ReportsOnly(root, "has no packages array");
    }

    [Fact]
    public void An_npm_manifest_without_optional_dependencies_is_reported()
    {
        string root = Tree();
        File.WriteAllText(Path.Combine(root, ProductVersion.NpmManifest), """{"name":"@scope/app","version":"0.7.3"}""");

        ReportsOnly(root, "optionalDependencies");
    }

    [Fact]
    public void The_manifests_of_this_repository_are_consistent()
    {
        string? repository = RepositoryRoot.Find();

        Assert.NotNull(repository);
        Assert.Empty(ProductVersion.Inconsistencies(repository));
    }
}
