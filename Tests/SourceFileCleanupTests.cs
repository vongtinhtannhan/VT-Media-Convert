using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class SourceFileCleanupTests
{
    private static AudioFileItem Done(string source, string output) => new()
    {
        FilePath = source,
        FileName = Path.GetFileName(source),
        OutputFilePath = output,
        Status = ConversionStatus.Completed
    };

    private static readonly Func<string, bool> AllExist = _ => true;

    [TestMethod]
    public void SelectsCompletedSourceWithDistinctOutput()
    {
        var item = Done(@"C:\in\a.wav", @"C:\out\a.flac");

        var result = SourceFileCleanupService.SelectDeletableSources(new[] { item }, new[] { item }, AllExist);

        CollectionAssert.AreEqual(new[] { Path.GetFullPath(@"C:\in\a.wav") }, result.ToArray());
    }

    [TestMethod]
    public void NeverDeletesWhenOutputOverwritesSource()
    {
        var item = Done(@"C:\in\a.mp3", @"C:\IN\A.MP3");

        var result = SourceFileCleanupService.SelectDeletableSources(new[] { item }, new[] { item }, AllExist);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void SkipsFailedMissingOutputAndMissingFiles()
    {
        var failed = Done(@"C:\in\f.wav", @"C:\out\f.flac");
        failed.Status = ConversionStatus.Failed;
        var noOutput = Done(@"C:\in\n.wav", "");
        var gone = Done(@"C:\in\g.wav", @"C:\out\g.flac");

        var result = SourceFileCleanupService.SelectDeletableSources(
            new[] { failed, noOutput, gone }, new[] { failed, noOutput, gone },
            path => !path.EndsWith("g.flac", StringComparison.OrdinalIgnoreCase));

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void KeepsSourceSharedWithUnfinishedQueueItem()
    {
        var done = Done(@"C:\in\movie.mkv", @"C:\out\movie.mp4");
        var pending = new AudioFileItem { FilePath = @"C:\in\movie.mkv", FileName = "movie.mkv", Status = ConversionStatus.Ready };

        var result = SourceFileCleanupService.SelectDeletableSources(new[] { done }, new[] { done, pending }, AllExist);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void SkipsCueTracksDiscAndImageSources()
    {
        var cue = Done(@"C:\in\album.flac", @"C:\out\01.flac");
        cue.SegmentStart = TimeSpan.Zero;
        var dvd = Done(@"C:\in\disc.iso", @"C:\out\title1.mp4");
        dvd.IsDirectDvdVideoInput = true;
        var image = Done(@"C:\in\cd.bin", @"C:\out\track.flac");
        image.TemporarySourcePath = @"C:\temp\track.wav";

        var result = SourceFileCleanupService.SelectDeletableSources(
            new[] { cue, dvd, image }, new[] { cue, dvd, image }, AllExist);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void DeduplicatesSameSource()
    {
        var a = Done(@"C:\in\a.wav", @"C:\out\a.flac");
        var b = Done(@"C:\in\A.WAV", @"C:\out\a.mp3");

        var result = SourceFileCleanupService.SelectDeletableSources(new[] { a, b }, new[] { a, b }, AllExist);

        Assert.AreEqual(1, result.Count);
    }

    [TestMethod]
    public void ImageSources_SelectsOnlyCompletedWithDistinctOutput()
    {
        var done = new ImageFileItem { FilePath = @"C:\pics\a.jpg", OutputFilePath = @"C:\out\a.webp", Status = ImageConversionStatus.Completed };
        var same = new ImageFileItem { FilePath = @"C:\pics\b.png", OutputFilePath = @"C:\pics\b.png", Status = ImageConversionStatus.Completed };
        var failed = new ImageFileItem { FilePath = @"C:\pics\c.jpg", OutputFilePath = @"C:\out\c.webp", Status = ImageConversionStatus.Failed };
        var all = new[] { done, same, failed };

        var result = SourceFileCleanupService.SelectDeletableImageSources(all, all, AllExist);

        CollectionAssert.AreEqual(new[] { Path.GetFullPath(@"C:\pics\a.jpg") }, result.ToArray());
    }

    [TestMethod]
    public void ImageSources_KeepsSourceQueuedAgainUnfinished()
    {
        var done = new ImageFileItem { FilePath = @"C:\pics\a.jpg", OutputFilePath = @"C:\out\a.webp", Status = ImageConversionStatus.Completed };
        var again = new ImageFileItem { FilePath = @"C:\pics\a.jpg", Status = ImageConversionStatus.Ready };

        var result = SourceFileCleanupService.SelectDeletableImageSources(new[] { done }, new[] { done, again }, AllExist);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void ImageSources_KeepsGifEvenWhenStillOutputExists()
    {
        var gif = new ImageFileItem
        {
            FilePath = @"C:\pics\animation.GIF",
            OutputFilePath = @"C:\out\animation.png",
            Status = ImageConversionStatus.Completed
        };

        Assert.IsEmpty(SourceFileCleanupService.SelectDeletableImageSources([gif], [gif], AllExist));
    }

    [TestMethod]
    public void PermanentDelete_RemovesFileAndReportsMissing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "vtmc-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "src.wav");
            File.WriteAllText(file, "x");

            var result = SourceFileCleanupService.DeleteSources(new[] { file, Path.Combine(dir, "missing.wav") }, useRecycleBin: false);

            Assert.IsFalse(File.Exists(file));
            Assert.AreEqual(1, result.Deleted);
            Assert.AreEqual(1, result.Skipped, "A source that vanished meanwhile is reported as kept, not deleted.");
            Assert.AreEqual(0, result.Failed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
