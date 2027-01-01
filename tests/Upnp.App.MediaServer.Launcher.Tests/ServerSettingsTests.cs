using Upnp.App.MediaServer.Launcher;
using Xunit;

namespace Upnp.App.MediaServer.Launcher.Tests;

public class ServerSettingsTests
{
    private static readonly string[] Off =
        ["--MediaServer:Conversion=light", "--MediaServer:SavePreviews=false", "--MediaServer:SoftwareDecoding=false","--MediaServer:WebUpload=false", "--MediaServer:Ftp=false", "--MediaServer:FtpPlain=false"];

    [Fact]
    public void Empty_fields_are_left_to_the_file()
    {
        var arguments = new ServerSettings { Folders = ["a", " ", "b"] }.Arguments([], []);

        Assert.Equal(["--MediaServer:Folders:0=a", "--MediaServer:Folders:1=b", "--MediaServer:WebPage=true", .. Off],
            arguments);
    }

    [Fact]
    public void List_entries_of_the_file_beyond_the_given_ones_are_blanked()
    {
        var arguments = new ServerSettings { Folders = ["a"] }.Arguments([0, 1, 8], [0]);

        Assert.Equal(["--MediaServer:Folders:0=a", "--MediaServer:Folders:1=", "--MediaServer:Folders:8=",
            "--MediaServer:Interfaces:0=", "--MediaServer:WebPage=true", .. Off], arguments);
    }

    [Theory]
    [InlineData("""{ "MediaServer": { "Folders": [ "a", "b" ] } }""", new[] { 0, 1 })]
    [InlineData("""{ /* note */ "mediaServer": { "folders": { "3": "a", "x": "b" }, } }""", new[] { 3 })]
    [InlineData("""{ "Logging": {} }""", new int[0])]
    public void The_indexes_of_the_file_are_found(string json, int[] expected)
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), json);

        Assert.Equal(expected, ServerSettings.FileIndexes(Path.Combine(folder, "server"), "Folders"));
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [InlineData("", "", "", true)]
    [InlineData("0", "65535", "00:00:00", true)]
    [InlineData("65536", "", "", false)]
    [InlineData("", "80a", "", false)]
    [InlineData("", "", "5", false)]
    [InlineData("", "", "00:00:30", false)]
    public void Values_are_checked_as_the_server_does(string port, string webPort, string rescan, bool fine)
    {
        var settings = new ServerSettings { Folders = ["a"], Port = port, WebPort = webPort, RescanInterval = rescan };

        Assert.Equal(fine, settings.Problem() is null);
    }

    [Fact]
    public void A_folder_and_an_existing_ffmpeg_are_required()
    {
        Assert.NotNull(new ServerSettings().Problem());
        Assert.NotNull(new ServerSettings { Folders = ["a"], FFmpegPath = "no such file" }.Problem());
    }

    [Fact]
    public void The_shown_command_line_is_quoted()
    {
        Assert.Equal("s --a=b \"--f=C:\\My Media\\\\\"",
            ServerSettings.CommandLine(["s", "--a=b", @"--f=C:\My Media\"], windows: true));
        Assert.Equal("s '--n=Bob'\\''s $x'", ServerSettings.CommandLine(["s", "--n=Bob's $x"], windows: false));
    }

    [Fact]
    public void Saved_values_come_back()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var file = Path.Combine(folder, "sub", "launcher.json");
        var settings = new ServerSettings { Folders = ["a", "b"], Interfaces = ["LAN"], WebPage = false, Port = "1" };
        settings.Save(file);

        var loaded = ServerSettings.Load(file);

        Assert.Equal(settings.Arguments([], []), loaded.Arguments([], []));
        Assert.False(ServerSettings.Load(Path.Combine(folder, "none.json")).Folders.Any());
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    public void Less_than_five_percent_free_is_little(long free, bool low) =>
        Assert.Equal(low, TrayPreviews.IsLow(free, 1000));

    [Fact]
    public void Upload_and_ftp_need_a_login_and_pass_the_hash_on()
    {
        var on = new ServerSettings { Ftp = true, WebUpload = true };
        Assert.NotNull(on.Problem());
        Assert.NotNull((on with { User = "me", PasswordHash = "h", WebPage = false }).Problem());
        var arguments = (on with { User = "me", PasswordHash = "h" }).Arguments([], []);
        Assert.Contains("--MediaServer:Ftp=true", arguments);
        Assert.Contains("--MediaServer:WebUpload=true", arguments);
        Assert.Contains("--MediaServer:PasswordHash=h", arguments);
        var off = new ServerSettings { User = "me", PasswordHash = "h" }.Arguments([], []);
        Assert.Contains("--MediaServer:Ftp=false", off);
        Assert.Contains("--MediaServer:WebUpload=false", off);
        Assert.Contains("--MediaServer:FtpPlain=false", off);
        Assert.DoesNotContain(off, a => a.Contains("User", StringComparison.Ordinal));
    }
}
