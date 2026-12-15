using VTMediaConvert.Models;

namespace VTMediaConvert.ViewModels;

/// <summary>A preset chosen for single queue rows; the queue already prefers it over the common one.</summary>
public partial class MainViewModel
{
    /// <summary>Presets that make sense for this row (video rows also offer audio extraction).</summary>
    public IReadOnlyList<ConversionPreset> GetPresetsFor(AudioFileItem item) =>
        Presets.Where(p => item.IsVideo
            ? p.TargetMediaType == MediaType.Video || p.IsAudioExtraction
            : p.TargetMediaType == MediaType.Audio && !p.IsAudioExtraction).ToList();

    /// <summary>
    /// Gives a copy of <paramref name="preset"/> to the ticked rows; null returns them to the common
    /// preset. A right-clicked row that is not ticked is changed on its own.
    /// </summary>
    public void ApplyPresetToSelected(ConversionPreset? preset, AudioFileItem? clicked = null)
    {
        var targets = clicked is { IsSelected: false }
            ? [clicked]
            : ActiveQueueItems.Where(item => item.IsSelected).ToList();

        int changed = 0;
        _holdEstimates = true;
        foreach (var item in targets)
        {
            if (item.Status == ConversionStatus.Converting) continue;
            item.PresetOverride = preset?.Clone();
            // A finished row has to run again to be produced with the new settings.
            if (item.Status != ConversionStatus.Ready)
            {
                item.Status = ConversionStatus.Ready;
                item.Progress = 0;
                item.ErrorMessage = null;
            }
            changed++;
        }
        _holdEstimates = false;
        RefreshOutputEstimates();

        if (changed > 0)
            StatusSummaryText = preset is null
                ? $"{changed} tệp dùng lại preset chung."
                : $"{changed} tệp dùng preset riêng “{preset.Name}”.";
    }
}
