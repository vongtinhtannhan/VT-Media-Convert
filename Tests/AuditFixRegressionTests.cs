using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

/// <summary>Regression tests for the issues listed in ANALYSIS_REPORT_2026-11-23.md.</summary>
[TestClass]
public sealed class AuditFixRegressionTests
{
    private static string Option(List<string> args, string name)
    {
        int index = args.IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, index, $"Missing FFmpeg option {name}");
        return args[index + 1];
    }

    [TestMethod]
    public void Loudnorm_ResamplesAfterNormalization_ToChosenRate()
    {
        var item = new AudioFileItem { FilePath = "in.wav", SampleRate = 44100, BitsPerSample = 16 };
        var preset = new ConversionPreset { Format = OutputAudioFormat.FLAC, NormalizeLoudness = true, Resampling = ResampleQuality.CD_44k };

        string filters = Option(FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.flac", null), "-af");

        Assert.IsLessThan(filters.IndexOf("aresample=44100", StringComparison.Ordinal), filters.IndexOf("loudnorm=", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Loudnorm_OriginalRate_ResamplesBackToSourceAndKeeps16Bit()
    {
        var item = new AudioFileItem { FilePath = "in.wav", SampleRate = 44100, BitsPerSample = 16 };
        var preset = new ConversionPreset { Format = OutputAudioFormat.FLAC, NormalizeLoudness = true, Resampling = ResampleQuality.None };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.flac", null);

        StringAssert.Contains(Option(args, "-af"), "aresample=44100");
        Assert.AreEqual("s16", Option(args, "-sample_fmt"));
    }

    [TestMethod]
    public void Loudnorm_DsdSource_ResamplesToDecodedPcmRate()
    {
        var item = new AudioFileItem { FilePath = "in.dsf", SampleRate = 2_822_400 };
        Assert.AreEqual(352_800, FfmpegAudioConverterService.GetDecodedSourceSampleRate(item, isDsdInput: true));
    }

    [TestMethod]
    public void NoLoudnorm_OriginalRate_DoesNotResample()
    {
        var item = new AudioFileItem { FilePath = "in.wav", SampleRate = 44100, BitsPerSample = 16 };
        var preset = new ConversionPreset { Format = OutputAudioFormat.FLAC, Resampling = ResampleQuality.None, UseTpdfDither = false };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.flac", null);

        CollectionAssert.DoesNotContain(args, "-af");
    }

    private static MediaProbeResult ProbeWithSubtitles(params string[] codecs)
    {
        var probe = new MediaProbeResult();
        for (int i = 0; i < codecs.Length; i++)
            probe.SubtitleTracks.Add(new MediaSubtitleTrack { StreamIndex = i, Codec = codecs[i] });
        return probe;
    }

    [TestMethod]
    public void Mkv_AllSubtitles_ConvertsMovTextToSrtAndKeepsBitmap()
    {
        var item = new AudioFileItem { FilePath = "in.mp4" };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV,
            SubtitleHandling = SubtitleHandling.AllCompatible, UseGpuAcceleration = false
        };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mkv", null,
            subtitleSource: ProbeWithSubtitles("mov_text", "hdmv_pgs_subtitle"));

        CollectionAssert.Contains(args, "0:s:0");
        CollectionAssert.Contains(args, "0:s:1");
        Assert.AreEqual("copy", Option(args, "-c:s"));
        Assert.AreEqual("srt", Option(args, "-c:s:0"));
        CollectionAssert.DoesNotContain(args, "-c:s:1");
    }

    [TestMethod]
    public void Mp4_AllSubtitles_StillUsesMovTextAndSkipsBitmap()
    {
        var item = new AudioFileItem { FilePath = "in.mkv" };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MP4,
            SubtitleHandling = SubtitleHandling.AllCompatible, UseGpuAcceleration = false
        };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mp4", null,
            subtitleSource: ProbeWithSubtitles("subrip", "hdmv_pgs_subtitle"));

        CollectionAssert.Contains(args, "0:s:0");
        CollectionAssert.DoesNotContain(args, "0:s:1");
        Assert.AreEqual("mov_text", Option(args, "-c:s"));
    }

    [TestMethod]
    public void Nvenc_ConstantQuality_DisablesDefaultBitrateCap()
    {
        var item = new AudioFileItem { FilePath = "in.mkv" };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = true };
        var caps = new GpuHardwareCapabilities { HasHardwareEncoder = true, Brand = GpuBrand.Nvidia, H264Encoder = "h264_nvenc", HevcEncoder = "hevc_nvenc", Av1Encoder = "av1_nvenc" };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mp4", null, caps);

        Assert.AreEqual("h264_nvenc", Option(args, "-c:v"));
        Assert.AreEqual("0", Option(args, "-b:v"));
        Assert.AreEqual("vbr", Option(args, "-rc"));
    }

    [TestMethod]
    public void DiscRemux_ProbeOptionsPrecedeInput()
    {
        var disc = new DiscRipInfo { DiscLabel = "TEST", DiscType = DiscType.Bluray };
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            FfmpegInputPath = @"D:\BDMV\STREAM\00001.m2ts",
            StreamFiles = [@"D:\BDMV\STREAM\00001.m2ts", @"D:\BDMV\STREAM\00002.m2ts"]
        };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV };

        var args = new DiscRipService().BuildRipFfmpegArguments(disc, title, preset, @"C:\Out\t.mkv", DiscRipMode.RemuxLossless);

        Assert.IsLessThan(args.IndexOf("-i"), args.IndexOf("-analyzeduration"));
    }

    [TestMethod]
    public void ImageResize_ForcesSquarePixels()
    {
        var args = ImageConversionService.BuildArguments("in.png", "out.jpg", ImageOutputFormat.JPEG, ImageQuality.High, ImageResizePreset.Max1080);
        StringAssert.EndsWith(Option(args, "-vf"), ",setsar=1");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    [TestMethod]
    public async Task UpdateService_DownloadsVerifiedInstaller()
    {
        byte[] installer = Encoding.ASCII.GetBytes("fake installer " + Guid.NewGuid());
        string hash = Convert.ToHexString(SHA256.HashData(installer));
        string fileName = $"vtmc-test-{Guid.NewGuid():N}.exe";
        byte[] manifest = Encoding.UTF8.GetBytes(
            $$"""{"version":"9.0.0","artifacts":[{"type":"installer","file":"{{fileName}}","sha256":"{{hash}}"}]}""");
        using RSA key = RSA.Create(2048);
        byte[] signature = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        using var handler = new StubHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith(".sig", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Convert.ToBase64String(signature)) };
            if (path.EndsWith(".exe", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(installer) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) };
        });
        var service = new AppUpdateService(new HttpClient(handler), key.ExportSubjectPublicKeyInfoPem());

        var update = await service.CheckAndDownloadAsync("https://updates.example.test/release-manifest.json", new Version(1, 0, 20));
        try
        {
            Assert.IsNotNull(update);
            Assert.AreEqual("9.0.0", update.Version);
            CollectionAssert.AreEqual(installer, File.ReadAllBytes(update.InstallerPath));
        }
        finally
        {
            if (update is not null) File.Delete(update.InstallerPath);
        }
    }
}
