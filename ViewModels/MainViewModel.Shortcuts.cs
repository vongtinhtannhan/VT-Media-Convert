using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    /// <summary>Only on the audio/video queue, and never behind an open panel or dialog.</summary>
    public bool CanUseQueueShortcuts => IsStandardQueueTab && !IsCustomSettingsOpen && !IsTagEditorOpen &&
        !IsConversionModalOpen && !IsWaveformTrimmerOpen && !IsSourceInfoOpen && !IsSpectrogramModalOpen &&
        !IsVideoPreviewOpen && !IsShutdownPending;

    /// <param name="focused">The row that has keyboard focus, used for reordering.</param>
    public void RunQueueShortcut(QueueShortcut shortcut, AudioFileItem? focused)
    {
        var ticked = ActiveQueueItems.Where(item => item.IsSelected).Take(2).ToList();
        var target = focused ?? (ticked.Count == 1 ? ticked[0] : null);
        switch (shortcut)
        {
            case QueueShortcut.AddFiles: AddFilesCommand.Execute(null); break;
            case QueueShortcut.AddFolder: AddFolderCommand.Execute(null); break;
            case QueueShortcut.SelectAll: SelectAll(); break;
            case QueueShortcut.RemoveSelected: RemoveSelected(); break;
            case QueueShortcut.Start: StartConversionCommand.Execute(null); break;
            case QueueShortcut.StartSelected: StartSelectedConversionCommand.Execute(null); break;
            case QueueShortcut.MoveUp: MoveItemUp(target); break;
            case QueueShortcut.MoveDown: MoveItemDown(target); break;
        }
    }
}
