using System.Windows.Input;

namespace VTMediaConvert.Helpers;

public enum QueueShortcut { AddFiles, AddFolder, SelectAll, RemoveSelected, Start, StartSelected, MoveUp, MoveDown }

/// <summary>Keyboard shortcuts of the audio/video queue.</summary>
internal static class QueueShortcuts
{
    public static QueueShortcut? Match(Key key, ModifierKeys modifiers) => (key, modifiers) switch
    {
        (Key.O, ModifierKeys.Control) => QueueShortcut.AddFiles,
        (Key.O, ModifierKeys.Control | ModifierKeys.Shift) => QueueShortcut.AddFolder,
        (Key.A, ModifierKeys.Control) => QueueShortcut.SelectAll,
        (Key.Delete, ModifierKeys.None) => QueueShortcut.RemoveSelected,
        (Key.Enter, ModifierKeys.Control) => QueueShortcut.Start,
        (Key.Enter, ModifierKeys.Control | ModifierKeys.Shift) => QueueShortcut.StartSelected,
        (Key.Up, ModifierKeys.Control) => QueueShortcut.MoveUp,
        (Key.Down, ModifierKeys.Control) => QueueShortcut.MoveDown,
        _ => null
    };
}
