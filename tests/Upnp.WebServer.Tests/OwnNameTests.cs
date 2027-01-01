using Upnp.WebServer;
using Xunit;

namespace Upnp.WebServer.Tests;

public class OwnNameTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".fritz")]
    [InlineData(".fritz.box")]
    [InlineData(".local")]
    public void The_computer_answers_to_its_name_alone_and_in_these_domains(string domain) =>
        Assert.Contains(Environment.MachineName + domain, RequestGuard.OwnNames());

    [Theory]
    [InlineData("nas.example.org", System.Net.HttpStatusCode.NotFound)]
    [InlineData("other.example.org", System.Net.HttpStatusCode.Forbidden)]
    public async Task A_further_name_is_answered(string name, System.Net.HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new UpnpWebServer(new("test", Names: ["nas.example.org."]));
        await server.StartAsync([new(System.Net.IPAddress.Loopback, 8)], ct);
        var url = server.BaseAddresses[0];
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Host = $"{name}:{url.Port}";

        using var response = await client.SendAsync(request, ct);

        // Nothing is mapped: a name that is accepted gets as far as "not found".
        Assert.Equal(expected, response.StatusCode);
    }
}
