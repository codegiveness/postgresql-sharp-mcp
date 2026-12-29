// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net;

namespace PostgreSqlMcp.Verify.Tests;

public sealed class NpmReadinessTests
{
    private const string Main = "@example/server";
    private const string Delayed = Main + "-linux-x64";

    /// <summary>Serves metadata and tarballs for every package, except the URLs given a status of their own.</summary>
    private sealed class RegistryHandler(string? failingUrl = null, HttpStatusCode status = HttpStatusCode.NotFound) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            var response = new HttpResponseMessage(url == failingUrl ? status : HttpStatusCode.OK);
            if (!url.EndsWith(".tgz", StringComparison.Ordinal))
                response.Content = new StringContent($$$"""{"dist":{"tarball":"{{{url}}}.tgz"}}""");
            return Task.FromResult(response);
        }
    }

    private static async Task<(bool Ready, string[] Lines)> CheckAsync(RegistryHandler handler)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        await using var output = new StringWriter();
        bool ready = await NpmReadiness.PlatformPackagesReadyAsync(http, Main, "1.2.3", output);
        return (ready, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task All_downloadable_platform_packages_are_ready()
    {
        using var handler = new RegistryHandler();

        (bool ready, string[] lines) = await CheckAsync(handler);

        Assert.True(ready);
        Assert.Equal(5, lines.Length);
        Assert.All(lines, static line => Assert.StartsWith("ready ", line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/1.2.3", "this version is not published")]
    [InlineData("/1.2.3.tgz", "published, but its download is not available yet")]
    public async Task One_missing_package_blocks_approval_and_the_rest_are_still_reported(string missing, string problem)
    {
        using var handler = new RegistryHandler("https://registry.npmjs.org/" + Delayed + missing);

        (bool ready, string[] lines) = await CheckAsync(handler);

        Assert.False(ready);
        Assert.Equal(5, lines.Length);
        Assert.Equal($"NOT READY {Delayed}@1.2.3: {problem}", Assert.Single(lines, static line => line.StartsWith("NOT READY", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_registry_failure_is_an_error_and_never_ready()
    {
        using var handler = new RegistryHandler("https://registry.npmjs.org/" + Delayed + "/1.2.3.tgz", HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<HttpRequestException>(() => CheckAsync(handler));
    }
}
