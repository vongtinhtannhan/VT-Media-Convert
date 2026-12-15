using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ImageEditTests
{
    private static async Task<ImageFileItem> ConvertAsync(string source, string directory, ImageEditOptions edits)
    {
        var item = new ImageFileItem { FilePath = source, FileName = Path.GetFileName(source) };
        bool ok = await new ImageConversionService().ConvertAsync(item, ImageOutputFormat.PNG, ImageQuality.High,
            ImageResizePreset.Original, directory, CancellationToken.None, edits: edits);
        Assert.IsTrue(ok, item.ErrorMessage);
        return item;
    }

    [TestMethod]
    [DataRow(ImageRotation.Clockwise90, 32, 40)]
    [DataRow(ImageRotation.CounterClockwise90, 32, 40)]
    [DataRow(ImageRotation.Rotate180, 40, 32)]
    public async Task RotationTurnsTheImage(ImageRotation rotation, int width, int height)
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);

        var item = await ConvertAsync(source, Path.Combine(temp.Path, "out"), ImageEditOptions.None with { Rotation = rotation });

        Assert.AreEqual((width, height), ImageTestFiles.Size(item.OutputFilePath!));
    }

    [TestMethod]
    [DataRow(CropAspect.Square, 32, 32)]
    [DataRow(CropAspect.Ratio16x9, 40, 22)]
    [DataRow(CropAspect.Ratio9x16, 18, 32)]
    public async Task CropKeepsTheLargestCentredAreaOfThatShape(CropAspect crop, int width, int height)
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);

        var item = await ConvertAsync(source, Path.Combine(temp.Path, "out"), ImageEditOptions.None with { Crop = crop });

        var size = ImageTestFiles.Size(item.OutputFilePath!);
        Assert.AreEqual(width, size.Width, 1);
        Assert.AreEqual(height, size.Height, 1);
    }

    [TestMethod]
    public async Task WatermarkIsDrawnInTheChosenCorner()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);
        // A path that would break if it were written into the filter text.
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Dấu của tôi's [1], bản")).FullName;
        string watermark = await ImageTestFiles.CreateAsync(folder, "dấu 'đỏ'.png", 100, 50, "red");

        var item = await ConvertAsync(source, Path.Combine(temp.Path, "out"),
            ImageEditOptions.None with { WatermarkPath = watermark, WatermarkPosition = OverlayPosition.BottomRight, WatermarkOpacity = 1 });

        Assert.AreEqual((40, 32), ImageTestFiles.Size(item.OutputFilePath!));
        var corner = ImageTestFiles.Pixel(item.OutputFilePath!, 37, 29);
        var opposite = ImageTestFiles.Pixel(item.OutputFilePath!, 2, 2);
        Assert.IsTrue(corner.R > 200 && corner.B < 60, $"góc dưới phải: {corner}");
        Assert.IsTrue(opposite.B > 200 && opposite.R < 60, $"góc trên trái: {opposite}");
    }

    [TestMethod]
    public async Task MissingWatermarkFileFailsInsteadOfSilentlySkippingIt()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);
        var item = new ImageFileItem { FilePath = source, FileName = "a.png" };

        bool ok = await new ImageConversionService().ConvertAsync(item, ImageOutputFormat.PNG, ImageQuality.High,
            ImageResizePreset.Original, Path.Combine(temp.Path, "out"), CancellationToken.None,
            edits: ImageEditOptions.None with { WatermarkPath = Path.Combine(temp.Path, "mất.png") });

        Assert.IsFalse(ok);
        StringAssert.Contains(item.ErrorMessage, "watermark");
    }

    [TestMethod]
    public async Task CroppedOrWatermarkedSourcesAreKept()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);

        var rotated = await ConvertAsync(source, Path.Combine(temp.Path, "r"), ImageEditOptions.None with { Rotation = ImageRotation.Rotate180 });
        Assert.HasCount(1, SourceFileCleanupService.SelectDeletableImageSources([rotated], [rotated]));

        var cropped = await ConvertAsync(source, Path.Combine(temp.Path, "c"), ImageEditOptions.None with { Crop = CropAspect.Square });
        Assert.IsEmpty(SourceFileCleanupService.SelectDeletableImageSources([cropped], [cropped]));
    }

    [TestMethod]
    public async Task QueueUsesTheEditsChosenInTheWindow()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await ImageTestFiles.CreateAsync(temp.Path, "a.png", 40, 32);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.OutputDirectory = Path.Combine(temp.Path, "out");
                vm.SelectedImageFormat = ImageOutputFormat.PNG;
                vm.SelectedImageResize = ImageResizePreset.Original;
                vm.SelectedImageRotation = ImageRotation.Clockwise90;
                await vm.AddImagePathsAsync([source]);

                await vm.StartImageConversion();

                var item = vm.ImageFiles.Single();
                Assert.AreEqual(ImageConversionStatus.Completed, item.Status, item.ErrorMessage);
                Assert.AreEqual((32, 40), ImageTestFiles.Size(item.OutputFilePath!));
            }
            finally { vm.Dispose(); }
        });
    }
}
