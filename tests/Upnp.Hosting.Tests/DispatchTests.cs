using Upnp.Core;
using Xunit;

namespace Upnp.Hosting.Tests;

public class DispatchTests
{
    private const string Type = "urn:schemas-upnp-org:service:SwitchPower:1";
    private static readonly Uri BaseUrl = new("http://127.0.0.1:1234/abc");
    private readonly FakeService _service = new();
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
