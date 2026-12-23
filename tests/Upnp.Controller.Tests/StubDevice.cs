using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Upnp.Core;

namespace Upnp.Controller.Tests;

/// <summary>An HTTP server on loopback that answers whatever a test wants, hostile answers included.</summary>
internal sealed class StubDevice : IDisposable
{
    public const string Cds = "urn:schemas-upnp-org:service:ContentDirectory:1";
    private readonly HttpListener _listener = new();

    public StubDevice()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Base = new($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add(Base.AbsoluteUri);
        _listener.Start();
        _ = ServeAsync();
    }

    public Uri Base { get; }
    public Uri Location => new(Base, "description.xml");

    /// <summary>Path, request body and SOAPACTION; returns status and reply body. Null never answers.</summary>
    public Func<string, string, (int Status, string Body)?> Reply { get; set; } = (_, _) => (404, "");

    /// <summary>Break the connection in the middle of every answer.</summary>
    public bool Truncate { get; set; }

    public ConcurrentQueue<(string Method, string Path, string Body, string? Action)> Requests { get; } = new();

    /// <summary>The headers of every request, in the same order.</summary>
    public ConcurrentQueue<System.Collections.Specialized.NameValueCollection> RequestHeaders { get; } = new();

    /// <summary>Headers added to every answer.</summary>
    public ConcurrentDictionary<string, string> ReplyHeaders { get; } = new();

    public static string Description(string control = "control", string type = Cds, string embedded = "") => $"""
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0"><specVersion><major>1</major><minor>1</minor></specVersion>
        <device><deviceType>urn:schemas-upnp-org:device:MediaServer:1</deviceType><friendlyName>Stub</friendlyName>
        <UDN>uuid:stub</UDN><serviceList><service><serviceType>{type}</serviceType>
        <serviceId>urn:upnp-org:serviceId:ContentDirectory</serviceId><SCPDURL>scpd.xml</SCPDURL>
        <controlURL>{control}</controlURL><eventSubURL>event</eventSubURL></service></serviceList>{embedded}
        </device></root>
        """;

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync().ConfigureAwait(false);
                var path = context.Request.Url!.AbsolutePath.TrimStart('/');
                var body = await new StreamReader(context.Request.InputStream).ReadToEndAsync().ConfigureAwait(false);
                RequestHeaders.Enqueue(context.Request.Headers);
                Requests.Enqueue((context.Request.HttpMethod, path, body, context.Request.Headers["SOAPACTION"]));
                if (Reply(path, body) is not { } reply) continue;
                context.Response.StatusCode = reply.Status;
                foreach (var (name, value) in ReplyHeaders) context.Response.AddHeader(name, value);
                if (reply.Status is >= 300 and < 400) context.Response.RedirectLocation = reply.Body;
                var bytes = Encoding.UTF8.GetBytes(reply.Body);
                context.Response.ContentLength64 = bytes.Length + (Truncate ? 100 : 0);
                try
                {
                    await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                    if (Truncate) context.Response.Abort();
                    else context.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or IOException)
                {
                    // The control point gave up.
                }
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            // Stopped.
        }
    }

    public void Dispose() => _listener.Close();
}
