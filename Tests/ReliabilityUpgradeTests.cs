using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ReliabilityUpgradeTests
{
    [TestMethod]
    public void QuoteCommandArgument_DoublesTrailingBackslashesAndEscapesQuotes()
    {
        Assert.AreEqual(@"""D:\Out\\""", MainViewModel.QuoteCommandArgument(@"D:\Out\"));
        Assert.AreEqual(@"""a\""b""", MainViewModel.QuoteCommandArgument("a\"b"));
        Assert.AreEqual(@"""C:\a b""", MainViewModel.QuoteCommandArgument(@"C:\a b"));
    }

    [TestMethod]
    public void FfmpegInputProbe_RecognizesSubtitleTrackMetadataAndOrdinals()
    {
        const string stderr = """
            Input #0, mpeg, from 'disc.iso':
              Duration: 01:00:00.00, start: 0.000000, bitrate: 9000 kb/s
              Stream #0:0: Video: mpeg2video, 720x480
              Stream #0:1(eng): Audio: ac3, 48000 Hz, 5.1, 448 kb/s (default)
              Stream #0:2(fra): Subtitle: dvd_subtitle
              Stream #0:3(eng): Subtitle: dvd_subtitle (forced)
            """;

        var probe = FfprobeService.ParseFfmpegInputInfo(stderr);

        Assert.IsNotNull(probe);
        Assert.HasCount(2, probe.SubtitleTracks);
        Assert.AreEqual(0, probe.SubtitleTracks[0].StreamIndex);
        Assert.AreEqual(2, probe.SubtitleTracks[0].GlobalStreamIndex);
        Assert.AreEqual("fra", probe.SubtitleTracks[0].Language);
        Assert.AreEqual("dvd_subtitle", probe.SubtitleTracks[0].Codec);
        Assert.IsTrue(probe.SubtitleTracks[1].IsForced);
    }

    [TestMethod]
    public void DiscSubtitleTracks_AreSelectableAndDefaultIsPreferred()
    {
        var probe = FfprobeService.ParseFfmpegInputInfo("""
            Stream #0:0: Video: mpeg2video, 720x480
            Stream #0:1(eng): Subtitle: dvd_subtitle
            Stream #0:2(jpn): Subtitle: dvd_subtitle (default)
            """)!;
        var title = new DiscTitleItem();

        DiscRipService.PopulateSubtitleTracks(title, probe, "DVD");

        Assert.HasCount(2, title.SubtitleTracks);
        Assert.AreSame(title.SubtitleTracks[1], title.SelectedSubtitleTrack);
        Assert.AreEqual("jpn", title.SelectedSubtitleTrack!.Language);
        Assert.IsTrue(title.SelectedSubtitleTrack.IsDefault);
    }

    [TestMethod]
    public void DiscRipArguments_MapOnlyTheSelectedSubtitle()
    {
        var service = new DiscRipService();
        var disc = new DiscRipInfo { DiscLabel = "Test DVD" };
        var title = new DiscTitleItem
        {
            FfmpegInputPath = "C:\\disc\\VIDEO_TS",
            SelectedSubtitleTrack = new DiscSubtitleTrack { StreamIndex = 1, Language = "eng", Format = "dvd_subtitle" }
        };

        var arguments = service.BuildRipFfmpegArguments(disc, title, new ConversionPreset(), "C:\\out\\test.mkv", DiscRipMode.RemuxLossless);

        CollectionAssert.Contains(arguments, "0:s:1?");
        Assert.AreEqual(-1, arguments.IndexOf("0:s?"));
    }

    [TestMethod]
    public void DiscRipArguments_UseMovCompatibleCodecForTextSubtitles()
    {
        var service = new DiscRipService();
        var title = new DiscTitleItem
        {
            FfmpegInputPath = "C:\\disc\\VIDEO_TS",
            SelectedSubtitleTrack = new DiscSubtitleTrack { StreamIndex = 0, Language = "eng", Format = "subrip" }
        };

        var arguments = service.BuildRipFfmpegArguments(new DiscRipInfo(), title, new ConversionPreset(), "C:\\out\\test.mov", DiscRipMode.RemuxLossless);

        CollectionAssert.Contains(arguments, "mov_text");
        CollectionAssert.Contains(arguments, "C:\\out\\test.mov");
    }

    [TestMethod]
    public void DiscRipArguments_RejectBitmapSubtitlesInMp4AndMov()
    {
        var service = new DiscRipService();
        var title = new DiscTitleItem
        {
            FfmpegInputPath = "C:\\disc\\VIDEO_TS",
            SelectedSubtitleTrack = new DiscSubtitleTrack { StreamIndex = 0, Language = "eng", Format = "dvd_subtitle" }
        };

        Assert.Throws<InvalidOperationException>(() => service.BuildRipFfmpegArguments(
            new DiscRipInfo(), title, new ConversionPreset(), "C:\\out\\test.mp4", DiscRipMode.RemuxLossless));
        Assert.Throws<InvalidOperationException>(() => service.BuildRipFfmpegArguments(
            new DiscRipInfo(), title, new ConversionPreset(), "C:\\out\\test.mov", DiscRipMode.Transcode));
    }

    [TestMethod]
    public void VideoPresetExtension_FollowsSelectedContainerForDiscOutput()
    {
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video };

        preset.VideoContainer = VideoContainer.MP4;
        Assert.AreEqual(".mp4", preset.Extension);
        preset.VideoContainer = VideoContainer.MKV;
        Assert.AreEqual(".mkv", preset.Extension);
        preset.VideoContainer = VideoContainer.MOV;
        Assert.AreEqual(".mov", preset.Extension);
    }

    [TestMethod]
    public void VideoDecodeVerification_DecodesEntireVideoAndOptionalAudio()
    {
        var arguments = FfmpegAudioConverterService.BuildOutputDecodeVerificationArguments("C:\\out\\video.mp4", MediaType.Video);

        CollectionAssert.Contains(arguments, "-xerror");
        CollectionAssert.Contains(arguments, "0:v:0");
        CollectionAssert.Contains(arguments, "0:a:0?");
        CollectionAssert.Contains(arguments, "-f");
        CollectionAssert.DoesNotContain(arguments, "-t");
        CollectionAssert.Contains(arguments, "C:\\out\\video.mp4");
    }

    [TestMethod]
    public void AudioDecodeVerification_RequiresAudioStreamAndUsesBoundedDurationTimeout()
    {
        var arguments = FfmpegAudioConverterService.BuildOutputDecodeVerificationArguments("C:\\out\\audio.flac", MediaType.Audio);

        CollectionAssert.Contains(arguments, "0:a:0");
        CollectionAssert.DoesNotContain(arguments, "0:v:0");
        Assert.AreEqual(TimeSpan.FromMinutes(2), FfmpegAudioConverterService.GetDecodeValidationTimeout(TimeSpan.Zero));
        Assert.AreEqual(TimeSpan.FromHours(12), FfmpegAudioConverterService.GetDecodeValidationTimeout(TimeSpan.FromDays(2)));
    }

    [TestMethod]
    public void WatchFolderOutputOverride_RemainsAuthoritativeWhenPreservingStructure()
    {
        var item = new AudioFileItem
        {
            FilePath = "C:\\Media\\Artist\\Album\\song.wav",
            OutputDirectoryOverride = "D:\\WatchOutput"
        };

        string target = MainViewModel.ResolveOutputDirectory(item, "C:\\GlobalOutput", false, true);

        Assert.AreEqual(Path.Combine("D:\\WatchOutput", "Album"), target);
    }

    [TestMethod]
    public void SaveInSourceFolder_UsesOriginalMediaOrDiscLocation()
    {
        using var temp = new TemporaryDirectory();
        string mediaDirectory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string sharedOutput = Path.Combine(temp.Path, "shared");
        var item = new AudioFileItem
        {
            FilePath = Path.Combine(temp.Path, "working.ffconcat"),
            SourceFilePath = Path.Combine(mediaDirectory, "album.wav"),
            OutputDirectoryOverride = Path.Combine(temp.Path, "watch-output")
        };

        Assert.AreEqual(mediaDirectory, MainViewModel.ResolveOutputDirectory(item, sharedOutput, true, true));
        Assert.AreEqual(item.OutputDirectoryOverride, MainViewModel.ResolveOutputDirectory(item, sharedOutput, false, false));

        item.DiscSourcePath = Path.Combine(mediaDirectory, "disc.iso");
        Assert.AreEqual(mediaDirectory, MainViewModel.ResolveOutputDirectory(item, sharedOutput, true, false));
        item.DiscSourcePath = Directory.CreateDirectory(Path.Combine(mediaDirectory, "DVD")).FullName;
        Assert.AreEqual(item.DiscSourcePath, MainViewModel.ResolveOutputDirectory(item, sharedOutput, true, false));
    }

    [TestMethod]
    public async Task SaveImageInSourceFolder_UsesEachSourceAndPreservesExistingFiles()
    {
        using var temp = new TemporaryDirectory();
        string sharedOutput = Path.Combine(temp.Path, "shared");
        string seedPath = Path.Combine(temp.Path, "same-name.ppm");
        await File.WriteAllTextAsync(seedPath, "P3\n2 2\n255\n255 0 0 255 0 0 255 0 0 255 0 0\n");
        var service = new ImageConversionService();

        async Task<string> ExportPng(string input, string directory)
        {
            var item = new ImageFileItem { FilePath = input, FileName = Path.GetFileName(input) };
            bool succeeded = await service.ConvertAsync(item, ImageOutputFormat.PNG, ImageQuality.High,
                ImageResizePreset.Original, directory, CancellationToken.None);
            Assert.IsTrue(succeeded, item.ErrorMessage);
            return item.OutputFilePath!;
        }

        foreach (string name in new[] { "Nguồn một", "Nguồn hai" })
        {
            string directory = Path.Combine(temp.Path, name);
            string source = await ExportPng(seedPath, directory);
            byte[] sourceBytes = await File.ReadAllBytesAsync(source);
            string existing = Path.Combine(directory, "same-name (2).png");
            await File.WriteAllBytesAsync(existing, sourceBytes);

            string target = MainViewModel.ResolveFileOutputDirectory(source, sharedOutput, true);
            Assert.AreEqual(Path.Combine(directory, "same-name (3).png"), await ExportPng(source, target));
            CollectionAssert.AreEqual(sourceBytes, await File.ReadAllBytesAsync(source));
            CollectionAssert.AreEqual(sourceBytes, await File.ReadAllBytesAsync(existing));
        }

        Assert.IsFalse(Directory.Exists(sharedOutput));
        Assert.AreEqual(sharedOutput, MainViewModel.ResolveFileOutputDirectory(seedPath, sharedOutput, false));
    }

    [TestMethod]
    public void RestoredCompletedQueueItem_RequiresNonEmptyOutput()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        string emptyOutput = Path.Combine(temporaryDirectory.Path, "empty.mp4");
        File.WriteAllBytes(emptyOutput, []);

        Assert.IsFalse(MainViewModel.HasValidCompletedOutput(emptyOutput));
        Assert.IsFalse(MainViewModel.HasValidCompletedOutput(Path.Combine(temporaryDirectory.Path, "missing.mp4")));
        File.WriteAllText(emptyOutput, "valid");
        Assert.IsTrue(MainViewModel.HasValidCompletedOutput(emptyOutput));
    }

    [TestMethod]
    public async Task FfmpegDownloader_FailsClosedWithoutPublisherAuthentication()
    {
        var service = new FfmpegDownloaderService();
        string? installedPath = await service.DownloadAndInstallAsync();

        Assert.IsNull(installedPath);
        StringAssert.Contains(FfmpegDownloaderService.DisabledReason, "xác thực nhà phát hành");
    }

    [TestMethod]
    public void VideoConversion_UsesMovTextForMovSubtitleOutput()
    {
        var item = new AudioFileItem
        {
            FilePath = "C:\\input.mkv",
            SelectedSubtitleStreamIndex = 0,
            SelectedSubtitleFormat = "subrip"
        };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MOV };

        var arguments = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "C:\\out\\video.mov", null);

        CollectionAssert.Contains(arguments, "mov_text");
    }

    [TestMethod]
    public void VideoConversion_RejectsBitmapSubtitlesForMovOutput()
    {
        var item = new AudioFileItem
        {
            FilePath = "C:\\input.mkv",
            SelectedSubtitleStreamIndex = 0,
            SelectedSubtitleFormat = "hdmv_pgs_subtitle"
        };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MOV };

        Assert.Throws<InvalidOperationException>(() => FfmpegAudioConverterService.ValidateSubtitleCompatibility(item, preset));
    }

    [TestMethod]
    public void QueueSaveFailure_IsReportedToCaller()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        string blockerFile = Path.Combine(temporaryDirectory.Path, "not-a-directory");
        File.WriteAllText(blockerFile, "block");
        var store = new ConversionQueueStore(Path.Combine(blockerFile, "queue.json"));

        store.Save([new AudioFileItem { FilePath = "C:\\missing.wav" }], null, "C:\\Output", "{OriginalName}", false, false);

        Assert.IsFalse(string.IsNullOrWhiteSpace(store.LastSaveError));
    }

    [TestMethod]
    public void ImageOutputValidation_RejectsZeroByteFile()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        string emptyImage = Path.Combine(temporaryDirectory.Path, "empty.webp");
        File.WriteAllBytes(emptyImage, []);

        Assert.Throws<InvalidDataException>(() => ImageConversionService.GetVerifiedOutputLength(emptyImage));
    }

    [TestMethod]
    public async Task UpdateService_FailsClosedWithoutPinnedPublisherKey()
    {
        var service = new AppUpdateService(new HttpClient(), trustedPublisherPublicKeyPem: "");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CheckAndDownloadAsync("https://updates.example.test/release-manifest.json", new Version(1, 0, 18)));

        StringAssert.Contains(error.Message, "chưa có URL phát hành và public key chính thức");
    }

    [TestMethod]
    public async Task UpdateService_RejectsManifestWithInvalidPublisherSignature()
    {
        byte[] manifest = Encoding.UTF8.GetBytes("""{"version":"2.0.0","artifacts":[]}""");
        using RSA signer = RSA.Create(2048);
        using RSA trustedKey = RSA.Create(2048);
        byte[] signature = signer.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        using var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(".sig", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Convert.ToBase64String(signature)) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) };
        });
        var service = new AppUpdateService(new HttpClient(handler), trustedKey.ExportSubjectPublicKeyInfoPem());

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.CheckAndDownloadAsync("https://updates.example.test/release-manifest.json", new Version(1, 0, 18)));
    }

    [TestMethod]
    public async Task UpdateService_RejectsOversizedManifestAndSignatureBodies()
    {
        using var oversizedManifest = new ByteArrayContent(new byte[AppUpdateService.MaxManifestBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AppUpdateService.ReadBoundedContentAsync(oversizedManifest, AppUpdateService.MaxManifestBytes, CancellationToken.None));

        using var oversizedSignature = new ByteArrayContent(new byte[AppUpdateService.MaxSignatureBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AppUpdateService.ReadBoundedContentAsync(oversizedSignature, AppUpdateService.MaxSignatureBytes, CancellationToken.None));
    }

    [TestMethod]
    public async Task UpdateService_ReadsSmallBodyWithinLimit()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("manifest")
        };

        byte[] result = await AppUpdateService.ReadBoundedContentAsync(response.Content, 32, CancellationToken.None);

        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("manifest"), result);
    }

    [TestMethod]
    public void AudioEditOutputValidation_RejectsMissingAndEmptyFiles()
    {
        using var temporary = new TemporaryDirectory();
        string missing = Path.Combine(temporary.Path, "missing.mp3");
        string empty = Path.Combine(temporary.Path, "empty.mp3");
        File.WriteAllBytes(empty, []);

        Assert.Throws<FileNotFoundException>(() => AudioEditService.ValidateOutputFile(missing));
        Assert.Throws<InvalidDataException>(() => AudioEditService.ValidateOutputFile(empty));

        File.WriteAllBytes(empty, [1, 2, 3]);
        Assert.AreEqual(3L, AudioEditService.ValidateOutputFile(empty));
    }

    [TestMethod]
    public void OutputDecodeVerification_QuickModeSamplesInsteadOfScanningWholeFile()
    {
        var quick = FfmpegAudioConverterService.BuildOutputDecodeVerificationArguments(
            "sample.mp4", MediaType.Video, deepVerification: false, TimeSpan.FromSeconds(180));
        var deep = FfmpegAudioConverterService.BuildOutputDecodeVerificationArguments(
            "sample.mp4", MediaType.Video, deepVerification: true, TimeSpan.FromSeconds(180));

        CollectionAssert.Contains(quick, "-t");
        CollectionAssert.Contains(quick, "10");
        CollectionAssert.DoesNotContain(deep, "-t");
    }

    [TestMethod]
    public void OutputPathReservation_CanBeReleasedAndReused()
    {
        using var temporary = new TemporaryDirectory();
        string first = PathExtensions.GetUniqueFilePath(temporary.Path, "reserved.mp3");
        PathExtensions.ReleaseReservedFilePath(first);

        string second = PathExtensions.GetUniqueFilePath(temporary.Path, "reserved.mp3");
        PathExtensions.ReleaseReservedFilePath(second);

        Assert.AreEqual(first, second);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch { } }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
