using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public sealed class ProbeTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly MediaDetails Found = new(TimeSpan.FromSeconds(90), "1920x1080");
    private readonly MediaFolder _folder = new();

    public ProbeTests() => Directory.CreateDirectory(_folder.Outside);

    public void Dispose() => _folder.Dispose();

    // Nothing but the signature: the built-in readers find no details.
    private void Matroska() => _folder.File("a.mkv", [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0]);

    private async Task<DidlResource> Scan(IMediaProbe? probe)
    {
        var library = new FolderLibrary(new()
        {
            Folders = { _folder.Root },
            CacheFile = Path.Combine(_folder.Outside, "metadata.json"),
            Probe = probe,
        });
        await library.ScanAsync(Ct);
        var found = await library.SearchAsync("0", SearchCriteria.Parse("upnp:class derivedfrom \"object.item\""),
            0, 500, [], Ct);
        return Assert.IsType<DidlItem>(Assert.Single(found.Objects)).Resources[0];
    }

    [Fact]
    public async Task A_probe_fills_in_what_the_built_in_readers_miss()
    {
        Matroska();
        var resource = await Scan(new Fake(Found));
        Assert.Equal(Found.Duration, resource.Duration);
        Assert.Equal(Found.Resolution, resource.Resolution);
    }

    [Fact]
    public async Task What_the_built_in_readers_know_is_kept()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        var without = await Scan(null);
        File.Delete(Path.Combine(_folder.Outside, "metadata.json"));
        var probe = new Fake(Found);
        Assert.Equal(without.Duration, (await Scan(probe)).Duration);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task A_new_probe_makes_cached_files_be_read_again()
    {
        Matroska();
        Assert.Null((await Scan(null)).Duration);
        Assert.Equal(Found.Duration, (await Scan(new Fake(Found))).Duration);
        var same = new Fake(Found);
        await Scan(same);
        Assert.Equal(0, same.Calls);
        Assert.Null((await Scan(null)).Duration);
    }

    [Fact]
    public async Task A_probe_that_throws_costs_only_the_details()
    {
        Matroska();
        Assert.Null((await Scan(new Fake(null))).Duration);
    }

    private sealed class Fake(MediaDetails? details) : IMediaProbe
    {
        public int Calls { get; private set; }

        public string Identity => "fake 1";

        public MediaDetails? Probe(Stream content)
        {
            Calls++;
            return details ?? throw new InvalidOperationException("broken");
        }
    }
}
