using Microsoft.Extensions.Logging;
using Upnp.Core;
using Xunit;

namespace Upnp.Hosting.Tests;

public class DispatchTests
{
    private const string Type = "urn:schemas-upnp-org:service:SwitchPower:1";
    private static readonly Uri BaseUrl = new("http://127.0.0.1:1234/abc");
    private FakeService _service = new();
    private SoapRequest? _seen;
    private Uri? _seenBase;

    public DispatchTests() => _service.Invoke = (request, baseUrl, _) =>
    {
        _seen = request;
        _seenBase = baseUrl;
        // Deliberately in the wrong order and with a foreign type: the dispatcher sorts that out.
        return ValueTask.FromResult(new SoapResponse("x", "y", [new("Y", "2"), new("X", "1")]));
    };

    private ValueTask<SoapResponse> Call(string action, string type = Type, string service = "0",
        params (string Name, string Value)[] arguments) =>
        new ActionDispatcher(new(new FakeDevice { Services = [_service] }), () => BaseUrl).HandleAsync(service,
            new(type, action, [.. arguments.Select(a => new KeyValuePair<string, string>(a.Name, a.Value))]),
            TestContext.Current.CancellationToken);

    private async Task<int> Error(string action, string type = Type, string service = "0",
        params (string, string)[] arguments) =>
        (await Assert.ThrowsAsync<UpnpException>(async () => await Call(action, type, service, arguments)))
        .Code.Value;

    private sealed class Recorder : ILogger
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Lines.Add(formatter(state, exception));
        }
    }

    [Fact]
    public async Task A_call_naming_a_lower_version_is_answered_as_that_version()
    {
        _service = new FakeService { ServiceType = "urn:schemas-upnp-org:service:SwitchPower:2" };
        _service.Invoke = (request, _, _) =>
        {
            _seen = request;
            return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName,
                [new("X", "1"), new("Y", "2")]));
        };

        var response = await Call("Mix", arguments: [("A", "a"), ("B", "b")]);

        Assert.Equal(Type, response.ServiceType);
        Assert.Equal("urn:schemas-upnp-org:service:SwitchPower:2", _seen!.ServiceType);
    }

    [Fact]
    public async Task A_missing_out_argument_is_logged()
    {
        var log = new Recorder();
        _service.Invoke = (request, _, _) =>
            ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, [new("X", "1")]));
        var dispatcher = new ActionDispatcher(new(new FakeDevice { Services = [_service] }), () => BaseUrl, log);

        await Assert.ThrowsAsync<UpnpException>(async () => await dispatcher.HandleAsync("0",
            new(Type, "Mix", [new("A", "a"), new("B", "b")]), TestContext.Current.CancellationToken));

        Assert.Contains("Y", Assert.Single(log.Lines));
    }

    [Fact]
    public async Task A_call_waits_until_the_server_knows_its_address()
    {
        var ready = new TaskCompletionSource();
        var dispatcher = new ActionDispatcher(new(new FakeDevice { Services = [_service] }), () => BaseUrl,
            ready: ready.Task);

        var call = dispatcher.HandleAsync("0", new(Type, "Mix", [new("A", "a"), new("B", "b")]),
            TestContext.Current.CancellationToken).AsTask();
        Assert.False(call.IsCompleted);
        ready.SetResult();

        await call;
    }

    [Fact]
    public async Task Arguments_arrive_in_scpd_order_and_the_reply_is_in_scpd_order()
    {
        var response = await Call("Mix", arguments: [("B", "b"), ("Extra", "e"), ("A", "a")]);
        Assert.Equal(["A=a", "B=b"], _seen!.Arguments.Select(a => $"{a.Key}={a.Value}"));
        Assert.Equal((Type, "Mix"), (response.ServiceType, response.ActionName));
        Assert.Equal(["X=1", "Y=2"], response.Arguments.Select(a => $"{a.Key}={a.Value}"));
    }

    [Fact]
    public async Task Service_gets_the_base_url()
    {
        await Call("Mix", arguments: [("A", "a"), ("B", "b")]);
        Assert.Equal(BaseUrl, _seenBase);
    }

    [Theory]
    [InlineData("Unknown", Type, "0")]
    [InlineData("Mix", "urn:schemas-upnp-org:service:Other:1", "0")]
    [InlineData("Mix", Type, "1")]
    [InlineData("Mix", Type, "-1")]
    public async Task Unknown_service_type_or_action_is_401(string action, string type, string service) =>
        Assert.Equal(401, await Error(action, type, service));

    [Fact]
    public async Task Missing_argument_is_402() => Assert.Equal(402, await Error("Mix", arguments: ("A", "a")));

    [Fact]
    public async Task Missing_out_argument_is_501()
    {
        _service.Invoke = (request, _, _) => ValueTask.FromResult(new SoapResponse(Type, "Mix", [new("X", "1")]));
        Assert.Equal(501, await Error("Mix", arguments: [("A", "a"), ("B", "b")]));
    }

    [Fact]
    public async Task Upnp_error_is_passed_on()
    {
        _service.Invoke = (_, _, _) => throw new UpnpException(new(718), "Bad value");
        Assert.Equal(718, await Error("SetTarget", arguments: ("newTargetValue", "1")));
    }
}
