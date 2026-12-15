using CommunityToolkit.Mvvm.ComponentModel;
using VTMediaConvert.Helpers;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>Estimated output size per row and for the visible queue.</summary>
public partial class MainViewModel
{
    [ObservableProperty]
    private string _outputEstimateSummary = string.Empty;

    // Set while many rows change at once, so the whole queue is not recalculated per row.
    private bool _holdEstimates;

    private void RefreshOutputEstimates()
    {
        if (_holdEstimates || CurrentSettings is not { } common) return;
        long total = 0;
        int known = 0, count = 0;
        foreach (var item in ActiveQueueItems)
        {
            count++;
            long? bytes = OutputSizeEstimator.Estimate(item, item.PresetOverride ?? common);
            item.OutputEstimateText = bytes is { } size ? "≈ " + FormatHelpers.FormatFileSize(size) : "—";
            if (bytes is not { } value) continue;
            total += value;
            known++;
        }

        OutputEstimateSummary = !IsStandardQueueTab || known == 0 ? string.Empty
            : $"  •  Đầu ra ≈ {FormatHelpers.FormatFileSize(total)}" +
              (known < count ? $" ({known}/{count} tệp ước tính được)" : string.Empty);
    }
}
