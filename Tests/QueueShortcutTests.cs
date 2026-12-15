using System.IO;
using System.Windows.Input;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class QueueShortcutTests
{
    [TestMethod]
    [DataRow(Key.O, ModifierKeys.Control, QueueShortcut.AddFiles)]
    [DataRow(Key.O, ModifierKeys.Control | ModifierKeys.Shift, QueueShortcut.AddFolder)]
    [DataRow(Key.A, ModifierKeys.Control, QueueShortcut.SelectAll)]
    [DataRow(Key.Delete, ModifierKeys.None, QueueShortcut.RemoveSelected)]
    [DataRow(Key.Enter, ModifierKeys.Control, QueueShortcut.Start)]
    [DataRow(Key.Up, ModifierKeys.Control, QueueShortcut.MoveUp)]
    [DataRow(Key.Down, ModifierKeys.Control, QueueShortcut.MoveDown)]
    public void RecognisesTheQueueShortcuts(Key key, ModifierKeys modifiers, QueueShortcut expected) =>
        Assert.AreEqual(expected, QueueShortcuts.Match(key, modifiers));

    [TestMethod]
    [DataRow(Key.O, ModifierKeys.None)]
    [DataRow(Key.Delete, ModifierKeys.Shift)]
    [DataRow(Key.Enter, ModifierKeys.None)]
    [DataRow(Key.A, ModifierKeys.Control | ModifierKeys.Alt)]
    [DataRow(Key.Up, ModifierKeys.None)]
    public void IgnoresOtherKeys(Key key, ModifierKeys modifiers) =>
        Assert.IsNull(QueueShortcuts.Match(key, modifiers));

    [TestMethod]
    public async Task SelectsMovesAndRemovesRows()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var first = new AudioFileItem { FilePath = Path.Combine(temp.Path, "1.wav") };
                var second = new AudioFileItem { FilePath = Path.Combine(temp.Path, "2.wav") };
                vm.AudioFiles.Add(first);
                vm.AudioFiles.Add(second);

                vm.RunQueueShortcut(QueueShortcut.MoveUp, second);
                Assert.AreSame(second, vm.AudioFiles[0]);

                vm.RunQueueShortcut(QueueShortcut.SelectAll, null);
                Assert.IsTrue(vm.AudioFiles.All(item => item.IsSelected));

                vm.RunQueueShortcut(QueueShortcut.RemoveSelected, null);
                Assert.IsEmpty(vm.AudioFiles);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task IsInactiveOnOtherTabsAndWhileADialogIsOpen()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                Assert.IsTrue(vm.CanUseQueueShortcuts);

                vm.IsTagEditorOpen = true;
                Assert.IsFalse(vm.CanUseQueueShortcuts);
                vm.IsTagEditorOpen = false;

                vm.SelectImageTab();
                Assert.IsFalse(vm.CanUseQueueShortcuts);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
