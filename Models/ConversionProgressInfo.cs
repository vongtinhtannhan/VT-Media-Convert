namespace VTMediaConvert.Models;

public class ConversionProgressInfo
{
    public double Percentage { get; set; }
    public TimeSpan ProcessedDuration { get; set; }
    public TimeSpan TotalDuration { get; set; }
    public string Speed { get; set; } = string.Empty;
    public string Bitrate { get; set; } = string.Empty;
    public long OutputSizeBytes { get; set; }
}
