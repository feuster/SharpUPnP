using Upnp.Core;
using Xunit;

namespace Upnp.Client.Tests;

public sealed class TransportTests : IAsyncDisposable
{
    private const string Type = "urn:schemas-upnp-org:service:AVTransport:1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeBackend _backend = new() { Duration = TimeSpan.FromSeconds(90) };
    private readonly MediaRendererControl _control;
    private AVTransportService _service;
    private readonly List<LastChange> _events = [];

    public TransportTests()
    {
        _control = new(_backend, TimeSpan.FromSeconds(1));
        _service = new(_control, TimeSpan.FromSeconds(10));
        _service.StateChanged += (_, e) =>
        {
            lock (_events) _events.Add(LastChangeSerializer.Read(e.Changes["LastChange"]));
        };
    }

    // For the commands a test holds back. Elsewhere the answer waits for the command, however busy the machine is.
    private void AnswerEarly()
    {
        _service.Dispose();
        _service = new(_control, TimeSpan.FromMilliseconds(200));
    }

    public async ValueTask DisposeAsync()
    {
        _service.Dispose();
        await _control.DisposeAsync();
    }

    private async Task<Dictionary<string, string>> Call(string action, params (string Name, string Value)[] arguments)
    {
        var request = new SoapRequest(Type, action,
            [new("InstanceID", "0"), .. arguments.Select(a => new KeyValuePair<string, string>(a.Name, a.Value))]);
        var response = await _service.InvokeAsync(request, new("http://192.168.0.2/"), Ct);
        return response.Arguments.ToDictionary();
    }

    private async Task<int> Error(string action, params (string, string)[] arguments) =>
        (await Assert.ThrowsAsync<UpnpException>(() => Call(action, arguments))).Code.Value;

    private Task<Dictionary<string, string>> SetUri(string uri = "http://192.168.0.2/a.mp3", string metadata = "") =>
        Call("SetAVTransportURI", ("CurrentURI", uri), ("CurrentURIMetaData", metadata));

    private async Task<string> State() => (await Call("GetTransportInfo"))["CurrentTransportState"];

    [Fact]
    public async Task A_controller_plays_a_track()
    {
        Assert.Equal("NO_MEDIA_PRESENT", await State());
        Assert.Equal("", (await Call("GetCurrentTransportActions"))["Actions"]);
        await SetUri();
        await Call("Play", ("Speed", "1"));
        _backend.Position = TimeSpan.FromSeconds(12);

        var position = await Call("GetPositionInfo");
        Assert.Equal(("1", "0:01:30", "0:00:12", "http://192.168.0.2/a.mp3", "NOT_IMPLEMENTED"), (position["Track"],
            position["TrackDuration"], position["RelTime"], position["TrackURI"], position["AbsTime"]));
        var media = await Call("GetMediaInfo");
        Assert.Equal(("1", "0:01:30", "NETWORK"), (media["NrTracks"], media["MediaDuration"], media["PlayMedium"]));
        Assert.Equal("Play,Stop,Pause,Seek", (await Call("GetCurrentTransportActions"))["Actions"]);

        await Call("Seek", ("Unit", "REL_TIME"), ("Target", "0:00:30"));
        await Call("Seek", ("Unit", "TRACK_NR"), ("Target", "1"));
        await Call("Pause");
        Assert.Equal("PAUSED_PLAYBACK", await State());
        await Call("Stop");
        Assert.Equal("STOPPED", await State());
        Assert.Equal(["load /a.mp3", "play", "seek 30", "seek 0", "pause", "stop"], _backend.Calls);
        Assert.Equal("NORMAL", (await Call("GetTransportSettings"))["PlayMode"]);
        Assert.Equal("NETWORK", (await Call("GetDeviceCapabilities"))["PlayMedia"]);
    }

