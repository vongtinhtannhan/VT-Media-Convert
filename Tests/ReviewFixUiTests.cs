using System.IO;
using System.Windows;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ReviewFixUiTests
{
    [TestMethod]
    public async Task ALaterSuccessDoesNotHideAnUnseenFailure()
    {
        using var temp = new TestHost.TempDirectory();
        string good = Path.Combine(temp.Path, "tốt.png");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=red:s=32x32", "-frames:v", "1", "-y", good]);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.VideoTools.IsVideoToolBusy = true; // something else keeps running meanwhile

                vm.ImageFiles.Add(new ImageFileItem { FilePath = Path.Combine(temp.Path, "mất.png") });
                await vm.CreateImagePdfAsync(Path.Combine(temp.Path, "lỗi.pdf"));
                Assert.IsTrue(vm.HasUnseenFailure);

                vm.ImageFiles.Clear();
                vm.ImageFiles.Add(new ImageFileItem { FilePath = good });
                await vm.CreateImagePdfAsync(Path.Combine(temp.Path, "được.pdf"));
                vm.VideoTools.IsVideoToolBusy = false;
                Assert.IsTrue(vm.HasUnseenFailure);

                vm.IsAudioEditing = true; // a new run from idle starts clean
                Assert.IsFalse(vm.HasUnseenFailure);
                vm.IsAudioEditing = false;
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public void ATremblingClickIsNotADrag()
    {
        var pressed = new Point(100, 100);

        Assert.IsFalse(DragGesture.IsDrag(pressed, new Point(101, 101)));
        Assert.IsTrue(DragGesture.IsDrag(pressed, new Point(100, 100 + SystemParameters.MinimumVerticalDragDistance + 1)));
        Assert.IsTrue(DragGesture.IsDrag(pressed, new Point(100 - SystemParameters.MinimumHorizontalDragDistance - 1, 100)));
    }
}
