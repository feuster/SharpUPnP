using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>The descriptions of one device tree, built once.</summary>
internal sealed class DeviceDocuments : IDescriptionProvider
{
    private readonly Dictionary<string, byte[]> _documents = new(StringComparer.Ordinal);
    private readonly List<IUpnpService> _services = [];

    public DeviceDocuments(IUpnpDevice device)
    {
        Root = device;
        var udn = device.Udn.Value;
        if (udn.StartsWith("uuid:", StringComparison.Ordinal)) udn = udn["uuid:".Length..];
        BasePath = "/" + string.Concat(udn.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));

        var root = Describe(device);
        for (var key = 0; key < _services.Count; key++)
            _documents[$"scpd/{key}.xml"] = ScpdSerializer.Write(_services[key].Description);

        // CONFIGID follows the content, so hash the documents before writing it into one of them.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(DeviceDescriptionSerializer.Write(new(root)));
        foreach (var document in _documents.Values) hash.AppendData(document);
        var digest = hash.GetHashAndReset();
        ConfigId = digest[0] << 16 | digest[1] << 8 | digest[2];
        _documents["description.xml"] = DeviceDescriptionSerializer.Write(new(root, null, ConfigId));
    }

    public IUpnpDevice Root { get; }

    public string BasePath { get; }

    public int ConfigId { get; }

    /// <summary>All services of the tree; the index is the key in the URLs.</summary>
    public IReadOnlyList<IUpnpService> Services => _services;

    public bool TryGet(string path, out ReadOnlyMemory<byte> xml)
    {
        var found = _documents.TryGetValue(path, out var document);
        xml = document;
        return found;
    }

    bool IDescriptionProvider.TryGet(string path, IPAddress localAddress, out ReadOnlyMemory<byte> xml) =>
        TryGet(path, out xml);

    /// <summary>The service of a URL segment, or null.</summary>
    public IUpnpService? Find(string key, out int index) =>
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < _services.Count
            ? _services[index]
            : null;

    private DeviceInfo Describe(IUpnpDevice device)
    {
        var services = new List<ServiceReference>();
        foreach (var service in device.Services)
        {
            var key = _services.Count;
            _services.Add(service);
            services.Add(new(service.ServiceType, service.ServiceId,
                Url($"scpd/{key}.xml"), Url($"control/{key}"),
                service.Description.StateVariables.Any(v => v.SendEvents) ? Url($"event/{key}") : null));
        }
        return new(device.Udn, device.DeviceType, device.FriendlyName, device.Manufacturer, device.ModelName, [],
            services, [.. device.EmbeddedDevices.Select(Describe)]);
    }

    private Uri Url(string path) => new($"{BasePath}/{path}", UriKind.Relative);
}
