using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Upnp.App.MediaPlayer.Views;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class SeekSliderTests
{
    [Fact]
    public void Setting_the_value_through_accessibility_is_a_seek()
    {
        var slider = new SeekSlider { Maximum = 100 };
        var steps = new List<(string, double)>();
        slider.AutomationSeekStarted += (_, _) => steps.Add(("start", slider.Value));
        slider.AutomationSeekEnded += (_, _) => steps.Add(("end", slider.Value));

        ((IRangeValueProvider)ControlAutomationPeer.CreatePeerForElement(slider)).SetValue(40);

        Assert.Equal([("start", 0), ("end", 40)], steps);
    }
}
