using System.IO;
using System.Text;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

/// <summary>Regressions from docs/PHAN_TICH_TOAN_BO_UNG_DUNG_2026-12-23.md, group 2: files other programs can open.</summary>
[TestClass]
public class ReviewDecember23OutputTests
{
    // --- B4: H.264 for every device, and one unusual file does not switch the GPU off ---

    [TestMethod]
    [DataRow("yuv420p10le", "yuv420p")]
    [DataRow("yuv444p", "yuv420p")]
    [DataRow("yuvj420p", "yuvj420p")] // full range (phones) stays full range
    public async Task H264OutputIsAlwaysEightBit420(string sourceFormat, string expected)
    {
        using var folder = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await CreateVideoAsync(folder.Path, "in.mkv", sourceFormat));

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, VideoTestFiles.Preset(), folder.Path, default), item.ErrorMessage);

        Assert.AreEqual(expected, (await VideoTestFiles.ProbeAsync(item.OutputFilePath!)).PixelFormat);
    }

    [TestMethod]
    public async Task HevcOutputKeepsTenBit()
    {
        using var folder = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await CreateVideoAsync(folder.Path, "in.mkv", "yuv420p10le"));
        var preset = VideoTestFiles.Preset();
        preset.VideoCodec = OutputVideoCodec.HEVC_H265;

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, preset, folder.Path, default), item.ErrorMessage);

        Assert.AreEqual("yuv420p10le", (await VideoTestFiles.ProbeAsync(item.OutputFilePath!)).PixelFormat);
    }

    [TestMethod]
    [DataRow("yuv420p10le", true)]
    [DataRow("yuv444p", true)]
    [DataRow("yuv420p", false)]
    public async Task OnlyAnOrdinaryVideoCanSwitchTheGpuOff(string sourceFormat, bool gpuStaysOn)
    {
        using var folder = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await CreateVideoAsync(folder.Path, "in.mkv", sourceFormat));
        var preset = VideoTestFiles.Preset();
        preset.VideoCodec = OutputVideoCodec.HEVC_H265;
        preset.UseGpuAcceleration = true;
        var converter = new FfmpegAudioConverterService
        {
            // FFmpeg has no encoder of this name, so the hardware attempt always fails.
            GpuCapabilities = new GpuHardwareCapabilities { HasHardwareEncoder = true, Brand = GpuBrand.Nvidia, HevcEncoder = "hevc_nvenc_unavailable" }
        };

        Assert.IsTrue(await converter.ConvertAsync(item, preset, folder.Path, default), item.ErrorMessage);

        Assert.AreEqual(gpuStaysOn, converter.GpuCapabilities!.HasHardwareEncoder);
    }

    // --- B5: reading media without ffprobe ---

    [TestMethod]
    public async Task ProbingWithoutFfprobeAgreesWithFfprobe()
    {
        using var folder = new TestHost.TempDirectory();
        string plain = await VideoTestFiles.CreateAsync(folder.Path, "plain.mp4", 1);
        string tenBit = await CreateVideoAsync(folder.Path, "10bit.mp4", "yuv420p10le");
        string phone = await RotateAsync(plain, Path.Combine(folder.Path, "phone.mp4"));

        foreach (string path in new[] { plain, tenBit, phone })
        {
            var expected = (await FfprobeService.ProbeAsync(path))!;
            var actual = (await FfprobeService.ProbeWithFfmpegAsync(path, null, default))!;

            Assert.HasCount(expected.AudioTracks.Count, actual.AudioTracks, path);
            Assert.AreEqual(expected.PixelFormat, actual.PixelFormat, path);
            Assert.AreEqual(expected.VideoProfile, actual.VideoProfile, path);
            Assert.AreEqual(expected.Rotation, actual.Rotation, path);
            Assert.AreEqual(expected.Fps, actual.Fps, 0.01, path);
            Assert.AreEqual((expected.Width, expected.Height), (actual.Width, actual.Height), path);
        }
    }

    [TestMethod]
    public async Task WithoutFfprobeOnlyMatchingVideosAreJoinedAsTheyAre()
    {
        using var folder = new TestHost.TempDirectory();
        string plain = await VideoTestFiles.CreateAsync(folder.Path, "plain.mp4", 1);
        string same = await VideoTestFiles.CreateAsync(folder.Path, "same.mp4", 1, colour: "red");
        string faster = Path.Combine(folder.Path, "50fps.mp4");
        await TestHost.RunFfmpegAsync(["-i", plain, "-r", "50", "-c:v", "libx264", "-c:a", "copy", "-y", faster]);
        string phone = await RotateAsync(plain, Path.Combine(folder.Path, "phone.mp4"));

        async Task<bool> CanJoinAsync(string other) => VideoEditService.CanConcatWithoutEncoding(
            [(await FfprobeService.ProbeWithFfmpegAsync(plain, null, default))!, (await FfprobeService.ProbeWithFfmpegAsync(other, null, default))!]);

        Assert.IsTrue(await CanJoinAsync(same));
        Assert.IsFalse(await CanJoinAsync(faster));
        Assert.IsFalse(await CanJoinAsync(phone));
    }

    [TestMethod]
    public void VideosOfUnknownFormatAreNotJoinedAsTheyAre()
    {
        MediaProbeResult Unknown() => new() { HasVideo = true, VideoCodec = "h264", Width = 160, Height = 96 };

        Assert.IsFalse(VideoEditService.CanConcatWithoutEncoding([Unknown(), Unknown()]));
    }

    // --- B6: transparent pictures ---

    [TestMethod]
    [DataRow(ImageOutputFormat.JPEG, false)]
    [DataRow(ImageOutputFormat.JPEG, true)]
    [DataRow(ImageOutputFormat.BMP, false)]
    public async Task TransparentAreasTurnWhiteWhenTheFormatHasNoTransparency(ImageOutputFormat format, bool withWatermark)
    {
        using var folder = new TestHost.TempDirectory();
        var edits = withWatermark
            ? ImageEditOptions.None with { WatermarkPath = await ImageTestFiles.CreateAsync(folder.Path, "mark.png", 8, 8, "red") }
            : null;

        var item = await ConvertImageAsync(folder.Path, await CreateHalfTransparentAsync(folder.Path), format, edits);

        var (r, g, b) = ImageTestFiles.Pixel(item.OutputFilePath!, 48, 8);
        Assert.IsTrue(r > 245 && g > 245 && b > 245, $"Transparent area became {r},{g},{b}.");
        Assert.IsTrue(ImageTestFiles.Pixel(item.OutputFilePath!, 10, 24).B > 200, "The visible half changed.");
        Assert.IsTrue(item.OutputDiscardedContent, "The original still holds the transparency.");
    }

    [TestMethod]
    public async Task AvifKeepsTransparency()
    {
        using var folder = new TestHost.TempDirectory();

        var item = await ConvertImageAsync(folder.Path, await CreateHalfTransparentAsync(folder.Path), ImageOutputFormat.AVIF, null);

        // AVIF stores transparency as a second, grey picture.
        string alpha = Path.Combine(folder.Path, "alpha.png");
        await TestHost.RunFfmpegAsync(["-i", item.OutputFilePath!, "-map", "0:v:1", "-frames:v", "1", "-update", "1", "-y", alpha]);
        Assert.IsTrue(ImageTestFiles.Pixel(alpha, 10, 24).R > 250);
        Assert.IsTrue(ImageTestFiles.Pixel(alpha, 48, 24).R < 5);
        Assert.IsFalse(item.OutputDiscardedContent);
    }

    [TestMethod]
    [DataRow(ImageOutputFormat.JPEG)]
    [DataRow(ImageOutputFormat.AVIF)]
    public async Task AnOpaquePictureWithAnAlphaChannelLosesNothing(ImageOutputFormat format)
    {
        using var folder = new TestHost.TempDirectory();
        string source = Path.Combine(folder.Path, "opaque.png");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=blue:s=64x48:d=1,format=rgba", "-frames:v", "1", "-update", "1", "-y", source]);

        Assert.IsFalse((await ConvertImageAsync(folder.Path, source, format, null)).OutputDiscardedContent);
    }

    // --- B7: tags and index position other players need ---

    [TestMethod]
    [DataRow(OutputVideoCodec.HEVC_H265)]
    [DataRow(OutputVideoCodec.Copy)]
    public async Task HevcInMp4IsTaggedForApplePlayers(OutputVideoCodec codec)
    {
        using var folder = new TestHost.TempDirectory();
        string source = Path.Combine(folder.Path, "in.mkv");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=blue:s=160x96:r=25:d=1", "-c:v", "libx265", "-x265-params", "log-level=error", "-y", source]);
        var item = await VideoTestFiles.ItemAsync(source);
        var preset = VideoTestFiles.Preset();
        preset.VideoCodec = codec;

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, preset, folder.Path, default), item.ErrorMessage);

        string bytes = Encoding.Latin1.GetString(File.ReadAllBytes(item.OutputFilePath!));
        StringAssert.Contains(bytes, "hvc1");
        Assert.IsFalse(bytes.Contains("hev1"));
    }

    [TestMethod]
    public async Task Mp4IndexComesBeforeTheMedia()
    {
        using var folder = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(folder.Path, "in.mp4", 2);
        var item = await VideoTestFiles.ItemAsync(source);

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, VideoTestFiles.Preset(), folder.Path, default), item.ErrorMessage);
        string trimmed = await new VideoEditService().MergeAsync([source, source], VideoTestFiles.Preset(), folder.Path, null, default);

        foreach (string path in new[] { item.OutputFilePath!, trimmed })
        {
            string bytes = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            Assert.IsLessThan(bytes.IndexOf("mdat", StringComparison.Ordinal), bytes.IndexOf("moov", StringComparison.Ordinal), path);
        }
    }

    [TestMethod]
    [DataRow(DiscRipMode.RemuxLossless, "hevc", "-tag:v")]
    [DataRow(DiscRipMode.Transcode, "hevc", "-pix_fmt")]
    public void DiscRipsToMp4UseTheSameCompatibilityOptions(DiscRipMode mode, string sourceCodec, string option)
    {
        var title = new DiscTitleItem { VideoCodec = sourceCodec, FfmpegInputPath = "in.m2ts" };

        var args = new DiscRipService().BuildRipFfmpegArguments(new DiscRipInfo(), title, VideoTestFiles.Preset(), "out.mp4", mode);

        CollectionAssert.Contains(args, option);
        CollectionAssert.Contains(args, "+faststart");
    }

    // --- B10: CUE sheets written by older programs ---

    [TestMethod]
    [DataRow(1252, "Café Beyoncé")]
    [DataRow(932, "宇多田ヒカル")]
    public void CueInALegacyEncodingFindsItsAudio(int codePage, string name)
    {
        using var folder = new TestHost.TempDirectory();
        string audio = Path.Combine(folder.Path, name + ".wav");
        File.WriteAllBytes(audio, []);

        var cue = ParseCue(folder.Path, name, CodePagesEncodingProvider.Instance.GetEncoding(codePage)!);

        Assert.AreEqual(name, cue.AlbumTitle);
        Assert.AreEqual(audio, cue.Tracks[0].AudioFilePath);
    }

    [TestMethod]
    [DataRow("utf-8")]
    [DataRow("utf-16")]
    public void CueInUnicodeStillReadsCorrectly(string encoding)
    {
        using var folder = new TestHost.TempDirectory();

        Assert.AreEqual("Tiếng Việt", ParseCue(folder.Path, "Tiếng Việt", Encoding.GetEncoding(encoding)).AlbumTitle);
    }

    [TestMethod]
    public void CueTimesPastNinetyNineMinutesAreRead()
    {
        using var folder = new TestHost.TempDirectory();

        var cue = ParseCue(folder.Path, "Long", Encoding.UTF8);

        Assert.AreEqual(new TimeSpan(1, 40, 10), cue.Tracks[1].StartTime);
        Assert.AreEqual(cue.Tracks[1].StartTime, cue.Tracks[0].EndTime);
    }

    [TestMethod]
    [DataRow("FILE \"My Favourite Song.mp3\" MP3", "My Favourite Song.mp3")]
    [DataRow("FILE 'My Favourite Song.mp3' MP3", "My Favourite Song.mp3")]
    [DataRow("FILE My Favourite Song.mp3 MP3", "My Favourite Song.mp3")]
    [DataRow("FILE \"Song.wav\"", "Song.wav")]
    public void CueAudioNamesMayContainSpaces(string line, string expected)
    {
        using var folder = new TestHost.TempDirectory();
        string path = Path.Combine(folder.Path, "album.cue");
        File.WriteAllText(path, line + "\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n");

        Assert.AreEqual(Path.Combine(folder.Path, expected), CueSheetParser.Parse(path)!.Tracks[0].AudioFilePath);
    }

    private static CueSheet ParseCue(string folder, string name, Encoding encoding)
    {
        string path = Path.Combine(folder, "album.cue");
        File.WriteAllText(path, $"""
            TITLE "{name}"
            FILE "{name}.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 100:10:00
            """, encoding);
        return CueSheetParser.Parse(path)!;
    }

    // --- B11: WAV files that may pass 4 GB ---

    [TestMethod]
    [DataRow(1, 44100, 2, false)]     // an ordinary song keeps the plain header old devices expect
    [DataRow(80, 44100, 2, false)]    // a whole CD
    [DataRow(120, 192000, 6, true)]
    [DataRow(0, 44100, 2, true)]      // unknown length
    public void OnlyWavFilesThatMayPassFourGigabytesUseTheLargeHeader(int minutes, int sampleRate, int channels, bool large)
    {
        var item = new AudioFileItem
        {
            FilePath = "in.flac", Duration = TimeSpan.FromMinutes(minutes), SampleRate = sampleRate, Channels = channels, BitsPerSample = 24
        };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, new ConversionPreset { Format = OutputAudioFormat.WAV, Resampling = ResampleQuality.None },
            "out.wav", null);

        Assert.AreEqual(large, args.Contains("-rf64"));
    }

    private static async Task<string> CreateVideoAsync(string directory, string name, string pixelFormat)
    {
        string path = Path.Combine(directory, name);
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc2=s=160x96:r=25:d=1", "-c:v", "libx264", "-pix_fmt", pixelFormat, "-y", path]);
        return path;
    }

    private static async Task<string> RotateAsync(string source, string output)
    {
        await TestHost.RunFfmpegAsync(["-display_rotation", "90", "-i", source, "-c", "copy", "-y", output]);
        return output;
    }

    /// <summary>64x48: the left half is blue, the right half is transparent with black underneath.</summary>
    private static async Task<string> CreateHalfTransparentAsync(string directory)
    {
        string path = Path.Combine(directory, "logo.png");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=blue:s=32x48:d=1,format=rgba,pad=64:48:0:0:black@0",
            "-frames:v", "1", "-update", "1", "-y", path]);
        return path;
    }

    private static async Task<ImageFileItem> ConvertImageAsync(string folder, string source, ImageOutputFormat format, ImageEditOptions? edits)
    {
        var item = new ImageFileItem { FilePath = source, FileName = Path.GetFileName(source) };
        Assert.IsTrue(await new ImageConversionService().ConvertAsync(item, format, ImageQuality.Maximum,
            ImageResizePreset.Original, Path.Combine(folder, "out"), default, edits: edits), item.ErrorMessage);
        return item;
    }
}
