using Avalonia.Markup.Xaml;

namespace Upnp.App.MediaPlayer;

/// <summary>A text of a window in the chosen language, written in XAML with its English text.</summary>
public sealed class TrExtension(string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(english);
}
