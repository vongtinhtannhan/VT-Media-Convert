using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public class AudioTargetSizeTests
{
    [TestMethod]
    public void CalculateTargetAudioKbps_FitsTargetSize()
    {
        // 10 MB over 10 minutes -> ~133 kbps total, minus ~2% container overhead.
        int kbps = FfmpegAudioConverterService.CalculateTargetAudioKbps(10, TimeSpan.FromMinutes(10), 32, 320);
        Assert.IsGreaterThanOrEqualTo(120, kbps);
        Assert.IsLessThanOrEqualTo(133, kbps);
    }

    [TestMethod]
    public void CalculateTargetAudioKbps_ClampsToLimits()
    {
        Assert.AreEqual(320, FfmpegAudioConverterService.CalculateTargetAudioKbps(500, TimeSpan.FromMinutes(1), 32, 320));
        Assert.AreEqual(32, FfmpegAudioConverterService.CalculateTargetAudioKbps(1, TimeSpan.FromHours(2), 32, 320));
    }

    [TestMethod]
    public void CalculateTargetAudioKbps_UnknownDuration_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            FfmpegAudioConverterService.CalculateTargetAudioKbps(10, TimeSpan.Zero, 32, 320));
    }

    [TestMethod]
    public void Mp3_WithTargetSize_UsesComputedBitrate()
    {
        var item = new AudioFileItem { FilePath = @"C:\Music\long.wav", Duration = TimeSpan.FromMinutes(10) };
        var preset = new ConversionPreset { Format = OutputAudioFormat.MP3, Bitrate = "320k", UseTargetFileSize = true, TargetFileSizeMb = 10 };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\long.mp3", null);

        int i = args.IndexOf("-b:a");
        Assert.IsGreaterThan(-1, i);
        Assert.AreNotEqual("320k", args[i + 1]);
        int value = int.Parse(args[i + 1].TrimEnd('k'));
        Assert.IsLessThanOrEqualTo(133, value);
    }

    [TestMethod]
    public void Mp3_WithoutTargetSize_KeepsPresetBitrate()
    {
        var item = new AudioFileItem { FilePath = @"C:\Music\long.wav", Duration = TimeSpan.FromMinutes(10) };
        var preset = new ConversionPreset { Format = OutputAudioFormat.MP3, Bitrate = "256k" };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\long.mp3", null);

        Assert.AreEqual("256k", args[args.IndexOf("-b:a") + 1]);
    }
}
