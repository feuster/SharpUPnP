using Upnp.App.MediaServer;
using Xunit;

namespace Upnp.App.MediaServer.Tests;

public class ServiceCommandTests
{
    [Fact]
    public void Relative_paths_are_made_absolute_for_the_service()
    {
        var settings = ServiceCommand.Absolute(
            ["--MediaServer:Folders:0=music", "--MediaServer:FFmpegPath=tools/ffmpeg", "--MediaServer:FriendlyName=a/b"]);

        Assert.Equal("--MediaServer:Folders:0=" + Path.GetFullPath("music"), settings[0]);
        Assert.Equal("--MediaServer:FFmpegPath=" + Path.GetFullPath("tools/ffmpeg"), settings[1]);
        Assert.Equal("--MediaServer:FriendlyName=a/b", settings[2]);
    }

    [Fact]
    public void A_setting_without_an_equals_sign_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ServiceCommand.Absolute(["--MediaServer:Folders:0", "music"]));
    }

    [Fact]
    public void A_windows_command_line_quotes_the_program_and_what_holds_spaces()
    {
        var line = ServiceCommand.WindowsCommandLine(@"C:\Program Files\S\server.exe",
            [@"--MediaServer:Folders:0=C:\My Media\", "--MediaServer:Port=8290"]);

        // A backslash before the closing quote is doubled, or it would escape the quote.
        Assert.Equal("\"C:\\Program Files\\S\\server.exe\" \"--MediaServer:Folders:0=C:\\My Media\\\\\" "
            + "--MediaServer:Port=8290", line);
    }

    [Fact]
    public void A_command_line_too_long_for_windows_is_refused()
    {
        var folders = Enumerable.Range(0, 1000).Select(i => $@"--MediaServer:Folders:{i}=C:\My Media\{i}");

        Assert.Throws<ArgumentException>(() => ServiceCommand.WindowsCommandLine(@"C:\S\server.exe", folders));
    }

    [Fact]
    public void A_systemd_unit_escapes_what_systemd_would_expand()
    {
        var unit = ServiceCommand.Unit("/opt/sharp upnp/server", ["--MediaServer:Folders:0=/srv/50% $x \"q\""]);

        Assert.Contains("ExecStart=\"/opt/sharp upnp/server\" \"--MediaServer:Folders:0=/srv/50%% $$x \\\"q\\\"\"\n",
            unit);
        Assert.Contains("DOTNET_BUNDLE_EXTRACT_BASE_DIR=/var/cache/sharpupnp", unit);
        Assert.Contains("CacheDirectory=sharpupnp", unit);
        Assert.DoesNotContain("\r", unit);
    }

    [Fact]
    public void A_line_break_cannot_add_lines_to_a_unit()
    {
        Assert.Throws<ArgumentException>(() => ServiceCommand.Unit("/opt/server", ["--a=b\nUser=root"]));
    }
}
