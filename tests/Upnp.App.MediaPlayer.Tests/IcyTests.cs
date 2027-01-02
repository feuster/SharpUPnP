using System.Text;
using Upnp.App.MediaPlayer;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class IcyTests
{
    [Fact]
    public async Task The_blocks_between_the_sound_are_taken_out_and_read()
    {
        var sound = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        var sent = new List<byte>();
        sent.AddRange(sound[..10]);
        sent.AddRange(Block(Encoding.UTF8.GetBytes("StreamTitle='Guns N' Roses - Ünder';StreamUrl='x';")));
        sent.AddRange(sound[10..20]);
        sent.Add(0);
        sent.AddRange(sound[20..30]);
        sent.AddRange(Block(Encoding.Latin1.GetBytes("StreamTitle='Café';")));
        sent.AddRange(sound[30..]);
        var titles = new List<(string, long)>();
        var ct = TestContext.Current.CancellationToken;

        // In pieces of three, so that reads end everywhere.
        await using var stream = new IcyStream(new MemoryStream([.. sent]), 10, (t, at) => titles.Add((t, at)));
        var heard = new MemoryStream();
        var buffer = new byte[3];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) heard.Write(buffer, 0, read);

        Assert.Equal(sound, heard.ToArray());
        Assert.Equal([("Guns N' Roses - Ünder", 10L), ("Café", 30L)], titles);
    }

    [Theory]
    [InlineData("128", 16000)]
    [InlineData("128,128", 16000)]
    [InlineData("", 0)]
    [InlineData("fast", 0)]
    [InlineData(null, 0)]
    public void The_rate_is_the_first_one_named(string? header, int bytes) =>
        Assert.Equal(bytes, IcyStream.BytesPerSecond(header));

    private static byte[] Block(byte[] text)
    {
        var block = new byte[1 + (text.Length + 15) / 16 * 16];
        block[0] = (byte)((block.Length - 1) / 16);
        text.CopyTo(block, 1);
        return block;
    }
}
