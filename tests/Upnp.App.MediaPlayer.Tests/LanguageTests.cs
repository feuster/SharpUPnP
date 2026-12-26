using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed partial class LanguageTests
{
    private static readonly string[] Translated = [.. L.All.Select(l => l.Id).Where(id => id != "en")];

    [Fact]
    public void Every_language_has_every_text_with_the_same_places()
    {
        var keys = L.Texts(Translated[0]).Keys.Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(keys);
        foreach (var id in Translated)
        {
            var texts = L.Texts(id);
            Assert.Equal(keys, texts.Keys.Order(StringComparer.Ordinal));
            foreach (var (english, text) in texts)
            {
                Assert.False(string.IsNullOrWhiteSpace(text), $"{id}: {english}");
                Assert.Equal(Places(english), Places(text));
            }
        }

        static IEnumerable<string> Places(string text) => Place().Matches(text).Select(m => m.Value).Order();
    }

    [Fact]
    public void Every_text_of_the_windows_and_the_web_page_is_translated()
    {
        var apps = Path.GetFullPath(Path.Combine(Here(), "..", "..", "apps"));
        var known = L.Texts(Translated[0]);
        var used = new[] { "Upnp.App.MediaPlayer", "Upnp.App.Controller.Gui", "Upnp.App.MediaServer.Launcher", "Shared" }
            .SelectMany(app => Directory.EnumerateFiles(Path.Combine(apps, app), "*.*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal)))
            .SelectMany(f => InWindows().Matches(File.ReadAllText(f)))
            .Concat(InScript().Matches(File.ReadAllText(Path.Combine(apps, "Upnp.App.MediaServer", "web", "app.js"))))
            .Select(m => m.Groups["text"].Value).Distinct().ToList();
        Assert.True(used.Count > 80, "the texts were not found");
        Assert.DoesNotContain(used, text => !known.ContainsKey(text));
    }

    [Fact]
    public void A_text_without_a_translation_stays_english()
    {
        Assert.Empty(L.Texts("en"));
        Assert.Empty(L.Texts("xx"));
        Assert.Equal("Nobody translated this", L.T("Nobody translated this"));
    }

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [GeneratedRegex(@"\{\d\}")]
    private static partial Regex Place();

    [GeneratedRegex(@"(\{l:Tr '(?<text>[^']*)'\}|\bL\.[TF]\(""(?<text>[^""]*)"")")]
    private static partial Regex InWindows();

    [GeneratedRegex(@"\btr\('(?<text>[^']*)'")]
    private static partial Regex InScript();
}
