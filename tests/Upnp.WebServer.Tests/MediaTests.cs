using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Upnp.WebServer.Tests;

public class MediaTests
{
    /// <summary>Zeros of a given length; records that it was disposed.</summary>
    private sealed class Zeros(long length) : Stream
    {
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Max(0, Math.Min(count, length - Position));
            Array.Clear(buffer, offset, n);
            Position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    private sealed class Provider(string mime, long length) : IMediaResourceProvider
    {
        public Zeros? Last { get; private set; }

        public ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct) =>
            ValueTask.FromResult(resourceId == "1" ? new MediaResource(Last = new(length), mime) : null);
    }

    private const long Huge = 512L * 1024 * 1024;

    private static async Task<HttpResponseMessage> Send(HttpRequestMessage request, string mime = "video/mp4")
    {
        await using var server = await Web.Start();
        using var route = server.Map(new("/dev", Media: new Provider(mime, 1000), Art: new Provider("image/jpeg", 10)));
        using var client = Web.Client(server);
        return await client.SendAsync(request, Web.Ct);
    }

    private static HttpRequestMessage Get(string path = "/dev/media/1") => new(HttpMethod.Get, path);

    [Fact]
    public async Task Get_returns_200_with_accept_ranges()
    {
        var response = await Send(Get());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("bytes", response.Headers.AcceptRanges.Single());
        Assert.Equal("video/mp4", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(1000, (await response.Content.ReadAsByteArrayAsync(Web.Ct)).Length);
        Assert.Equal("Streaming", response.Headers.GetValues("transferMode.dlna.org").Single());
        Assert.False(response.Headers.Contains("contentFeatures.dlna.org"));
    }

    [Fact]
    public async Task Range_returns_206()
    {
        var request = Get();
        request.Headers.Range = new RangeHeaderValue(100, 199);

        var response = await Send(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("bytes 100-199/1000", response.Content.Headers.ContentRange!.ToString());
        Assert.Equal(100, (await response.Content.ReadAsByteArrayAsync(Web.Ct)).Length);
    }

    [Fact]
    public async Task Range_beyond_the_end_is_416()
    {
        var request = Get();
        request.Headers.Range = new RangeHeaderValue(5000, null);

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await Send(request)).StatusCode);
    }

    [Fact]
    public async Task Head_returns_length_without_body()
    {
        var response = await Send(new(HttpMethod.Head, "/dev/media/1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1000, response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Web.Ct));
    }

    [Theory]
    [InlineData("/dev/media/2")]
    [InlineData("/dev/media/")]
    [InlineData("/dev/art/2")]
    public async Task Unknown_resource_is_404(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Get(path))).StatusCode);

    [Theory]
    [InlineData("/dev/media/1", "video/mp4", "Streaming", "01700000000000000000000000000000")]
    [InlineData("/dev/art/1", "image/jpeg", "Interactive", "00F00000000000000000000000000000")]
    public async Task Dlna_headers_follow_the_kind_of_content(string path, string mime, string mode, string flags)
    {
        var request = Get(path);
        request.Headers.TryAddWithoutValidation("getcontentFeatures.dlna.org", "1");

        var response = await Send(request);

        Assert.Equal(mime, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(mode, response.Headers.GetValues("transferMode.dlna.org").Single());
        Assert.Equal($"DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS={flags}",
            response.Headers.GetValues("contentFeatures.dlna.org").Single());
    }

    [Fact]
    public async Task Stream_is_disposed_after_client_abort()
    {
        var provider = new Provider("video/mp4", Huge);
        await using var server = await Web.Start();
        using var route = server.Map(new("/dev", Media: provider));
        using var client = Web.Client(server);

        var response = await client.GetAsync("/dev/media/1", HttpCompletionOption.ResponseHeadersRead, Web.Ct);
        response.Dispose();

        await provider.Last!.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10), Web.Ct);
    }

    [Fact]
    public async Task Dispose_does_not_wait_for_a_stalled_download()
    {
        var server = await Web.Start();
        using var route = server.Map(new("/dev", Media: new Provider("video/mp4", Huge)));
        using var client = Web.Client(server);
        using var response = await client.GetAsync("/dev/media/1", HttpCompletionOption.ResponseHeadersRead, Web.Ct);

        var watch = Stopwatch.StartNew();
        await server.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3.5), watch.Elapsed.ToString());
    }

    private sealed class Rate : IHttpMinResponseDataRateFeature
    {
        public MinDataRate? MinDataRate { get; set; } = new(240, TimeSpan.FromSeconds(5));
    }

    // A paused renderer stops reading for minutes; Kestrel would otherwise cut it off.
    [Fact]
    public async Task Media_has_no_minimum_data_rate()
    {
        var rate = new Rate();
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Features.Set<IHttpMinResponseDataRateFeature>(rate);
        context.Request.Method = "GET";

        await MediaEndpoint.HandleAsync(context, new Provider("video/mp4", 10), "1");

        Assert.Null(rate.MinDataRate);
    }
}
