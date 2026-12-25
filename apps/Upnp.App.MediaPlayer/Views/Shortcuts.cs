using Avalonia.Input;
using Upnp.App.MediaPlayer.ViewModels;

namespace Upnp.App.MediaPlayer.Views;

/// <summary>Keys that work anywhere in the player's windows, unless the focused control wants them itself.</summary>
public static class Shortcuts
{
    private const int VolumeStep = 5;

    public static bool Handle(Key key, KeyModifiers modifiers, TransportViewModel transport)
    {
        switch (key, modifiers)
        {
            case (Key.Space or Key.MediaPlayPause, KeyModifiers.None):
                // Execute does not ask: a held key would send a command on top of the running one.
                if (transport.PlayPauseCommand.CanExecute(null)) transport.PlayPauseCommand.Execute(null);
                return true;
            case (Key.MediaNextTrack, KeyModifiers.None) or (Key.Right, KeyModifiers.Control):
                if (transport.NextCommand.CanExecute(null)) transport.NextCommand.Execute(null);
                return true;
            case (Key.MediaPreviousTrack, KeyModifiers.None) or (Key.Left, KeyModifiers.Control):
                if (transport.PreviousCommand.CanExecute(null)) transport.PreviousCommand.Execute(null);
                return true;
            case (Key.M, KeyModifiers.Control):
                if (transport.MuteCommand.CanExecute(null)) transport.MuteCommand.Execute(null);
                return true;
            case (Key.Up or Key.Down, KeyModifiers.Control):
                transport.Volume = Math.Clamp(transport.Volume + (key == Key.Up ? VolumeStep : -VolumeStep), 0, 100);
                return true;
            default:
                return false;
        }
    }
}
