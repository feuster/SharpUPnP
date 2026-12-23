using System.Globalization;
using Upnp.Core;
using static Upnp.Client.ServiceCalls;

namespace Upnp.Client;

/// <summary>RenderingControl:1: volume and mute of the one instance 0.</summary>
internal sealed class RenderingControlService : IUpnpService, IDisposable
{
    private const string Preset = "FactoryDefaults";
    private readonly IMediaRendererControl _control;
    private readonly TimeSpan _reply = TimeSpan.FromSeconds(2);
    private readonly LastChangeQueue _lastChange;

    public RenderingControlService(IMediaRendererControl control)
    {
        _control = control;
        _lastChange = new(LastChangeKind.RenderingControl, Variables,
            xml => StateChanged?.Invoke(this, new(new Dictionary<string, string> { ["LastChange"] = xml })));
        _control.StateChanged += OnState;
    }

    public string ServiceType => "urn:schemas-upnp-org:service:RenderingControl:1";
    public string ServiceId => "urn:upnp-org:serviceId:RenderingControl";
    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public ServiceDescription Description { get; } = new(
        [
            Action("ListPresets", Out("CurrentPresetNameList", "PresetNameList")),
            Action("SelectPreset", In("PresetName", "A_ARG_TYPE_PresetName")),
            Action("GetMute", In("Channel", "A_ARG_TYPE_Channel"), Out("CurrentMute", "Mute")),
            Action("SetMute", In("Channel", "A_ARG_TYPE_Channel"), In("DesiredMute", "Mute")),
            Action("GetVolume", In("Channel", "A_ARG_TYPE_Channel"), Out("CurrentVolume", "Volume")),
            Action("SetVolume", In("Channel", "A_ARG_TYPE_Channel"), In("DesiredVolume", "Volume")),
        ],
        [
            new("LastChange", "string", true, null, [], null),
            Variable("PresetNameList"),
            new("Mute", "boolean", false, null, [], null),
            new("Volume", "ui2", false, null, [], new("0", "100", "1")),
            Variable("A_ARG_TYPE_Channel", "Master"),
            Variable("A_ARG_TYPE_PresetName", Preset),
            Number("A_ARG_TYPE_InstanceID", "ui4"),
        ]);

    public IReadOnlyDictionary<string, string> GetEventedState() =>
        new Dictionary<string, string> { ["LastChange"] = _lastChange.Full() };

    public async ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        if (!Description.Actions.Any(a => a.Name == request.ActionName))
            throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action");
        if (Argument(request, "InstanceID") != "0") throw new UpnpException(new(702), "Invalid InstanceID");

        IReadOnlyList<KeyValuePair<string, string>> result = [];
        switch (request.ActionName)
        {
            case "ListPresets":
                result = [new("CurrentPresetNameList", Preset)];
                break;
            case "SelectPreset":
                if (Argument(request, "PresetName") != Preset) throw new UpnpException(new(701), "Invalid Name");
                await AnswerAsync(_control.SetVolumeAsync(100, default), _reply, ct).ConfigureAwait(false);
                await AnswerAsync(_control.SetMuteAsync(false, default), _reply, ct).ConfigureAwait(false);
                break;
            case "GetMute":
                Master(request);
                result = [new("CurrentMute", _control.State.Mute ? "1" : "0")];
                break;
            case "SetMute":
                Master(request);
                var mute = Argument(request, "DesiredMute") switch
                {
                    "1" or "true" or "yes" => true,
                    "0" or "false" or "no" => false,
                    _ => throw new UpnpException(UpnpErrorCode.InvalidArgs, "Invalid Args"),
                };
                await AnswerAsync(_control.SetMuteAsync(mute, default), _reply, ct).ConfigureAwait(false);
                break;
            case "GetVolume":
                Master(request);
                result = [new("CurrentVolume", Text(_control.State.Volume))];
                break;
            case "SetVolume":
                Master(request);
                if (!int.TryParse(Argument(request, "DesiredVolume"), NumberStyles.None, CultureInfo.InvariantCulture,
                        out var volume) || volume > 100)
                    throw new UpnpException(UpnpErrorCode.ArgumentValueOutOfRange, "Argument Value Out of Range");
                await AnswerAsync(_control.SetVolumeAsync(volume, default), _reply, ct).ConfigureAwait(false);
                break;
        }
        return new(request.ServiceType, request.ActionName, result);
    }

    public void Dispose()
    {
        _control.StateChanged -= OnState;
        _lastChange.Dispose();
    }

    private void OnState(object? sender, RendererState state) => _lastChange.Poke();

    private static void Master(SoapRequest request)
    {
        if (Argument(request, "Channel") != "Master")
            throw new UpnpException(UpnpErrorCode.InvalidArgs, "Invalid Args");
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private IReadOnlyList<LastChangeVariable> Variables()
    {
        var state = _control.State;
        return
        [
            new("Volume", Text(state.Volume), 0, "Master"),
            new("Mute", state.Mute ? "1" : "0", 0, "Master"),
            new("PresetNameList", Preset, 0, null),
        ];
    }
}
