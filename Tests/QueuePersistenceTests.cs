using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class QueuePersistenceTests
{
    [TestMethod]
    public void EstimateVideoOutputBytes_UsesVideoAndAudioBitrate()
    {
        long estimate = VTMediaConvert.ViewModels.MainViewModel.EstimateVideoOutputBytes(60, "6M", "192k");

        Assert.AreEqual((long)Math.Ceiling(60 * (6_000_000d + 192_000) / 8 * 1.15), estimate);
        Assert.AreEqual(0L, VTMediaConvert.ViewModels.MainViewModel.EstimateVideoOutputBytes(60, "Auto", "192k"));
    }

    [TestMethod]
    public void DefaultPresets_IncludeDeviceFocusedVideoOptions()
    {
        var videoPresets = ConversionPreset.GetDefaultPresets()
            .Where(preset => preset.TargetMediaType == MediaType.Video)
            .ToList();

        Assert.IsTrue(videoPresets.Any(preset => preset.VideoResolution == VideoResolution.Res_1080p && preset.VideoBitrate == "8 Mbps (Full HD Gọn)"));
        Assert.IsTrue(videoPresets.Any(preset => preset.VideoResolution == VideoResolution.Res_720p && preset.VideoBitrate == "4 Mbps (720p HD)"));
        Assert.IsTrue(videoPresets.Any(preset => preset.VideoResolution == VideoResolution.Res_480p && preset.VideoBitrate == "2 Mbps (Tiết kiệm)"));
    }

    [TestMethod]
    public void SaveAndLoad_PreservesQueueSettingsAndMediaMetadata()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        string source = Path.Combine(temporaryDirectory.Path, "source.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        var store = new ConversionQueueStore(Path.Combine(temporaryDirectory.Path, "queue.json"));
        var preset = new ConversionPreset
        {
            Id = "test-preset",
            Name = "Test FLAC",
            Format = OutputAudioFormat.FLAC,
            FlacCompressionLevel = 6
        };
        var item = new AudioFileItem
        {
            FilePath = source,
            FileName = "source.wav",
            Title = "Track title",
            Artist = "Artist",
            Duration = TimeSpan.FromSeconds(42),
            SampleRate = 96_000,
            BitsPerSample = 24,
            Channels = 2,
            Status = ConversionStatus.Ready
        };

        int savedCount = store.Save([item], preset, "C:\\Output", "{Artist}-{OriginalName}", false, true);
        var snapshot = store.Load();

        Assert.AreEqual(1, savedCount);
        Assert.IsNotNull(snapshot);
        Assert.HasCount(1, snapshot.Items);
        Assert.AreEqual("C:\\Output", snapshot.OutputDirectory);
        Assert.AreEqual("{Artist}-{OriginalName}", snapshot.OutputFilePattern);
        Assert.AreEqual("test-preset", snapshot.CurrentSettings?.Id);
        Assert.AreEqual(6, snapshot.CurrentSettings?.FlacCompressionLevel);

        var restored = snapshot.Items[0].ToAudioFileItem();
        Assert.AreEqual(source, restored.FilePath);
        Assert.AreEqual("Track title", restored.Title);
        Assert.AreEqual(96_000, restored.SampleRate);
        Assert.AreEqual(24, restored.BitsPerSample);
        Assert.AreEqual(TimeSpan.FromSeconds(42), restored.Duration);
    }

    [TestMethod]
    public void Save_ResetsInterruptedJobsAndOmitsTransientDiscTracks()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var store = new ConversionQueueStore(Path.Combine(temporaryDirectory.Path, "queue.json"));
        var interrupted = new AudioFileItem
        {
            FilePath = "C:\\Media\\interrupted.mp4",
            Status = ConversionStatus.Converting,
            Progress = 63
        };
        var extractedDiscTrack = new AudioFileItem
        {
            FilePath = "C:\\Temp\\rip-track.wav",
            SourceFilePath = "C:\\Media\\disc.iso",
            TemporarySourcePath = "C:\\Temp\\rip-track.wav"
        };

        int savedCount = store.Save([interrupted, extractedDiscTrack], null, "C:\\Output", "{OriginalName}", false, false);
        var restored = store.Load()?.Items.Single().ToAudioFileItem();

        Assert.AreEqual(1, savedCount);
        Assert.IsNotNull(restored);
        Assert.AreEqual(ConversionStatus.Ready, restored.Status);
        Assert.AreEqual(0, restored.Progress);
    }

    [TestMethod]
    [DoNotParallelize] // Application.Current và tài nguyên WPF được dùng chung trong tiến trình kiểm thử.
    public void MainWindow_InitializesAndSwitchesTabsOnStaThread()
    {
        Exception? failure = null;
        string step = "tạo luồng STA";
        using var tempDirectory = new TemporaryDirectory();
        var thread = new Thread(() =>
        {
            App? app = null;
            MainWindow? window = null;
            try
            {
                Volatile.Write(ref step, "khởi tạo tài nguyên WPF");
                app = new App();
                app.InitializeComponent();
                var testQueueStore = new ConversionQueueStore(System.IO.Path.Combine(tempDirectory.Path, "smoke-queue.json"));
                Volatile.Write(ref step, "tạo cửa sổ chính");
                window = new MainWindow(testQueueStore);

                Volatile.Write(ref step, "chuyển thẻ và kiểm tra liên kết giao diện");
                Assert.IsNotNull(window.ViewModel);
                window.ViewModel.SelectVideoTab();
                Assert.IsTrue(window.ViewModel.IsVideoTab);
                window.ViewModel.CurrentSettings.VideoCodec = OutputVideoCodec.H264;
                window.ViewModel.CurrentSettings.VideoAudioCodec = VideoAudioCodec.AAC;
                window.ViewModel.CurrentSettings.VideoContainer = VideoContainer.WebM;
                Assert.AreEqual(OutputVideoCodec.VP9, window.ViewModel.CurrentSettings.VideoCodec);
                Assert.AreEqual(VideoAudioCodec.Opus, window.ViewModel.CurrentSettings.VideoAudioCodec);
                CollectionAssert.DoesNotContain(window.ViewModel.AvailableVideoCodecs.ToArray(), OutputVideoCodec.H264);
                CollectionAssert.AreEqual(new[] { VideoAudioCodec.Opus }, window.ViewModel.AvailableVideoAudioCodecs.ToArray());
                window.ViewModel.SelectImageTab();
                Assert.IsTrue(window.ViewModel.IsImageTab);
                window.ViewModel.SelectAiTabCommand.Execute(null);
                Assert.IsTrue(window.ViewModel.IsAiTab);
                Assert.IsFalse(window.ViewModel.IsStandardQueueTab);
                Assert.AreEqual(window.ViewModel.AiStatusText, window.ViewModel.ActiveTabProgressText);
                var settings = new AiImageSettings(AiImageService.Presets[0], 2, ImageOutputFormat.PNG);
                var first = new AiImageJob("first.png", settings, 32, 24);
                var second = new AiImageJob("second.png", settings, 32, 24);
                var third = new AiImageJob("third.png", settings, 32, 24);
                window.ViewModel.AiJobs.Add(first);
                window.ViewModel.AiJobs.Add(second);
                window.ViewModel.AiJobs.Add(third);
                var aiPanel = (VTMediaConvert.Controls.AiUpscalePanel)window.FindName("AiWorkspace");
                var dispatcher = window.Dispatcher;
                void WaitForBindings(string currentStep)
                {
                    Volatile.Write(ref step, currentStep);
                    dispatcher.Invoke(static () => { }, DispatcherPriority.Loaded, CancellationToken.None, TimeSpan.FromSeconds(10));
                }

                WaitForBindings("chờ hàng đợi ảnh AI nhận danh sách mục");
                // Pumping the dispatcher must not run the real app startup next to the window under test.
                Assert.AreEqual(1, app.Windows.OfType<MainWindow>().Count(), "App.OnStartup đã chạy trong tiến trình test.");
                aiPanel.Selection.Add(first);
                aiPanel.Selection.Add(third);
                var remove = (ButtonBase)window.FindName("RemoveAiSelectionButton");
                WaitForBindings("chờ liên kết của nút xoá ảnh AI");
                Assert.AreSame(aiPanel.Selection, remove.CommandParameter);
                Assert.IsTrue(remove.IsEnabled);
                Assert.IsNotNull(remove.Command);
                remove.Command.Execute(remove.CommandParameter);
                Assert.AreSame(second, window.ViewModel.AiJobs.Single());

                window.ViewModel.OpenAiProgressCommand.Execute(null);
                Assert.IsTrue(window.ViewModel.IsAiProgressOpen);
                window.ViewModel.SelectImageTab();
                Assert.IsFalse(window.ViewModel.IsAiTab);
                Assert.IsFalse(window.ViewModel.IsAiProgressOpen);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try
                {
                    Volatile.Write(ref step, "đóng cửa sổ chính");
                    window?.Close();
                }
                catch (Exception ex) { failure ??= ex; }

                try
                {
                    Volatile.Write(ref step, "thoát WPF");
                    if (app is not null)
                    {
                        app.Shutdown();
                        // Shutdown xếp lịch dọn Application.Current trên dispatcher của ứng dụng.
                        app.Dispatcher.Invoke(static () => { }, DispatcherPriority.Loaded,
                            CancellationToken.None, TimeSpan.FromSeconds(5));
                        Assert.IsNull(Application.Current);
                    }
                }
                catch (Exception ex) { failure ??= ex; }
            }
        }) { IsBackground = true };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), $"Bài kiểm tra WPF hết thời gian tại bước: {Volatile.Read(ref step)}.");
        if (failure is not null)
            Assert.Fail(failure.ToString());
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"vtmc-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
