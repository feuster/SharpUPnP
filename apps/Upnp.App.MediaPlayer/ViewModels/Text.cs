using System.Globalization;

namespace Upnp.App.MediaPlayer.ViewModels;

internal static class Text
{
    /// <summary>What others sent, without control and direction characters.</summary>
    public static string Clean(string? text) => text is null
        ? ""
        : new([.. text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)]);
}
