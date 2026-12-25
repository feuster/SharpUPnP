using System.Security;
using Upnp.Core;
using static Upnp.Client.ServiceCalls;

namespace Upnp.Client;

/// <summary>AVTransport:1 with the one instance 0; its tracks are those of the renderer's queue.</summary>
internal sealed class AVTransportService : IUpnpService, IDisposable
{
    private const string Unknown = "NOT_IMPLEMENTED";
    private const string UnknownCount = "2147483647";
    private const int MaxEventedMetadata = 100 * 1024;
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
            Variable("CurrentPlayMode", "NORMAL", "REPEAT_ONE", "REPEAT_ALL"),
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
                await AnswerAsync(_control.SetUriAsync(uri, metadata, default), _reply, ct).ConfigureAwait(false);
                break;
            case "Play":
                if (Argument(request, "Speed") != "1") throw new UpnpException(new(717), "Play speed not supported");
                await AnswerAsync(_control.PlayAsync(default), _reply, ct).ConfigureAwait(false);
                break;
            case "Pause":
                await AnswerAsync(_control.PauseAsync(default), _reply, ct).ConfigureAwait(false);
                break;
            case "Stop":
                await AnswerAsync(_control.StopAsync(default), _reply, ct).ConfigureAwait(false);
                break;
            case "Seek":
                await AnswerAsync(Seek(request, state), _reply, ct).ConfigureAwait(false);
                break;
            case "Next" or "Previous":
                await AnswerAsync(_control.SkipAsync(request.ActionName == "Next" ? 1 : -1, default), _reply, ct)
                    .ConfigureAwait(false);
                break;
            case "GetMediaInfo":
                result =
                [
                    new("NrTracks", Text(state.Tracks)), new("MediaDuration", Duration(state)),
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
                    new("Track", Text(state.Track)), new("TrackDuration", Duration(state)),
                    new("TrackMetaData", state.MetadataXml ?? ""), new("TrackURI", Address(state)),
                    new("RelTime", UpnpDuration.Format(_control.Position)), new("AbsTime", Unknown),
                    new("RelCount", UnknownCount), new("AbsCount", UnknownCount),
                ];
                break;
            case "GetDeviceCapabilities":
                result = [new("PlayMedia", "NETWORK"), new("RecMedia", Unknown), new("RecQualityModes", Unknown)];
                break;
            case "GetTransportSettings":
                result = [new("PlayMode", Mode(state)), new("RecQualityMode", Unknown)];
                break;
            case "GetCurrentTransportActions":
                result = [new("Actions", Actions(state))];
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

    private Task Seek(SoapRequest request, RendererState state)
    {
        var target = Argument(request, "Target");
        // Another track of the queue; the one that plays starts over.
        if (Argument(request, "Unit") == "TRACK_NR" && int.TryParse(target, out var track) && track >= 1
            && track <= state.Tracks && track != state.Track)
            return _control.SkipAsync(track - state.Track, default);
        return _control.SeekAsync(Target(request, state), default);
    }

    private static TimeSpan Target(SoapRequest request, RendererState state)
    {
        var target = Argument(request, "Target");
        return Argument(request, "Unit") switch
        {
            "REL_TIME" when UpnpDuration.TryParse(target, out var time) => time,
            "TRACK_NR" when target == Text(Math.Max(1, state.Track)) => TimeSpan.Zero,
            "REL_TIME" or "TRACK_NR" => throw new UpnpException(new(711), "Illegal seek target"),
            _ => throw new UpnpException(new(710), "Seek mode not supported"),
        };
    }

    private IReadOnlyList<LastChangeVariable> Variables()
    {
        var state = _control.State;
        var metadata = state.MetadataXml ?? "";
        // It is sent twice, escaped, and must stay readable. GetMediaInfo still has it.
        if (SecurityElement.Escape(metadata).Length > MaxEventedMetadata) metadata = "";
        LastChangeVariable V(string name, string value) => new(name, value, 0, null);
        return
        [
            V("TransportState", Name(state.Transport)), V("TransportStatus", Status(state)),
            V("TransportPlaySpeed", "1"), V("CurrentPlayMode", Mode(state)),
            V("PlaybackStorageMedium", state.Uri is null ? "NONE" : "NETWORK"),
            V("NumberOfTracks", Text(state.Tracks)), V("CurrentTrack", Text(state.Track)),
            V("CurrentTrackDuration", Duration(state)), V("CurrentMediaDuration", Duration(state)),
            V("AVTransportURI", Address(state)), V("CurrentTrackURI", Address(state)),
            V("AVTransportURIMetaData", metadata), V("CurrentTrackMetaData", metadata),
            V("CurrentTransportActions", Actions(state)),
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
    private static string Actions(RendererState state) => Actions(state.Transport)
        + (state.HasNext ? ",Next" : "") + (state.HasPrevious ? ",Previous" : "");

    private static string Mode(RendererState state) => (state.Queued ? state.Repeat : RepeatMode.Off) switch
    {
        RepeatMode.One => "REPEAT_ONE",
        RepeatMode.All => "REPEAT_ALL",
        _ => "NORMAL",
    };

    private static string Text(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Actions(TransportState state) => state switch
    {
        TransportState.Stopped => "Play,Stop,Seek",
        TransportState.Transitioning => "Stop",
        TransportState.Playing or TransportState.PausedPlayback => "Play,Stop,Pause,Seek",
        _ => "",
    };

    private static string Status(RendererState state) => state.Failed ? "ERROR_OCCURRED" : "OK";

    private static string Address(RendererState state) => state.Uri?.OriginalString ?? "";

    private static string Duration(RendererState state) => state.Uri is null ? "0:00:00"
        : state.Duration is { } duration ? UpnpDuration.Format(duration) : Unknown;
}
