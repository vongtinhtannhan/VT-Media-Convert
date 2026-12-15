namespace VTMediaConvert.Services;

/// <summary>What joining the listed videos will do, in words for the merge tab.</summary>
public sealed record MergeSummary(TimeSpan Total, bool NeedsReencode, string Text)
{
    public static MergeSummary Describe(IReadOnlyList<MediaProbeResult> probes)
    {
        if (probes.Count < 2)
            return new MergeSummary(TimeSpan.Zero, false, "Thêm ít nhất hai video để ghép.");
        var total = TimeSpan.FromTicks(probes.Sum(p => p.Duration.Ticks));
        bool reencode = !VideoEditService.CanConcatWithoutEncoding(probes);
        string clock = total.ToString(@"hh\:mm\:ss");
        return new MergeSummary(total, reencode, reencode
            ? $"{probes.Count} video, tổng {clock}. Thông số khác nhau nên sẽ mã hóa lại theo khung hình của video đầu tiên (lâu hơn)."
            : $"{probes.Count} video, tổng {clock}. Cùng thông số nên ghép nguyên bản, rất nhanh.");
    }
}
