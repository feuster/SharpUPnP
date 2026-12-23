using Upnp.Core;
using Xunit;

namespace Upnp.Hosting.Tests;

public class DocumentTests
{
    private static readonly FakeDevice Tree = new()
    {
        EmbeddedDevices = [new FakeDevice { Udn = new("uuid:child"), FriendlyName = "Child" }],
    };

    private static DeviceDescription Description(DeviceDocuments documents)
    {
        Assert.True(documents.TryGet("description.xml", out var xml));
        return DeviceDescriptionSerializer.Read(xml);
    }

    [Fact]
    public void Description_lists_the_whole_device_tree()
    {
        var description = Description(new(Tree));
        Assert.Equal("Lamp", description.Device.FriendlyName);
        Assert.Equal("Child", Assert.Single(description.Device.EmbeddedDevices).FriendlyName);
    }

    [Fact]
    public void Service_urls_are_distinct_for_repeated_service_ids()
    {
        var documents = new DeviceDocuments(Tree);
        var device = Description(documents).Device;
        var services = device.Services.Concat(device.EmbeddedDevices[0].Services).ToList();
        var path = documents.BasePath;
        Assert.Equal([$"{path}/control/0", $"{path}/control/1"], services.Select(s => s.ControlUrl.OriginalString));
        Assert.Equal([$"{path}/event/0", $"{path}/event/1"], services.Select(s => s.EventSubUrl!.OriginalString));
        Assert.Equal([$"{path}/scpd/0.xml", $"{path}/scpd/1.xml"], services.Select(s => s.ScpdUrl.OriginalString));
        Assert.StartsWith("/", path);
        Assert.DoesNotContain(':', path);
        Assert.Equal(2, documents.Services.Count);
    }

    [Fact]
    public void Scpd_matches_the_service_description()
    {
        var documents = new DeviceDocuments(Tree);
        Assert.True(documents.TryGet("scpd/0.xml", out var xml));
        Assert.Equal(["SetTarget", "Mix"], ScpdSerializer.Read(xml).Actions.Select(a => a.Name));
        Assert.False(documents.TryGet("scpd/2.xml", out _));
        Assert.False(documents.TryGet("scpd/x.xml", out _));
    }

    [Fact]
    public void Config_id_is_stable_and_follows_the_content()
    {
        var documents = new DeviceDocuments(Tree);
        Assert.InRange(documents.ConfigId, 0, 16777215);
        Assert.Equal(documents.ConfigId, new DeviceDocuments(Tree).ConfigId);
        Assert.NotEqual(documents.ConfigId, new DeviceDocuments(new FakeDevice()).ConfigId);
        Assert.Equal(documents.ConfigId, Description(documents).ConfigId);
    }

    [Fact]
    public void Udn_is_created_once_and_read_again()
    {
        var directory = Directory.CreateTempSubdirectory("udn").FullName;
        try
        {
            var first = DeviceIdentity.LoadOrCreate("server", directory);
            Assert.True(Guid.TryParse(first.Value["uuid:".Length..], out _));
            Assert.Equal(first, DeviceIdentity.LoadOrCreate("server", directory));
            Assert.NotEqual(first, DeviceIdentity.LoadOrCreate("renderer", directory));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Invalid_udn_file_is_replaced()
    {
        var directory = Directory.CreateTempSubdirectory("udn").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "server.udn"), "broken");
            var udn = DeviceIdentity.LoadOrCreate("server", directory);
            Assert.StartsWith("uuid:", udn.Value);
            Assert.Equal(udn, DeviceIdentity.LoadOrCreate("server", directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void Name_with_path_characters_is_refused(string name) =>
        Assert.Throws<ArgumentException>(() => DeviceIdentity.LoadOrCreate(name, Path.GetTempPath()));
}
