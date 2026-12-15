using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public class MediaExtractionTests
{
    [TestMethod]
    [DataRow("aac", ".m4a")]
    [DataRow("mp3", ".mp3")]
    [DataRow("flac", ".flac")]
    [DataRow("opus", ".opus")]
    [DataRow("vorbis", ".ogg")]
    [DataRow("ac3", ".ac3")]
    [DataRow("pcm_s16le", ".wav")]
    [DataRow("something_new", ".mka")]
    public void CopyExtension_FollowsCodec(string codec, string expected) =>
        Assert.AreEqual(expected, MediaExtractionService.GetAudioCopyExtension(codec));

    [TestMethod]
    public void AudioCopyArguments_MapOneTrackWithoutReencoding()
    {
        var args = MediaExtractionService.BuildAudioCopyArguments(@"C:\v\phim [1].mkv", 1);
        CollectionAssert.AreEqual(new[] { "-i", @"C:\v\phim [1].mkv", "-map", "0:a:1", "-vn", "-sn", "-c:a", "copy" }, args);
    }

    [TestMethod]
    [DataRow("subrip", ".srt")]
    [DataRow("mov_text", ".srt")]
    [DataRow("webvtt", ".srt")]
    [DataRow("ass", ".ass")]
    [DataRow("hdmv_pgs_subtitle", ".sup")]
    [DataRow("dvd_subtitle", null)]
    public void SubtitleExtension_FollowsCodec(string codec, string? expected) =>
        Assert.AreEqual(expected, MediaExtractionService.GetSubtitleExtension(codec));
}

[TestClass]
public class DuplicateFinderTests
{
    [TestMethod]
    public void GroupsIdenticalFiles_IgnoresSameSizeDifferentContent()
    {
        string dir = Path.Combine(Path.GetTempPath(), "vtmc_dup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var data = new byte[200_000];
            new Random(1).NextBytes(data);
            var other = (byte[])data.Clone();
            other[100_000] ^= 0xFF; // middle differs: hashing samples must still catch a change in the full-size file
            string a = Path.Combine(dir, "a.bin"), b = Path.Combine(dir, "b.bin"), c = Path.Combine(dir, "c.bin"), d = Path.Combine(dir, "d.bin");
            File.WriteAllBytes(a, data);
            File.WriteAllBytes(b, data);
            File.WriteAllBytes(c, other);
            File.WriteAllBytes(d, new byte[] { 1, 2, 3 });

            var groups = DuplicateFinder.FindGroups([a, b, c, d]);

            Assert.HasCount(1, groups);
            CollectionAssert.AreEquivalent(new[] { a, b }, groups[0].ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void MissingFiles_AreSkipped()
    {
        Assert.IsEmpty(DuplicateFinder.FindGroups([@"C:\no\such\a.mp3", @"C:\no\such\b.mp3"]));
    }
}

[TestClass]
public class ConversionReportTests
{
    [TestMethod]
    public void Csv_EscapesAndSummarises()
    {
        var rows = new[]
        {
            new ConversionReportService.Row("a, \"b\".wav", @"C:\in\a.wav", "Hoàn thành", @"C:\out\a.mp3", 10_000_000, 2_000_000, null),
            new ConversionReportService.Row("c.wav", @"C:\in\c.wav", "Lỗi", null, 5_000_000, 0, "FFmpeg\nlỗi"),
        };

        string csv = ConversionReportService.BuildCsv(rows);
        string[] lines = csv.TrimEnd().Split("\r\n");

        Assert.AreEqual("Tên tệp,Nguồn,Trạng thái,Đầu ra,Dung lượng nguồn (byte),Dung lượng đầu ra (byte),Tiết kiệm (%),Lỗi", lines[0]);
        StringAssert.StartsWith(lines[1], "\"a, \"\"b\"\".wav\",");
        StringAssert.Contains(lines[1], ",80.0,");
        StringAssert.Contains(csv, "\"FFmpeg\nlỗi\"");
    }

    [TestMethod]
    public void Savings_HandlesZeroSource()
    {
        var row = new ConversionReportService.Row("x", "x", "Hoàn thành", "y", 0, 5, null);
        Assert.IsNull(row.SavedPercent);
    }
}

[TestClass]
public class TagNormalizerTests
{
    [TestMethod]
    [DataRow("Adele - Hello", "Adele", "Hello")]
    [DataRow("01 - Adele - Hello", "Adele", "Hello")]
    [DataRow("  Adele  -  Hello  ", "Adele", "Hello")]
    public void ParsesArtistAndTitle(string name, string artist, string title)
    {
        Assert.IsTrue(TagNormalizer.TryParseFileName(name, out var a, out var t));
        Assert.AreEqual(artist, a);
        Assert.AreEqual(title, t);
    }

    [TestMethod]
    public void NoSeparator_DoesNotParse() => Assert.IsFalse(TagNormalizer.TryParseFileName("just a title", out _, out _));

    [TestMethod]
    public void TitleCase_KeepsSmallWordsLower()
    {
        Assert.AreEqual("The Lord of the Rings", TagNormalizer.ToTitleCase("the lord OF the rings"));
        Assert.AreEqual("Hello World", TagNormalizer.ToTitleCase("  hello   world "));
    }
}

[TestClass]
public class CommandLineExtendedTests
{
    [TestMethod]
    public void ParsesPresetAndOutput_WithSpaceAndEquals()
    {
        string dir = Path.GetTempPath();
        var a = CommandLineOptions.Parse(["--preset", "MP3 320", "--output", dir, "--start"]);
        Assert.AreEqual("MP3 320", a.PresetName);
        Assert.AreEqual(dir, a.OutputDirectory);
        Assert.IsTrue(a.StartConversion);
        Assert.IsEmpty(a.Paths);
        Assert.IsEmpty(a.MissingPaths);

        var b = CommandLineOptions.Parse(["--preset=FLAC", "--output=" + dir]);
        Assert.AreEqual("FLAC", b.PresetName);
        Assert.AreEqual(dir, b.OutputDirectory);
    }

    [TestMethod]
    public void PresetWithoutValue_IsIgnored()
    {
        var o = CommandLineOptions.Parse(["--preset"]);
        Assert.IsNull(o.PresetName);
    }

    [TestMethod]
    public void PresetOrOutputAlone_CountsAsWork()
    {
        Assert.IsTrue(CommandLineOptions.Parse(["--preset", "FLAC"]).HasWork);
    }
}
