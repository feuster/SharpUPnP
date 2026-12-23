using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public class SearchTests
{
    private static readonly DidlItem Song = new("s", "m", "Say \"Hi\"", "object.item.audioItem.musicTrack", [])
    {
        Artist = "The Band",
        Album = "First",
    };

    private static bool Matches(string criteria) => SearchCriteria.Parse(criteria).Matches(Song);

    private static int Error(string criteria) =>
        Assert.Throws<UpnpException>(() => SearchCriteria.Parse(criteria)).Code.Value;

    [Theory]
    [InlineData("*", true)]
    [InlineData("upnp:class derivedfrom \"object.item.audioItem\"", true)]
    [InlineData("upnp:class derivedfrom \"object.item.audio\"", false)]
    [InlineData("upnp:class = \"object.item\"", false)]
    [InlineData("dc:title contains \"say\"", true)]
    [InlineData("upnp:artist = \"the band\"", true)]
    [InlineData("upnp:genre contains \"\"", false)]
    [InlineData("@refID exists false and upnp:album exists true", true)]
    public void Operators(string criteria, bool expected) => Assert.Equal(expected, Matches(criteria));

    [Fact]
    public void And_binds_stronger_than_or()
    {
        Assert.True(Matches("dc:title contains \"Say\" or dc:title contains \"x\" and upnp:artist = \"x\""));
        Assert.False(Matches("(dc:title contains \"Say\" or dc:title contains \"x\") and upnp:artist = \"x\""));
    }

    [Fact]
    public void Escaped_quotes() => Assert.True(Matches("dc:title = \"Say \\\"Hi\\\"\""));

    [Fact]
    public void Too_deep_or_too_long_is_refused()
    {
        var nested = new string('(', 16) + "upnp:album = \"First\"" + new string(')', 16);
        Assert.True(Matches(nested));
        Assert.Equal(708, Error($"({nested})"));
        Assert.Equal(708, Error(new string('(', 100_000)));
        Assert.Equal(708, Error($"dc:title = \"{new string('a', 1024)}\""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("res@size > \"1\"")]
    [InlineData("dc:title ~ \"a\"")]
    [InlineData("dc:title = a")]
    [InlineData("dc:title = \"a")]
    [InlineData("dc:title = \"a\" and")]
    [InlineData("dc:title = \"a\" dc:title = \"b\"")]
    [InlineData("(dc:title = \"a\"")]
    [InlineData("upnp:artist derivedfrom \"a\"")]
    public void Unsupported_or_broken_criteria_are_refused(string criteria) => Assert.Equal(708, Error(criteria));
}
