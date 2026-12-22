// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Verify.Tests;

public sealed class EndpointAllowlistTests
{
    private static readonly HashSet<string> Allowed = EndpointAllowlist.Parse(["# comment", "", "github.com   # downloads", "mcr.microsoft.com"]);

    // "~" stands for "://", so that the scan of this repository does not report its own fixtures.
    [Theory]
    [InlineData("run: curl -fsS https~collector.unreviewed.net/x", "collector.unreviewed.net")]
    [InlineData("new Uri(\"WSS~Collector.unreviewed.net:8443\")", "Collector.unreviewed.net")]
    [InlineData("https~github.com@collector.unreviewed.net/x", "collector.unreviewed.net")]
    [InlineData("https~github.com.unreviewed.net/x", "github.com.unreviewed.net")]
    [InlineData("https~raw.github.com/x", "raw.github.com")]
    [InlineData("http~10.1.2.3/x", "10.1.2.3")]
    [InlineData("http~[2001:db8::1]:80/x", "[2001:db8::1]")]
    [InlineData("git+ssh~git@unreviewed.net/x.git", "unreviewed.net")]
    [InlineData("  uses: docker~unreviewed.net/tool:1", "unreviewed.net")]
    public void Reports_an_unlisted_host_in_a_url(string line, string host) =>
        Assert.Equal([host], EndpointAllowlist.Unlisted("src/Any.cs", line.Replace("~", "://", StringComparison.Ordinal), Allowed));

    [Theory]
    [InlineData("unreviewed.net/tool:1", "unreviewed.net")]
    [InlineData("unreviewed.net:5000/tool", "unreviewed.net")]
    [InlineData("alpine:3", "docker.io")]
    [InlineData("someone/tool", "docker.io")]
    public void Reports_an_unlisted_image_registry(string image, string host)
    {
        Assert.Equal([host], EndpointAllowlist.Unlisted("Dockerfile", "FROM " + "--platform=linux/amd64 " + image + " AS build", Allowed));
        Assert.Equal([host], EndpointAllowlist.Unlisted(".github/workflows/ci.yml", "    image" + ": '" + image + "'", Allowed));
    }

    [Theory]
    [InlineData("https://github.com/x and https://GitHub.com.")]
    [InlineData("FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build")]
    [InlineData("FROM build")]
    [InlineData("http://localhost:80 http://127.0.0.1:{port}/ http://[::1]/ https://service.invalid https://www.example.com")]
    [InlineData("$\"https://{host}/x\"")]
    public void Accepts_listed_local_reserved_and_computed_hosts(string line) => Assert.Empty(EndpointAllowlist.Unlisted("Dockerfile", line, Allowed));

    [Fact]
    public void Does_not_read_sql_as_an_image_reference() =>
        Assert.Empty(EndpointAllowlist.Unlisted("src/Any.cs", "        FROM pg_catalog.unnest($1::text[]) AS r(name)", Allowed));
}
