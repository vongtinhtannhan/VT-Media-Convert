using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class OutputSizeEstimatorTests
{
    private static AudioFileItem Item(double seconds) => new()
    {
        FilePath = "a.wav", Duration = TimeSpan.FromSeconds(seconds), SampleRate = 44100, Channels = 2, BitsPerSample = 16
    };

    private static ConversionPreset Audio(OutputAudioFormat format) => new()
    {
        TargetMediaType = MediaType.Audio, Format = format, Bitrate = "320k",
        Resampling = ResampleQuality.None, BitDepth = BitDepthOption.Original
    };

    [TestMethod]
    public void ConstantBitrateAudioIsBitrateTimesDuration() =>
        Assert.AreEqual(2_400_000L, OutputSizeEstimator.Estimate(Item(60), Audio(OutputAudioFormat.MP3)));

    [TestMethod]
    public void VariableBitrateMp3UsesTheTypicalRateOfItsQuality()
    {
        var preset = Audio(OutputAudioFormat.MP3);
        preset.UseVbr = true;
        preset.VbrQuality = 0; // about 245 kbps

        Assert.AreEqual(1_837_500L, OutputSizeEstimator.Estimate(Item(60), preset));
    }

    [TestMethod]
    public void WavIsExactPcmSizeAndFlacIsAboutSixtyPercentOfIt()
    {
        Assert.AreEqual(1_764_000L, OutputSizeEstimator.Estimate(Item(10), Audio(OutputAudioFormat.WAV)));
        Assert.AreEqual(1_058_400L, OutputSizeEstimator.Estimate(Item(10), Audio(OutputAudioFormat.FLAC)));
    }

    [TestMethod]
    public void WavFollowsThePresetSampleRateAndBitDepth()
    {
        var preset = Audio(OutputAudioFormat.WAV);
        preset.Resampling = ResampleQuality.HiRes_96k;
        preset.BitDepth = BitDepthOption.Bits_24;

        Assert.AreEqual(5_760_000L, OutputSizeEstimator.Estimate(Item(10), preset));
    }

    [TestMethod]
    public void TrimmedRowUsesTheLengthOfTheSegment()
    {
        var item = Item(60);
        item.SegmentStart = TimeSpan.FromSeconds(10);
        item.SegmentEnd = TimeSpan.FromSeconds(25);

        Assert.AreEqual(600_000L, OutputSizeEstimator.Estimate(item, Audio(OutputAudioFormat.MP3)));
    }

    [TestMethod]
    public void VideoWithAFixedBitrateAddsTheAudioTrack()
    {
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoBitrate = "8 Mbps (Full HD Gọn)", VideoAudioBitrate = "192k"
        };

        Assert.AreEqual(10_240_000L, OutputSizeEstimator.Estimate(Item(10), preset));
    }

    [TestMethod]
    public void VideoWithASizeLimitEstimatesThatLimit()
    {
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, UseTargetFileSize = true, TargetFileSizeMb = 25 };

        Assert.AreEqual(25_000_000L, OutputSizeEstimator.Estimate(Item(600), preset));
    }

    [TestMethod]
    public void UnpredictableOutputHasNoEstimate()
    {
        Assert.IsNull(OutputSizeEstimator.Estimate(Item(10), new ConversionPreset { TargetMediaType = MediaType.Video }));
        Assert.IsNull(OutputSizeEstimator.Estimate(Item(10), new ConversionPreset { IsStreamCopy = true }));
        Assert.IsNull(OutputSizeEstimator.Estimate(Item(0), Audio(OutputAudioFormat.MP3)));
    }

    [TestMethod]
    public async Task QueueShowsEstimatesThatFollowThePreset()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.CurrentSettings = Audio(OutputAudioFormat.MP3);
                var item = Item(60);
                item.FilePath = Path.Combine(temp.Path, "a.wav");
                vm.AudioFiles.Add(item);
                string first = item.OutputEstimateText;
                StringAssert.StartsWith(first, "≈ ");
                StringAssert.Contains(vm.OutputEstimateSummary, first);

                vm.CurrentSettings.Bitrate = "128k";
                Assert.AreNotEqual(first, item.OutputEstimateText);

                string common = item.OutputEstimateText;
                vm.ApplyPresetToSelected(Audio(OutputAudioFormat.WAV), item);
                Assert.AreNotEqual(common, item.OutputEstimateText);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
