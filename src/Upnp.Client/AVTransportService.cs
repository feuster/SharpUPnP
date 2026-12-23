using Upnp.Core;

namespace Upnp.Client;

/// <summary>AVTransport:1 with the one instance 0 and one track.</summary>
internal sealed class AVTransportService : IUpnpService, IDisposable
{
    private const string Unknown = "NOT_IMPLEMENTED";
    private const string UnknownCount = "2147483647";
    private readonly IMediaRendererControl _control;
    private readonly TimeSpan _reply;
    private readonly LastChangeQueue _lastChange;

    /// <summary>A command that takes longer than the reply time is answered before it has finished.</summary>
    public AVTransportService(IMediaRendererControl control, TimeSpan? replyAfter = null)
    {
        _control = control;
        _reply = replyAfter ?? TimeSpan.FromSeconds(2);
        _lastChange = new(LastChangeKind.AvTransport, Variables,
            xml => StateChanged?.Invoke(this, new(new Dictionary<string, string> { ["LastChange"] = xml })));
        _control.StateChanged += OnState;
    }

    public string ServiceType => "urn:schemas-upnp-org:service:AVTransport:1";
    public string ServiceId => "urn:upnp-org:serviceId:AVTransport";
    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public ServiceDescription Description { get; } = new(
        [
            Action("SetAVTransportURI", In("CurrentURI", "AVTransportURI"),
                In("CurrentURIMetaData", "AVTransportURIMetaData")),
            Action("GetMediaInfo", Out("NrTracks", "NumberOfTracks"), Out("MediaDuration", "CurrentMediaDuration"),
                Out("CurrentURI", "AVTransportURI"), Out("CurrentURIMetaData", "AVTransportURIMetaData"),
                Out("NextURI", "NextAVTransportURI"), Out("NextURIMetaData", "NextAVTransportURIMetaData"),
                Out("PlayMedium", "PlaybackStorageMedium"), Out("RecordMedium", "RecordStorageMedium"),
                Out("WriteStatus", "RecordMediumWriteStatus")),
            Action("GetTransportInfo", Out("CurrentTransportState", "TransportState"),
                Out("CurrentTransportStatus", "TransportStatus"), Out("CurrentSpeed", "TransportPlaySpeed")),
            Action("GetPositionInfo", Out("Track", "CurrentTrack"), Out("TrackDuration", "CurrentTrackDuration"),
                Out("TrackMetaData", "CurrentTrackMetaData"), Out("TrackURI", "CurrentTrackURI"),
                Out("RelTime", "RelativeTimePosition"), Out("AbsTime", "AbsoluteTimePosition"),
                Out("RelCount", "RelativeCounterPosition"), Out("AbsCount", "AbsoluteCounterPosition")),
            Action("GetDeviceCapabilities", Out("PlayMedia", "PossiblePlaybackStorageMedia"),
                Out("RecMedia", "PossibleRecordStorageMedia"), Out("RecQualityModes", "PossibleRecordQualityModes")),
            Action("GetTransportSettings", Out("PlayMode", "CurrentPlayMode"),
                Out("RecQualityMode", "CurrentRecordQualityMode")),
            Action("GetCurrentTransportActions", Out("Actions", "CurrentTransportActions")),
            Action("Stop"),
            Action("Play", In("Speed", "TransportPlaySpeed")),
            Action("Pause"),
            Action("Seek", In("Unit", "A_ARG_TYPE_SeekMode"), In("Target", "A_ARG_TYPE_SeekTarget")),
            Action("Next"),
            Action("Previous"),
        ],
        [
            new("LastChange", "string", true, null, [], null),
            Variable("TransportState", "STOPPED", "PLAYING", "TRANSITIONING", "PAUSED_PLAYBACK", "NO_MEDIA_PRESENT"),
            Variable("TransportStatus", "OK", "ERROR_OCCURRED"),
            Variable("TransportPlaySpeed", "1"),
            Variable("PlaybackStorageMedium", "NETWORK", "NONE"),
            Variable("RecordStorageMedium", Unknown),
            Variable("PossiblePlaybackStorageMedia"), Variable("PossibleRecordStorageMedia"),
            Variable("CurrentPlayMode", "NORMAL"),
            Variable("RecordMediumWriteStatus", Unknown),
            Variable("CurrentRecordQualityMode", Unknown),
            Variable("PossibleRecordQualityModes"),
            Number("NumberOfTracks", "ui4"), Number("CurrentTrack", "ui4"),
            Variable("CurrentTrackDuration"), Variable("CurrentMediaDuration"), Variable("CurrentTrackMetaData"),
            Variable("CurrentTrackURI"), Variable("AVTransportURI"), Variable("AVTransportURIMetaData"),
            Variable("NextAVTransportURI"), Variable("NextAVTransportURIMetaData"),
            Variable("RelativeTimePosition"), Variable("AbsoluteTimePosition"),
            Number("RelativeCounterPosition", "i4"), Number("AbsoluteCounterPosition", "i4"),
            Variable("CurrentTransportActions"),
            Variable("A_ARG_TYPE_SeekMode", "REL_TIME", "TRACK_NR"),
            Variable("A_ARG_TYPE_SeekTarget"),
            Number("A_ARG_TYPE_InstanceID", "ui4"),
        ]);

