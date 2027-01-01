using Upnp.Core;
using Upnp.Server;
using Xunit;

namespace Upnp.Server.Tests;

public class HardwareEncoderTests
{
    private static readonly ConversionSource Hevc = new(10, "hevc", "yuv420p10le", "ac3");

    [Theory]
    [InlineData("h264_qsv", "-global_quality")]
    [InlineData("h264_vaapi", "-vaapi_device")]
    public void Light_and_balanced_encode_on_the_graphics_unit(string encoder, string own)
    {
        foreach (var mode in new[] { ConversionMode.Light, ConversionMode.Balanced })
        {
            var arguments = FFmpegConverter.Arguments("f", Hevc, 0, mode: mode, encoder: encoder);
            Assert.Contains(encoder, arguments);
            Assert.Contains(own, arguments);
            Assert.DoesNotContain("libx264", arguments);
        }
    }

    [Fact]
    public void Software_encodes_small_streams_and_what_failed_before()
    {
        Assert.Contains("libx264",
            FFmpegConverter.Arguments("f", Hevc, 0, mode: ConversionMode.Small, encoder: "h264_qsv"));
        Assert.Contains("libx264", FFmpegConverter.Arguments("f", Hevc, 0, plain: true, encoder: "h264_vaapi"));
        Assert.DoesNotContain("-vaapi_device",
            FFmpegConverter.Arguments("f", Hevc, 0, plain: true, encoder: "h264_vaapi"));
    }

    [Theory]
    [InlineData(true, "h264_qsv")]
    [InlineData(false, null)]
    public async Task The_computer_is_asked_once(bool works, string? expected)
    {
        var folder = Directory.CreateTempSubdirectory();
        var file = Path.Combine(folder.FullName, "data", "encoder.txt");
        var asked = 0;
        Task<bool> Trial() { asked++; return Task.FromResult(works); }

        Assert.Equal(expected, await FFmpegConverter.ChooseEncoderAsync(file, "h264_qsv", Trial));
        Assert.Equal(expected, await FFmpegConverter.ChooseEncoderAsync(file, "h264_qsv", Trial));

        Assert.Equal(1, asked);
        folder.Delete(recursive: true);
    }

    // Whatever this computer has: the answer is kept, and it is the one in use.
    [Fact]
    public async Task The_installed_ffmpeg_is_tried()
    {
        if (FFmpegConverter.TryFind(null, out _) is not { } converter) { Assert.Skip("ffmpeg is not installed"); return; }
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory();
        var file = Path.Combine(folder.FullName, "encoder.txt");

        await converter.UseHardwareAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(converter.HardwareEncoder ?? "none", File.ReadAllText(file));
        folder.Delete(recursive: true);
    }

    // With the graphics unit's encoder taken for granted: where it does not run, x264 has to give the stream.
    [Fact]
    public async Task A_film_is_converted_even_if_the_kept_encoder_does_not_run()
    {
        var ct = TestContext.Current.CancellationToken;
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var candidate = OperatingSystem.IsWindows() ? "h264_qsv" : "h264_vaapi";
        var folder = Directory.CreateTempSubdirectory();
        var media = Directory.CreateDirectory(Path.Combine(folder.FullName, "media")).FullName;
        using (var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(converter!.Path,
            ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:duration=1", "-c:v", "mpeg4",
                Path.Combine(media, "a.avi")]))!)
            await make.WaitForExitAsync(ct);
        var kept = Path.Combine(folder.FullName, "encoder.txt");
        File.WriteAllText(kept, candidate);
        await converter.UseHardwareAsync(kept, ct);
        var library = new FolderLibrary(new() { Folders = { media } });
        await library.ScanAsync(ct);
        var web = new WebLibrary(library, new NoPages(), converter);
        var id = "folders";
        DidlObject entry;
        do
        {
            entry = (await library.GetChildrenAsync(id, 0, 10, [], ct)).Objects[0];
            id = entry.Id;
        } while (entry is DidlContainer);

        var content = await web.GetAsync("api/stream", new Dictionary<string, string> { ["id"] = entry.Id }, ct);
        var converted = new MemoryStream();
        await using (var stream = await content!.Open!(ct)) await stream!.CopyToAsync(converted, ct);

        Assert.True(converted.Length > 1000);
        web.Close();
        folder.Delete(recursive: true);
    }

    [Fact]
    public void Software_decoding_leaves_the_graphics_unit_out_of_reading_only()
    {
        ConversionSource source = new(10, "hevc", "yuv420p10le", "ac3");

        var arguments = FFmpegConverter.Arguments("f", source, 0, encoder: "h264_qsv", software: true);

        Assert.DoesNotContain("-hwaccel", arguments);
        Assert.Contains("h264_qsv", arguments);
    }

    [Fact]
    public async Task A_trial_that_did_not_end_or_a_strange_file_gives_software()
    {
        var folder = Directory.CreateTempSubdirectory();
        var file = Path.Combine(folder.FullName, "encoder.txt");

        Assert.Null(await FFmpegConverter.ChooseEncoderAsync(file, "h264_qsv",
            () => throw new OperationCanceledException()));
        Assert.False(File.Exists(file));

        File.WriteAllText(file, "-i /etc/passwd");
        Assert.Null(await FFmpegConverter.ChooseEncoderAsync(file, "h264_qsv", () => Task.FromResult(true)));
        folder.Delete(recursive: true);
    }
}
