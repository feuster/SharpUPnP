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
    public void The_unit_joins_the_render_group_only_where_there_is_one()
    {
        Assert.Contains("\n#SupplementaryGroups=render\n", ServiceCommand.Unit("/opt/server", []),
            StringComparison.Ordinal);
        Assert.Contains("\nSupplementaryGroups=render\n", ServiceCommand.Unit("/opt/server", [], render: true),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_break_cannot_add_lines_to_a_unit()
    {
        Assert.Throws<ArgumentException>(() => ServiceCommand.Unit("/opt/server", ["--a=b\nUser=root"]));
    }

    [Fact]
    public void A_hash_is_not_shown() => Assert.Equal("x \"--MediaServer:PasswordHash=***\" --a=b",
        ServiceCommand.Masked("x \"--MediaServer:PasswordHash=pbkdf2-sha256.1.a+/=.b=\" --a=b"));

    [Fact]
    public void A_password_is_stored_as_its_hash_only()
    {
        var stored = ServiceCommand.Hashed(["--MediaServer:User=me", "--MediaServer:Password=secret",
            "--MediaServer:PasswordHash=old"]);
        var hash = Assert.Single(stored, s => s.StartsWith("--MediaServer:PasswordHash=", StringComparison.Ordinal));
        Assert.True(Upnp.Core.PasswordHash.Verify("secret", hash[(hash.IndexOf('=') + 1)..]));
        Assert.Equal(2, stored.Length);
        Assert.DoesNotContain(stored, s => s.Contains("secret", StringComparison.Ordinal));
        // What an upgrade takes over is read from what is stored, not from what was given.
        Assert.Equal(hash[(hash.IndexOf('=') + 1)..], ServiceCommand.HashIn(stored));
        foreach (var other in new[] { "/MediaServer:Password=secret", "mediaserver:password=secret" })
            Assert.DoesNotContain(ServiceCommand.Hashed([other]),
                s => s.Contains("secret", StringComparison.Ordinal));
        // "--name value" is refused before anything is stored, without naming the value.
        var refused = Assert.Throws<ArgumentException>(
            () => ServiceCommand.Absolute(["--MediaServer:Password", "secret"]));
        Assert.DoesNotContain("secret", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_unit_may_write_the_media_folders_only_when_files_are_to_be_changed()
    {
        string[] folders = ["--MediaServer:Folders:0=/srv/media"];
        Assert.DoesNotContain("ReadWritePaths", ServiceCommand.Unit("/opt/server", folders), StringComparison.Ordinal);
        Assert.Contains("ReadWritePaths=-\"/srv/media\"\n",
            ServiceCommand.Unit("/opt/server", [.. folders, "--MediaServer:Ftp=true"]), StringComparison.Ordinal);
    }
}
