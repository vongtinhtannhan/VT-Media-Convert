using System.IO;
using System.Windows.Media.Imaging;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class GifExportTests
{
    [TestMethod]
    public async Task MakesAnAnimatedGifOfTheChosenWidth()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 3, 320, 180);

        string gif = await new GifExportService().ExportAsync(source, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2),
            120, 10, Path.Combine(temp.Path, "out"), CancellationToken.None);

        using var stream = File.OpenRead(gif);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.IsGreaterThan(10, decoder.Frames.Count);
        Assert.AreEqual(120, decoder.Frames[0].PixelWidth);
    }

    [TestMethod]
    public async Task LongerThanSixtySecondsIsRefused()
    {
        using var temp = new TestHost.TempDirectory();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new GifExportService().ExportAsync("a.mp4",
            TimeSpan.Zero, TimeSpan.FromSeconds(61), 480, 12, temp.Path, CancellationToken.None));

        StringAssert.Contains(error.Message, "60 giây");
    }
}
