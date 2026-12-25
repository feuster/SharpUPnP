using System.Text.Json;
using Xunit;

namespace Upnp.App.MediaServer.Tests;

public sealed class WebPagesTests
{
    [Fact]
    public async Task About_names_the_program_and_its_version()
    {
        var content = await new WebPages().GetAsync("about.json", new Dictionary<string, string>(),
            TestContext.Current.CancellationToken);
        var about = JsonDocument.Parse(content!.Body).RootElement;

        Assert.Equal("SharpUPnP Media Server", about.GetProperty("name").GetString());
        // The version, and the commit where the build knew one.
        Assert.Matches(@"^\d+\.\d+\.\d+( \([0-9a-f]+(-dirty)?\))?$", about.GetProperty("version").GetString()!);
    }
}
