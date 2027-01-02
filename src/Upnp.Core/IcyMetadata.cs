using System.Globalization;
using System.Text;

namespace Upnp.Core;

/// <summary>What an internet radio station puts between its sound (ICY).</summary>
public static class IcyMetadata
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>The song of a block, without control and direction characters; null when the block names none.</summary>
    public static string? Title(ReadOnlySpan<byte> block)
    {
        string text;
        try
        {
            text = Utf8.GetString(block);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(block);
        }
        const string Start = "StreamTitle='";
        var from = text.IndexOf(Start, StringComparison.Ordinal);
        if (from < 0) return null;
        from += Start.Length;
        // A song may hold an apostrophe: only one before a semicolon ends it.
        var to = text.IndexOf("';", from, StringComparison.Ordinal);
        if (to < 0) return null;
        return new string([.. text[from..to].Where(c => !char.IsControl(c)
            && char.GetUnicodeCategory(c) != UnicodeCategory.Format)]).Trim();
    }
}
