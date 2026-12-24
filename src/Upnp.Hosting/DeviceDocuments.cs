using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>The descriptions of one device tree, built once.</summary>
internal sealed class DeviceDocuments : IDescriptionProvider, IMediaResourceProvider
{
    private readonly Dictionary<string, byte[]> _documents = new(StringComparer.Ordinal);
    private readonly List<IUpnpService> _services = [];
    private readonly List<DeviceIcon> _icons = [];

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

    /// <summary>The icons of the tree, below "icon/".</summary>
    ValueTask<MediaResource?> IMediaResourceProvider.GetAsync(string resourceId, CancellationToken ct)
    {
        MediaResource? icon = null;
        if (resourceId.EndsWith(".png", StringComparison.Ordinal)
            && int.TryParse(resourceId[..^4], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < _icons.Count)
            icon = new(new MemoryStream(_icons[index].Png.ToArray(), writable: false), "image/png");
        return ValueTask.FromResult(icon);
    }

    private IconDescription Describe(DeviceIcon icon)
    {
        _icons.Add(icon);
        return new("image/png", icon.Width, icon.Height, icon.Depth, Url($"icon/{_icons.Count - 1}.png"));
    }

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
        return new(device.Udn, device.DeviceType, device.FriendlyName, device.Manufacturer, device.ModelName,
            [.. device.Icons.Select(Describe)], services, [.. device.EmbeddedDevices.Select(Describe)]);
    }

    private Uri Url(string path) => new($"{BasePath}/{path}", UriKind.Relative);
}
