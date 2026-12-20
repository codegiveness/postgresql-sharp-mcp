// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Headers;

namespace PostgreSqlMcp.Verify.Tests;

public sealed class ToolDownloadTests : IDisposable
{
    private static readonly Uri Url = new("https://example.invalid/tool.tar.gz");
    private static readonly PinnedTool Tool = new("fixture", "1.0.0", Url.ToString(), new string('0', 64), "tool");
    private readonly TemporaryDirectory _temporary = new();

    public void Dispose() => _temporary.Dispose();

    private string Destination => Path.Combine(_temporary.Path, "download.tar.gz");

    private static HttpResponseMessage Response(HttpStatusCode status) => new(status) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, Url) };

    private static HttpResponseMessage Body(byte[] payload)
    {
        var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = new HttpRequestMessage(HttpMethod.Get, Url) };
    }

    private sealed class SequenceHandler(params Func<CancellationToken, Task<HttpResponseMessage>>[] steps) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _calls) - 1;
            return index < steps.Length ? steps[index](cancellationToken) : throw new InvalidOperationException("Unexpected extra attempt.");
        }
    }

    private static HttpClient Client(SequenceHandler handler) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    private Task DownloadAsync(SequenceHandler handler, int attempts = 3) =>
        // Each attempt owns and disposes its client; the handler is shared so the sequence continues across attempts.
        PinnedTools.DownloadAsync(Tool, Url, Destination, () => Client(handler), attempts, TimeSpan.FromSeconds(5), TimeSpan.Zero);

    [Fact]
    public async Task Transient_status_and_timeout_are_retried_until_the_body_arrives()
    {
        byte[] payload = [1, 2, 3, 4];
        using var handler = new SequenceHandler(
            _ => Task.FromResult(Response(HttpStatusCode.ServiceUnavailable)),
            async token => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return Response(HttpStatusCode.OK); },
            _ => Task.FromResult(Body(payload)));

        await DownloadAsync(handler);

        Assert.Equal(3, handler.Calls);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Permanent_status_fails_once_without_retrying()
    {
        using var handler = new SequenceHandler(_ => Task.FromResult(Response(HttpStatusCode.NotFound)));

        VerificationException exception = await Assert.ThrowsAsync<VerificationException>(() => DownloadAsync(handler));

        Assert.Contains("HTTP 404", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Exhausted_retries_fail_closed_naming_the_tool()
    {
        using var handler = new SequenceHandler(
            _ => Task.FromResult(Response(HttpStatusCode.BadGateway)),
            _ => Task.FromResult(Response(HttpStatusCode.BadGateway)),
            _ => Task.FromResult(Response(HttpStatusCode.BadGateway)));

        VerificationException exception = await Assert.ThrowsAsync<VerificationException>(() => DownloadAsync(handler));

        Assert.Contains("fixture 1.0.0 after 3 attempts", exception.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Calls);
        Assert.False(File.Exists(Destination));
    }
}
