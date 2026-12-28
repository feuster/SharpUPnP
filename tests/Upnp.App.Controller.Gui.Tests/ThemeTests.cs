using System.Globalization;
using Xunit;

namespace Upnp.App.Controller.Gui.Tests;

public sealed class ThemeTests
{
    [Fact]
    public void Text_can_be_read_in_every_theme()
    {
        foreach (var theme in Themes.All)
        {
            foreach (var text in new[] { theme.Ink, theme.Muted, theme.Accent, theme.Error })
            foreach (var behind in new[] { theme.Ground, theme.Surface })
                Assert.True(Contrast(text, behind) >= 4.5, $"{theme.Id}: {text} on {behind}");
            Assert.True(Contrast(theme.OnAccent, theme.Accent) >= 4.5, $"{theme.Id}: text on the accent");
            Assert.True(Contrast(theme.OnAccent, theme.AccentHover) >= 4.5, $"{theme.Id}: text on the hover colour");
            Assert.True(Contrast("#FFFFFF", theme.Folder) >= 4.5, $"{theme.Id}: the icon of a folder");
            Assert.True(Contrast("#FFFFFF", theme.Up) >= 4.5, $"{theme.Id}: the icon of one folder up");
        }
    }

    [Fact]
    public void Text_can_be_read_on_glass()
    {
        foreach (var theme in Themes.All.Where(t => t.Glass))
        {
            // A bar lets through what scrolls below it, at worst white or black, and shines at the top. Only plain
            // and secondary text stands on it: links there are not in the accent.
            var bars = new[] { "#FFFFFF", "#000000" }
                .Select(below => Themes.Mix(below, theme.Surface, Themes.GlassOpacity))
                .SelectMany(bar => new[] { bar, Themes.Mix(bar, "#FFFFFF", theme.Sheen) });
            foreach (var text in new[] { theme.Ink, theme.Muted })
            foreach (var back in bars)
                Assert.True(Contrast(text, back) >= 4.5, $"{theme.Id}: {text} on a bar, {back}");
            string[] behind =
            [
                Themes.Mix(theme.Surface, "#FFFFFF", theme.Sheen),
                Themes.Mix(theme.Ground, theme.Accent, Themes.Glow),
                Themes.Mix(theme.Ground, theme.Folder, Themes.Glow),
            ];
            foreach (var text in new[] { theme.Ink, theme.Muted, theme.Accent, theme.Error })
            foreach (var back in behind)
                Assert.True(Contrast(text, back) >= 4.5, $"{theme.Id}: {text} on {back}");
            foreach (var accent in new[] { theme.Accent, theme.AccentHover })
                Assert.True(Contrast(theme.OnAccent, Themes.Mix(accent, "#FFFFFF", Themes.AccentSheen)) >= 4.5,
                    $"{theme.Id}: text on the shining accent");
        }
    }

    [Fact]
    public void Every_colour_theme_has_a_glass_one_and_the_default_stays()
    {
        var plain = Themes.All.Where(t => !t.Glass).ToList();
        Assert.All(plain, t => Assert.True(Themes.Find(t.Id + "-glass")?.Glass));
        Assert.Equal(plain.Count * 2, Themes.All.Count);
        Assert.Equal("system", Themes.System);
    }

    [Fact]
    public void A_theme_that_is_not_there_leaves_the_choice_to_the_system()
    {
        Assert.Null(Themes.Find(Themes.System));
        Assert.Null(Themes.Find("gone"));
        // The two the system switches between.
        Assert.NotNull(Themes.Find("light"));
        Assert.NotNull(Themes.Find("dark"));
    }

    // As WCAG counts it.
    private static double Contrast(string one, string other)
    {
        static double Light(string colour)
        {
            double Part(int at)
            {
                var c = int.Parse(colour.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
        }

        var (a, b) = (Light(one), Light(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
