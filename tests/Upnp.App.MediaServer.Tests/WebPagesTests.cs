using System.Text.Json;
using Xunit;

namespace Upnp.App.MediaServer.Tests;

public sealed class WebPagesTests
{
    [Fact]
    public async Task Usage_tells_processor_and_memory_of_the_server()
    {
        var state = Directory.CreateTempSubdirectory();
        File.WriteAllText(Path.Combine(state.FullName, "metadata.json"), "{}");
        File.WriteAllText(Path.Combine(state.FullName, "other.txt"), "not counted");
        var content = await new WebPages(state.FullName).GetAsync("usage.json", new Dictionary<string, string>(),
            TestContext.Current.CancellationToken);
        state.Delete(recursive: true);
        var usage = JsonDocument.Parse(content!.Body).RootElement;

        Assert.Equal(2, usage.GetProperty("data").GetInt64());

        // The drive of the program at least.
        var drive = usage.GetProperty("drives").EnumerateArray().First();
        Assert.InRange(drive.GetProperty("free").GetInt64(), 0, drive.GetProperty("total").GetInt64());
        Assert.InRange(usage.GetProperty("processor").GetDouble(), 0, 100);
        Assert.InRange(usage.GetProperty("memory").GetInt64(), 1, usage.GetProperty("total").GetInt64());
    }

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
