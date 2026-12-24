using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Upnp.App.MediaPlayer.Views;

/// <summary>A slider that also says when a screen reader or another tool moves it: that sends no pointer or key
/// events.</summary>
public sealed class SeekSlider : Slider
{
    public event EventHandler? AutomationSeekStarted;
    public event EventHandler? AutomationSeekEnded;

    protected override Type StyleKeyOverride => typeof(Slider);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(SeekSlider owner) : RangeBaseAutomationPeer(owner), IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

        protected override string GetClassNameCore() => "Slider";

        void IRangeValueProvider.SetValue(double value)
        {
            if (!owner.IsEffectivelyEnabled) return;
            owner.AutomationSeekStarted?.Invoke(owner, EventArgs.Empty);
            owner.Value = value;
            owner.AutomationSeekEnded?.Invoke(owner, EventArgs.Empty);
        }
    }
}
