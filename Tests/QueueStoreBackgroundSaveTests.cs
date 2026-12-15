using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class QueueStoreBackgroundSaveTests
{
    private static AudioFileItem Item(string name) => new() { FilePath = Path.Combine(@"C:\in", name), FileName = name };

    private static string NewPath() => Path.Combine(Path.GetTempPath(), "vtmc-queue-" + Guid.NewGuid().ToString("N"), "queue.json");

    [TestMethod]
    public void BackgroundSave_WritesLatestSnapshot()
    {
        string path = NewPath();
        try
        {
            var store = new ConversionQueueStore(path);
            store.SaveInBackground(new[] { Item("a.wav") }, null, @"C:\out", "{OriginalName}", false, false);
            store.SaveInBackground(new[] { Item("a.wav"), Item("b.wav") }, null, @"C:\out", "{OriginalName}", false, false)
                .Wait(TimeSpan.FromSeconds(10));
            store.Flush(TimeSpan.FromSeconds(10));

            Assert.AreEqual(2, store.Load()!.Items.Count);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [TestMethod]
    public void ClearAfterBackgroundSave_IsNotUndoneByThePendingWrite()
    {
        string path = NewPath();
        try
        {
            var store = new ConversionQueueStore(path);
            var items = Enumerable.Range(0, 2000).Select(i => Item($"t{i}.wav")).ToList();
            var pending = store.SaveInBackground(items, null, @"C:\out", "{OriginalName}", false, false);
            store.Clear();
            pending.Wait(TimeSpan.FromSeconds(10));
            store.Flush(TimeSpan.FromSeconds(10));

            Assert.IsFalse(File.Exists(path), "An older background snapshot must not resurrect a cleared queue.");
        }
        finally
        {
            string dir = Path.GetDirectoryName(path)!;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void SyncSaveAfterBackgroundSave_WinsEvenIfBackgroundFinishesLater()
    {
        string path = NewPath();
        try
        {
            var store = new ConversionQueueStore(path);
            var many = Enumerable.Range(0, 2000).Select(i => Item($"t{i}.wav")).ToList();
            var pending = store.SaveInBackground(many, null, @"C:\out", "{OriginalName}", false, false);
            store.Save(new[] { Item("only.wav") }, null, @"C:\out", "{OriginalName}", false, false);
            pending.Wait(TimeSpan.FromSeconds(10));
            store.Flush(TimeSpan.FromSeconds(10));

            Assert.AreEqual(1, store.Load()!.Items.Count);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }
}
