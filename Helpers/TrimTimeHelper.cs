using System.Globalization;

namespace VTMediaConvert.Helpers;

/// <summary>Định dạng và phân tích thời gian cho trình cắt audio.</summary>
public static class TrimTimeHelper
{
    /// <summary>Định dạng giây thành mm:ss.fff (hoặc h:mm:ss.fff khi ≥ 1 giờ).</summary>
    public static string Format(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}"
            : $"{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    /// <summary>
    /// Nhận "90", "90.5", "1:30", "01:30.250", "1:02:03.5"; chấp nhận dấu phẩy thập phân.
    /// </summary>
    public static bool TryParse(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 3) return false;

        double total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            bool isLast = i == parts.Length - 1;
            string p = parts[i].Trim();
            if (isLast)
            {
                if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) || s < 0)
                    return false;
                total = total * 60 + s;
            }
            else
            {
                if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                    return false;
                total = total * 60 + n;
            }
        }

        if (double.IsNaN(total) || double.IsInfinity(total)) return false;
        seconds = total;
        return true;
    }
}
