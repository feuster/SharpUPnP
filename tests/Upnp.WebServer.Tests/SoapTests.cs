using System.Net;
using System.Text;
using Upnp.Core;
using Xunit;

namespace Upnp.WebServer.Tests;

// The reported errors are process-wide, so nothing else may run beside these tests.
[CollectionDefinition("diagnostics", DisableParallelization = true)]
public sealed class DiagnosticsCollection;

[Collection("diagnostics")]
public class SoapTests
{
    private const string Type = "urn:schemas-upnp-org:service:ContentDirectory:1";

    private sealed class Actions : ISoapActionHandler
    {
        public Exception? Failure { get; init; }
        public List<string> Services { get; } = [];

        public ValueTask<SoapResponse> HandleAsync(string service, SoapRequest request, CancellationToken ct)
        {
            Services.Add(service);
            if (Failure is not null) throw Failure;
            return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName,
                [new("Id", "7")]));
        }
    }

    private static HttpRequestMessage Call(byte[]? body = null, string? soapAction = $"\"{Type}#GetId\"",
        bool chunked = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/dev/control/cds")
        {
            Content = new ByteArrayContent(body ?? SoapSerializer.WriteRequest(new(Type, "GetId", []))),
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "text/xml; charset=\"utf-8\"");
        if (soapAction is not null) request.Headers.TryAddWithoutValidation("SOAPACTION", soapAction);
        request.Headers.TransferEncodingChunked = chunked;
        return request;
    }

    private static async Task<(HttpResponseMessage Response, string Body)> Send(Actions actions,
        HttpRequestMessage request)
    {
        await using var server = await Web.Start();
        using var route = server.Map(new("/dev", Actions: actions));
        using var client = Web.Client(server);
        var response = await client.SendAsync(request, Web.Ct);
        return (response, await response.Content.ReadAsStringAsync(Web.Ct));
    }

    [Fact]
    public async Task Action_returns_response()
    {
        var actions = new Actions();

        var (response, body) = await Send(actions, Call());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("EXT"));
        Assert.Equal("7", SoapSerializer.ReadResponse(Encoding.UTF8.GetBytes(body)).Arguments.Single().Value);
        Assert.Equal("cds", Assert.Single(actions.Services));
    }

    [Theory]
    [InlineData(true, "701")]
    [InlineData(false, "501")]
    public async Task Errors_become_faults_without_details(bool upnpError, string code)
    {
        Exception failure = upnpError
            ? new UpnpException(UpnpErrorCode.NoSuchObject, "No such object")
            : new InvalidOperationException("secret path C:/x");

        var (response, body) = await Send(new Actions { Failure = failure }, Call());

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains($">{code}<", body);
        Assert.DoesNotContain("secret", body);
    }

    [Fact]
    public async Task Malformed_body_is_400()
    {
        var (response, _) = await Send(new Actions(), Call("<nonsense"u8.ToArray()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData($"\"{Type}#Other\"")]
    [InlineData("\"urn:schemas-upnp-org:service:Other:1#GetId\"")]
    public async Task Missing_or_mismatching_soapaction_is_401_fault(string? soapAction)
    {
        var actions = new Actions();

        var (response, body) = await Send(actions, Call(soapAction: soapAction));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(">401<", body);
        Assert.Empty(actions.Services);
    }

    [Fact]
    public async Task Missing_soapaction_is_refused_before_the_body_is_read()
    {
        var (response, body) = await Send(new Actions(), Call("<nonsense"u8.ToArray(), soapAction: null));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(">401<", body);
    }

    [Fact]
    public async Task Unquoted_soapaction_is_accepted()
    {
        var (response, _) = await Send(new Actions(), Call(soapAction: $"{Type}#GetId"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oversized_body_is_413(bool chunked)
    {
        var (response, _) = await Send(new Actions(), Call(new byte[64 * 1024 + 1], chunked: chunked));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Get_on_control_is_405()
    {
        var (response, _) = await Send(new Actions(), new(HttpMethod.Get, "/dev/control/cds"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Client_abort_is_not_reported()
    {
        var reported = new List<Exception>();
        void Record(object? sender, UpnpError error)
        {
            if (error.Exception is IOException or OperationCanceledException)
                lock (reported) reported.Add(error.Exception);
        }
        UpnpDiagnostics.ErrorOccurred += Record;
        try
        {
            await using var server = await Web.Start();
            using var route = server.Map(new("/dev", Actions: new Actions()));
            var port = server.BaseAddresses[0].Port;
            using (var tcp = new System.Net.Sockets.TcpClient())
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, Web.Ct);
                await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    $"POST /dev/control/cds HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Length: 1000\r\n\r\n<a"),
                    Web.Ct);
                await Task.Delay(100, Web.Ct);
                tcp.Client.LingerState = new(true, 0);
            }
            await Task.Delay(300, Web.Ct);

            Assert.Empty(reported);
        }
        finally
        {
            UpnpDiagnostics.ErrorOccurred -= Record;
        }
    }
}
