using Upnp.App.MediaServer.Launcher;
using Xunit;

namespace Upnp.App.MediaServer.Launcher.Tests;

public class FindsFFmpegTests
{
    [Fact]
    public void Looks_where_the_server_does()
    {
        var folder = Directory.CreateTempSubdirectory();
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var file = Path.Combine(folder.FullName, name);
        var server = new ServerSettings { Program = Path.Combine(folder.FullName, "server") };

        Assert.False(server.FindsFFmpeg(null));
        Assert.False(new ServerSettings().FindsFFmpeg("."));
        File.WriteAllText(file, "");
        Assert.True(server.FindsFFmpeg(null));
        Assert.True(new ServerSettings().FindsFFmpeg(folder.FullName));
        Assert.True(new ServerSettings { FFmpegPath = file }.FindsFFmpeg(null));
        Assert.False(new ServerSettings { FFmpegPath = file + "x" }.FindsFFmpeg(folder.FullName));
        folder.Delete(recursive: true);
    }
}
