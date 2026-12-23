using Xunit;

namespace Upnp.Core.Tests;

public class ScpdTests
{
    public static TheoryData<string> AllSamples =>
    [
        .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples"), "scpd-*.xml",
            SearchOption.AllDirectories)
    ];

    [Fact]
    public void Reads_sample_actions_in_argument_order()
    {
        var scpd = ScpdSerializer.Read(Samples.Bytes("digitradio-renderer/scpd-RenderingControl.xml"));

        Assert.Equal(6, scpd.Actions.Count);
        Assert.Equal(7, scpd.StateVariables.Count);
        var setVolume = scpd.Actions.Single(a => a.Name == "SetVolume");
        Assert.Equal(["InstanceID", "Channel", "DesiredVolume"], setVolume.Arguments.Select(a => a.Name));
        Assert.Equal(ArgumentDirection.In, setVolume.Arguments[2].Direction);
        var volume = scpd.StateVariables.Single(v => v.Name == "Volume");
        Assert.Equal(new AllowedValueRange("0", "100", "1"), volume.Range);
        Assert.False(volume.SendEvents);
        var channel = scpd.StateVariables.Single(v => v.Name == "A_ARG_TYPE_Channel");
        Assert.Equal("Master", channel.DefaultValue);
        Assert.Equal(["Master"], channel.AllowedValues);
    }

    [Theory]
    [MemberData(nameof(AllSamples))]
    public void Round_trip_keeps_everything(string file)
    {
        var first = ScpdSerializer.Read(File.ReadAllBytes(file));
        var second = ScpdSerializer.Read(ScpdSerializer.Write(first));

        Assert.NotEmpty(first.Actions);
        Assert.Equivalent(first, second, strict: true);
    }

    [Fact]
    public void SendEvents_defaults_to_yes_when_absent()
    {
        var scpd = ScpdSerializer.Read(Samples.Utf8(
            "<scpd><serviceStateTable><stateVariable><name>a</name><dataType>string</dataType>" +
            "</stateVariable></serviceStateTable></scpd>"));

        Assert.True(scpd.StateVariables[0].SendEvents);
    }
}
