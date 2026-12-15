using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ImagePdfTests
{
    private static async Task<string[]> CreateImagesAsync(string directory) =>
    [
        await ImageTestFiles.CreateAsync(directory, "trang một.png", 40, 32),
        await ImageTestFiles.CreateAsync(directory, "trang hai.png", 32, 40, "red"),
        await ImageTestFiles.CreateAsync(directory, "trang ba.png", 41, 33, "green")
    ];

    // Latin-1 maps every byte to one character, so string positions are file offsets.
    private static string ReadPdf(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    [TestMethod]
    public async Task WritesOnePagePerImageWithAValidCrossReferenceTable()
    {
        using var temp = new TestHost.TempDirectory();
        var images = await CreateImagesAsync(temp.Path);

        string path = await new ImagePdfService().CreateAsync(images, Path.Combine(temp.Path, "album.pdf"),
            PdfPageSize.FitImage, CancellationToken.None);

        string pdf = ReadPdf(path);
        StringAssert.StartsWith(pdf, "%PDF-");
        Assert.AreEqual(3, Regex.Matches(pdf, @"/Type /Page\b(?!s)").Count);
        Assert.AreEqual(3, Regex.Matches(pdf, "/Filter /DCTDecode").Count);

        int start = int.Parse(Regex.Match(pdf, @"startxref\n(\d+)").Groups[1].Value);
        StringAssert.StartsWith(pdf[start..], "xref\n");
        var offsets = Regex.Matches(pdf[start..], @"(\d{10}) 00000 n");
        Assert.AreEqual(11, offsets.Count); // catalog, page tree and three objects per image
        for (int i = 0; i < offsets.Count; i++)
            StringAssert.StartsWith(pdf[int.Parse(offsets[i].Groups[1].Value)..], $"{i + 1} 0 obj");
    }

    [TestMethod]
    public async Task A4PagesTurnToFollowTheImage()
    {
        using var temp = new TestHost.TempDirectory();
        var images = await CreateImagesAsync(temp.Path);

        string path = await new ImagePdfService().CreateAsync(images[..2], Path.Combine(temp.Path, "a4.pdf"),
            PdfPageSize.A4, CancellationToken.None);

        var boxes = Regex.Matches(ReadPdf(path), @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.AreEqual(("841.89", "595.28"), boxes[0]); // wide image
        Assert.AreEqual(("595.28", "841.89"), boxes[1]); // tall image
    }

    [TestMethod]
    public async Task ExistingFileIsNotOverwritten()
    {
        using var temp = new TestHost.TempDirectory();
        var images = await CreateImagesAsync(temp.Path);
        string wanted = Path.Combine(temp.Path, "album.pdf");
        File.WriteAllText(wanted, "giữ nguyên");

        string path = await new ImagePdfService().CreateAsync(images, wanted, PdfPageSize.FitImage, CancellationToken.None);

        Assert.AreNotEqual(wanted, path);
        Assert.AreEqual("giữ nguyên", File.ReadAllText(wanted));
    }

    [TestMethod]
    public async Task CancellingLeavesNoFileBehind()
    {
        using var temp = new TestHost.TempDirectory();
        var images = await CreateImagesAsync(temp.Path);
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "out")).FullName;
        using var cancel = new CancellationTokenSource();
        var afterFirstPage = new Synchronous(_ => cancel.Cancel());

        await Assert.ThrowsAsync<OperationCanceledException>(() => new ImagePdfService().CreateAsync(images,
            Path.Combine(folder, "album.pdf"), PdfPageSize.FitImage, cancel.Token, afterFirstPage));

        Assert.IsEmpty(Directory.GetFiles(folder));
    }

    [TestMethod]
    public async Task AnUnreadableImageIsNamedInTheErrorAndLeavesNoFile()
    {
        using var temp = new TestHost.TempDirectory();
        string broken = Path.Combine(temp.Path, "hỏng.png");
        File.WriteAllBytes(broken, new byte[32]);
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "out")).FullName;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new ImagePdfService().CreateAsync([broken],
            Path.Combine(folder, "album.pdf"), PdfPageSize.FitImage, CancellationToken.None));

        StringAssert.Contains(error.Message, "hỏng.png");
        Assert.IsEmpty(Directory.GetFiles(folder));
    }

    [TestMethod]
    public async Task ImagesTabCreatesThePdfAndIsFreeAgainAfterwards()
    {
        using var temp = new TestHost.TempDirectory();
        var images = await CreateImagesAsync(temp.Path);
        string output = Path.Combine(temp.Path, "tab.pdf");

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                await vm.AddImagePathsAsync(images);

                await vm.CreateImagePdfAsync(output);

                Assert.IsFalse(vm.IsImageConverting);
                StringAssert.Contains(vm.ImageStatusText, "3 trang");
            }
            finally { vm.Dispose(); }
        });

        Assert.IsTrue(File.Exists(output));
    }

    private sealed class Synchronous(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
