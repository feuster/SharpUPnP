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