    [Fact]
    public async Task Errors_have_the_codes_of_the_specification()
    {
        Assert.Equal(701, await Error("Play", ("Speed", "1")));
        Assert.Equal(716, await Error("SetAVTransportURI", ("CurrentURI", "file:///etc/passwd"),
            ("CurrentURIMetaData", "")));
        Assert.Equal(716, await Error("SetAVTransportURI", ("CurrentURI", "not a uri"), ("CurrentURIMetaData", "")));
        Assert.Equal(402, await Error("Play"));
        await SetUri();
        Assert.Equal(717, await Error("Play", ("Speed", "2")));
        // The length is known once the media is loaded.
        await Call("Play", ("Speed", "1"));
        Assert.Equal(710, await Error("Seek", ("Unit", "FRAME"), ("Target", "1")));
        Assert.Equal(711, await Error("Seek", ("Unit", "REL_TIME"), ("Target", "soon")));
        Assert.Equal(711, await Error("Seek", ("Unit", "REL_TIME"), ("Target", "0:05:00")));
        Assert.Equal(711, await Error("Seek", ("Unit", "TRACK_NR"), ("Target", "2")));
        Assert.Equal(701, await Error("Next"));
        Assert.Equal(701, await Error("Previous"));
        Assert.Equal(401, await Error("Record"));
        var request = new SoapRequest(Type, "Stop", [new("InstanceID", "1")]);
        var error = await Assert.ThrowsAsync<UpnpException>(async () =>
            await _service.InvokeAsync(request, new("http://192.168.0.2/"), Ct));
        Assert.Equal(718, error.Code.Value);
    }

    [Fact]
    public async Task A_slow_load_is_answered_early_and_its_failure_reported_later()
    {
        AnswerEarly();
        _backend.HoldLoad = new();
        await SetUri();
        await Call("Play", ("Speed", "1"));
        Assert.Equal("TRANSITIONING", await State());
        await Task.Delay(1500, Ct);
        var info = await Call("GetTransportInfo");
        Assert.Equal(("STOPPED", "ERROR_OCCURRED"),
            (info["CurrentTransportState"], info["CurrentTransportStatus"]));
    }

    [Fact]
    public async Task A_late_failure_of_pause_reaches_the_controller()
    {
        await SetUri();
        await Call("Play", ("Speed", "1"));
        AnswerEarly();
        _backend.HoldPause = new();
        await Call("Pause");
        _backend.HoldPause.SetException(new IOException("late"));
        for (var i = 0; i < 100 && (await Call("GetTransportInfo"))["CurrentTransportStatus"] == "OK"; i++)
            await Task.Delay(20, Ct);
        var info = await Call("GetTransportInfo");
        Assert.Equal(("PLAYING", "ERROR_OCCURRED"),
            (info["CurrentTransportState"], info["CurrentTransportStatus"]));
    }

    [Fact]
    public async Task A_throwing_subscriber_does_not_silence_the_events()
    {
        await using var control = new MediaRendererControl(_backend);
        control.StateChanged += (_, _) => throw new InvalidOperationException("subscriber");
        using var service = new AVTransportService(control);
        var sent = new TaskCompletionSource();
        service.StateChanged += (_, _) => sent.TrySetResult();
        await control.SetUriAsync(new("http://192.168.0.2/a.mp3"), null, Ct);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Changes_are_evented_together_and_none_is_lost()
    {
        var initial = LastChangeSerializer.Read(_service.GetEventedState()["LastChange"]);
        Assert.Equal(LastChangeKind.AvTransport, initial.Kind);
        Assert.Contains(initial.Variables, v => v is { Name: "TransportState", Value: "NO_MEDIA_PRESENT" });

        await SetUri();
        await Call("Play", ("Speed", "1"));
        await Call("Pause");
        await Task.Delay(700, Ct);

        LastChange[] events;
        lock (_events) events = [.. _events];
        Assert.InRange(events.Length, 1, 3);
        var last = events.SelectMany(e => e.Variables).GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.Last().Value);
        Assert.Equal("PAUSED_PLAYBACK", last["TransportState"]);
        Assert.Equal("http://192.168.0.2/a.mp3", last["AVTransportURI"]);
        Assert.DoesNotContain("RelativeTimePosition", last.Keys);
    }
}
