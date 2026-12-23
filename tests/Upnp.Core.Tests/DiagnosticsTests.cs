using Xunit;

namespace Upnp.Core.Tests;

// The last error is process-wide, so nothing else may run beside these tests.
[CollectionDefinition("diagnostics", DisableParallelization = true)]
public sealed class DiagnosticsCollection;

[Collection("diagnostics")]
public class DiagnosticsTests
{
    private static List<UpnpError> Capture(Action action)
    {
        var errors = new List<UpnpError>();
        void Handler(object? sender, UpnpError error) => errors.Add(error);
        UpnpDiagnostics.ErrorOccurred += Handler;
        try { action(); }
        finally { UpnpDiagnostics.ErrorOccurred -= Handler; }
        return errors;
    }

    [Fact]
    public void Thrown_error_is_kept_and_raised()
    {
        Exception? thrown = null;
        var errors = Capture(() => thrown = Record.Exception(() => DidlLiteSerializer.Read("<x")));

        Assert.Same(thrown, Assert.Single(errors).Exception);
        Assert.Same(thrown, UpnpDiagnostics.LastError!.Exception);
    }

    [Fact]
    public void Soap_fault_is_reported()
    {
        var fault = SoapSerializer.WriteFault(new UpnpException(UpnpErrorCode.ActionFailed, "boom"));

        var errors = Capture(() => Record.Exception(() => SoapSerializer.ReadResponse(fault)));

        Assert.Equal("boom", Assert.IsType<UpnpException>(Assert.Single(errors).Exception).Message);
    }

    [Theory]
    [InlineData("<item id='1' parentID='0'><class>c</class></item>")]
    [InlineData("<item id='1' parentID='0'><title>t</title><class>c</class><res>x</res></item>")]
    public void Skipped_didl_content_is_reported(string item) =>
        Assert.Single(Capture(() => DidlLiteSerializer.Read($"<DIDL-Lite>{item}</DIDL-Lite>")));

    [Fact]
    public void Skipped_service_and_icon_are_reported()
    {
        var errors = Capture(() => DeviceDescriptionSerializer.Read(Samples.Utf8(
            "<root><device><deviceType>t</deviceType><friendlyName>f</friendlyName><UDN>uuid:1</UDN>" +
            "<iconList><icon/></iconList><serviceList><service/></serviceList></device></root>")));

        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Failing_handler_does_not_change_the_outcome()
    {
        static void Handler(object? sender, UpnpError error) => throw new InvalidOperationException();
        UpnpDiagnostics.ErrorOccurred += Handler;
        try
        {
            Assert.Empty(DidlLiteSerializer.Read("<DIDL-Lite><item/></DIDL-Lite>"));
        }
        finally { UpnpDiagnostics.ErrorOccurred -= Handler; }
    }
}
