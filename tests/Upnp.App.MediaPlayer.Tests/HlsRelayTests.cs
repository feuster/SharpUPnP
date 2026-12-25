using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class HlsRelayTests
{
    [Fact]
    public void Every_address_goes_through_the_relay_and_only_web_addresses_stay()
    {
        const string Manifest = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,URI="audio/de.m3u8",NAME="x"
            #EXT-X-KEY:METHOD=AES-128,URI="file:///etc/passwd"
            #EXT-X-MAP:URI=//other.example/init.mp4
            segment.ts?a=1
            file:///C:/secret.ts
            \\server\share\x.ts
            """;

        var result = HlsRelay.Rewrite(Manifest, new("https://host.example/live/master.m3u8"),
            uri => new("http://127.0.0.1/r?" + uri.AbsoluteUri));

        Assert.Equal(
            [
                "#EXTM3U",
                "#EXT-X-MEDIA:TYPE=AUDIO,URI=\"http://127.0.0.1/r?https://host.example/live/audio/de.m3u8\",NAME=\"x\"",
                "#EXT-X-KEY:METHOD=AES-128,URI=\"\"",
                "#EXT-X-MAP:URI=\"http://127.0.0.1/r?https://other.example/init.mp4\"",
                "http://127.0.0.1/r?https://host.example/live/segment.ts?a=1",
                "",
                "",
                "",
            ],
            result.Split('\n'));
    }
}