    public IReadOnlyDictionary<string, string> GetEventedState() =>
        new Dictionary<string, string> { ["LastChange"] = _lastChange.Full() };

    public async ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        if (!Description.Actions.Any(a => a.Name == request.ActionName))
            throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action");
        if (Argument(request, "InstanceID") != "0") throw new UpnpException(new(718), "Invalid InstanceID");

        var state = _control.State;
        IReadOnlyList<KeyValuePair<string, string>> result = [];
        switch (request.ActionName)
        {
            case "SetAVTransportURI":
                var text = Argument(request, "CurrentURI");
                var metadata = Argument(request, "CurrentURIMetaData");
                Uri? uri = null;
                if (text.Length > 0 && !Uri.TryCreate(text, UriKind.Absolute, out uri))
                    throw new UpnpException(new(716), "Resource not found");
                await RunAsync(_control.SetUriAsync(uri, metadata, default), ct).ConfigureAwait(false);
                break;
            case "Play":
                if (Argument(request, "Speed") != "1") throw new UpnpException(new(717), "Play speed not supported");
                await RunAsync(_control.PlayAsync(default), ct).ConfigureAwait(false);
                break;
            case "Pause":
                await RunAsync(_control.PauseAsync(default), ct).ConfigureAwait(false);
                break;
            case "Stop":
                await RunAsync(_control.StopAsync(default), ct).ConfigureAwait(false);
                break;
            case "Seek":
                await RunAsync(_control.SeekAsync(Target(request), default), ct).ConfigureAwait(false);
                break;
            case "Next" or "Previous":
                throw new UpnpException(UpnpErrorCode.TransitionNotAvailable, "Transition not available");
            case "GetMediaInfo":
                result =
                [
                    new("NrTracks", Tracks(state)), new("MediaDuration", Duration(state)),
                    new("CurrentURI", Address(state)), new("CurrentURIMetaData", state.MetadataXml ?? ""),
                    new("NextURI", Unknown), new("NextURIMetaData", Unknown),
                    new("PlayMedium", state.Uri is null ? "NONE" : "NETWORK"), new("RecordMedium", Unknown),
                    new("WriteStatus", Unknown),
                ];
                break;
            case "GetTransportInfo":
                result =
                [
                    new("CurrentTransportState", Name(state.Transport)),
                    new("CurrentTransportStatus", Status(state)), new("CurrentSpeed", "1"),
                ];
                break;
            case "GetPositionInfo":
                result =
                [
                    new("Track", Tracks(state)), new("TrackDuration", Duration(state)),
                    new("TrackMetaData", state.MetadataXml ?? ""), new("TrackURI", Address(state)),
                    new("RelTime", UpnpDuration.Format(_control.Position)), new("AbsTime", Unknown),
                    new("RelCount", UnknownCount), new("AbsCount", UnknownCount),
                ];
                break;
            case "GetDeviceCapabilities":
                result = [new("PlayMedia", "NETWORK"), new("RecMedia", Unknown), new("RecQualityModes", Unknown)];
                break;
            case "GetTransportSettings":
                result = [new("PlayMode", "NORMAL"), new("RecQualityMode", Unknown)];
                break;
            case "GetCurrentTransportActions":
                result = [new("Actions", Actions(state.Transport))];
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

    // Loading can take longer than a controller waits for an answer. Later failures show in TransportStatus.
    private async Task RunAsync(Task command, CancellationToken ct)
    {
        _ = command.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        if (await Task.WhenAny(command, Task.Delay(_reply, ct)).ConfigureAwait(false) == command)
            await command.ConfigureAwait(false);
        else
            ct.ThrowIfCancellationRequested();
    }

    private static TimeSpan Target(SoapRequest request)
    {
        var target = Argument(request, "Target");
        return Argument(request, "Unit") switch
        {
            "REL_TIME" when UpnpDuration.TryParse(target, out var time) => time,
            "TRACK_NR" when target == "1" => TimeSpan.Zero,
            "REL_TIME" or "TRACK_NR" => throw new UpnpException(new(711), "Illegal seek target"),
            _ => throw new UpnpException(new(710), "Seek mode not supported"),
        };
    }

    private static string Argument(SoapRequest request, string name)
    {
        foreach (var (key, value) in request.Arguments)
            if (key == name)
                return value;
        throw new UpnpException(UpnpErrorCode.InvalidArgs, "Invalid Args");
    }

    private IReadOnlyList<LastChangeVariable> Variables()
    {
        var state = _control.State;
        var metadata = state.MetadataXml ?? "";
        LastChangeVariable V(string name, string value) => new(name, value, 0, null);
        return
        [
            V("TransportState", Name(state.Transport)), V("TransportStatus", Status(state)),
            V("TransportPlaySpeed", "1"), V("CurrentPlayMode", "NORMAL"),
            V("PlaybackStorageMedium", state.Uri is null ? "NONE" : "NETWORK"),
            V("NumberOfTracks", Tracks(state)), V("CurrentTrack", Tracks(state)),
            V("CurrentTrackDuration", Duration(state)), V("CurrentMediaDuration", Duration(state)),
            V("AVTransportURI", Address(state)), V("CurrentTrackURI", Address(state)),
            V("AVTransportURIMetaData", metadata), V("CurrentTrackMetaData", metadata),
            V("CurrentTransportActions", Actions(state.Transport)),
        ];
    }

    private static string Name(TransportState state) => state switch
    {
        TransportState.Stopped => "STOPPED",
        TransportState.Transitioning => "TRANSITIONING",
        TransportState.Playing => "PLAYING",
        TransportState.PausedPlayback => "PAUSED_PLAYBACK",
        _ => "NO_MEDIA_PRESENT",
    };

    // The same rules as the control's.
    private static string Actions(TransportState state) => state switch
    {
        TransportState.Stopped => "Play,Stop,Seek",
        TransportState.Transitioning => "Stop",
        TransportState.Playing or TransportState.PausedPlayback => "Play,Stop,Pause,Seek",
        _ => "",
    };

    private static string Status(RendererState state) => state.Failed ? "ERROR_OCCURRED" : "OK";

    private static string Tracks(RendererState state) => state.Uri is null ? "0" : "1";

    private static string Address(RendererState state) => state.Uri?.AbsoluteUri ?? "";

    private static string Duration(RendererState state) => state.Uri is null ? "0:00:00"
        : state.Duration is { } duration ? UpnpDuration.Format(duration) : Unknown;

    private static ActionDescription Action(string name, params ArgumentDescription[] arguments) =>
        new(name, [In("InstanceID", "A_ARG_TYPE_InstanceID"), .. arguments]);

    private static ArgumentDescription In(string name, string variable) => new(name, ArgumentDirection.In, variable);

    private static ArgumentDescription Out(string name, string variable) => new(name, ArgumentDirection.Out, variable);

    private static StateVariable Variable(string name, params string[] allowed) =>
        new(name, "string", false, null, allowed, null);

    private static StateVariable Number(string name, string type) => new(name, type, false, null, [], null);
}
