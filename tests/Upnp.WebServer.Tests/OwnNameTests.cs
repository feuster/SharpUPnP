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
}
