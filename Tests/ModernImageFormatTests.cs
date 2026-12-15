using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ModernImageFormatTests
{
    private static ImageFileItem Item(string path) => new() { FilePath = path, FileName = Path.GetFileName(path) };

    private static async Task<ImageFileItem> ConvertAsync(string source, ImageOutputFormat format, string directory)
    {
        var item = Item(source);
        bool ok = await new ImageConversionService().ConvertAsync(item, format, ImageQuality.High,
            ImageResizePreset.Original, directory, CancellationToken.None);
        Assert.IsTrue(ok, item.ErrorMessage);
        return item;
    }

    [TestMethod]
    public async Task PngSurvivesARoundTripThroughAvif()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "ảnh.png", 41, 33);

        var avif = await ConvertAsync(source, ImageOutputFormat.AVIF, Path.Combine(temp.Path, "avif"));
        StringAssert.EndsWith(avif.OutputFilePath, ".avif");
        var back = await ConvertAsync(avif.OutputFilePath!, ImageOutputFormat.PNG, Path.Combine(temp.Path, "png"));

        Assert.AreEqual((41, 33), ImageTestFiles.Size(back.OutputFilePath!));
    }

    [TestMethod]
    [DataRow(ImageQuality.Maximum, "18")]
    [DataRow(ImageQuality.High, "26")]
    [DataRow(ImageQuality.Balanced, "32")]
    [DataRow(ImageQuality.Small, "40")]
    public void AvifQualityMapsToCrf(ImageQuality quality, string crf)
    {
        var args = ImageConversionService.BuildArguments("a.png", "a.avif", ImageOutputFormat.AVIF, quality, ImageResizePreset.Original);

        Assert.AreEqual(crf, args[args.IndexOf("-crf") + 1]);
        Assert.AreEqual("1", args[args.IndexOf("-still-picture") + 1]);
    }

    [TestMethod]
    [DataRow("a.avif")]
    [DataRow("a.heic")]
    [DataRow("a.HEIF")]
    public void NewFormatsCanBeAdded(string name) => Assert.IsTrue(ImageConversionService.IsSupported(name));

    [TestMethod]
    public void AvifWasAppendedSoSavedSettingsKeepTheirMeaning() =>
        Assert.AreEqual(5, (int)ImageOutputFormat.AVIF);

    [TestMethod]
    public async Task HeifAndAnimatedAvifSourcesAreNeverDeletable()
    {
        using var temp = new TestHost.TempDirectory();
        string animated = Path.Combine(temp.Path, "dong.avif");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=s=32x32:d=1:r=4", "-c:v", "libaom-av1",
            "-cpu-used", "8", "-pix_fmt", "yuv420p", "-y", animated]);
        string still = Path.Combine(temp.Path, "tinh.avif");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=red:s=32x32:d=1", "-frames:v", "1", "-c:v", "libaom-av1",
            "-still-picture", "1", "-cpu-used", "8", "-pix_fmt", "yuv420p", "-y", still]);
        string heic = Path.Combine(temp.Path, "song.heic");
        File.WriteAllBytes(heic, new byte[64]); // any HEIC may hold a burst, depth map or Live Photo frame

        Assert.IsTrue(ImageFrameInspector.MayHaveMultipleFrames(animated));
        Assert.IsTrue(ImageFrameInspector.MayHaveMultipleFrames(heic));
        Assert.IsFalse(ImageFrameInspector.MayHaveMultipleFrames(still));
    }

    [TestMethod]
    public async Task UnreadableHeicFailsWithInstructions()
    {
        using var temp = new TestHost.TempDirectory();
        string heic = Path.Combine(temp.Path, "hong.heic");
        File.WriteAllBytes(heic, new byte[256]);
        var item = Item(heic);

        bool ok = await new ImageConversionService().ConvertAsync(item, ImageOutputFormat.JPEG, ImageQuality.High,
            ImageResizePreset.Original, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.IsFalse(ok);
        StringAssert.Contains(item.ErrorMessage, "HEIF Image Extensions");
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(temp.Path, "out")));
    }
}
