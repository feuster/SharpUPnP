using Xunit;

namespace Upnp.Server.Tests;

public sealed class ProbeTests
{
    [Theory]
    [InlineData("libpsl.so.5: cannot open shared object file: No such file or directory", "libpsl.so.5")]
    [InlineData("libmediainfo.so.0: cannot open shared object file: No such file or directory", null)]
    [InlineData("/lib/libmediainfo.so.0: cannot open shared object file\nlibpsl.so.5: cannot open shared object file", "libpsl.so.5")]
    public void A_missing_dependency_is_named_from_the_loaders_message(string message, string? missing)
    {
        Assert.Equal(missing, MediaInfoProbe.MissingDependency(message));
    }

    // Skipped unless the library is installed; on Windows put MediaInfo.dll into the test's output folder.
    private static MediaInfoProbe Library()
    {
        var probe = MediaInfoProbe.TryLoad();
        Assert.SkipWhen(probe is null, "MediaInfoLib is not installed");
        return probe!;
    }

    // Two seconds of silence: 8000 Hz, one channel, 8 bits.
    private static byte[] Wav()
    {
        var content = new MemoryStream();
        using var writer = new BinaryWriter(content);
        writer.Write("RIFF"u8);
        writer.Write(36 + 16000);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write("data"u8);
        writer.Write(16000);
        writer.Write(new byte[16000]);
        writer.Flush();
        return content.ToArray();
    }

    [Fact]
    public void A_missing_library_is_no_error() =>
        Assert.Null(MediaInfoProbe.TryLoad(Path.Combine(AppContext.BaseDirectory, "not-there")));

    // A library that is there but does not load, for want of one it needs, must say why.
    [Fact]
    public void A_library_that_does_not_load_gives_the_reason()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "no library");
            Assert.Null(MediaInfoProbe.TryLoad(out var problem, file));
            Assert.False(string.IsNullOrEmpty(problem));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Reads_the_duration()
    {
        var details = Library().Probe(new MemoryStream(Wav()));
        Assert.Equal(TimeSpan.FromSeconds(2), details?.Duration);
        Assert.Null(details?.Resolution);
    }

    [Fact]
    public void Reports_its_version() => Assert.Contains("MediaInfoLib", Library().Identity);

    [Fact]
    public void Content_of_no_format_has_no_details()
    {
        var details = Library().Probe(new MemoryStream(new byte[1000]));
        Assert.Equal(new MediaDetails(), details);
    }
}
