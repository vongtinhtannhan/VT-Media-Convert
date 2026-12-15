using System.Globalization;
using System.Text;

namespace VTMediaConvert.Services;

/// <summary>Turns a finished queue into a CSV report (opens cleanly in Excel).</summary>
public static class ConversionReportService
{
    public sealed record Row(string FileName, string SourcePath, string Status, string? OutputPath,
        long SourceBytes, long OutputBytes, string? Error)
    {
        /// <summary>How much smaller the output is, in percent; null when either size is unknown.</summary>
        public double? SavedPercent => SourceBytes > 0 && OutputBytes > 0
            ? (1 - (double)OutputBytes / SourceBytes) * 100
            : null;
    }

    public static string BuildCsv(IEnumerable<Row> rows)
    {
        var sb = new StringBuilder();
        sb.Append("Tên tệp,Nguồn,Trạng thái,Đầu ra,Dung lượng nguồn (byte),Dung lượng đầu ra (byte),Tiết kiệm (%),Lỗi\r\n");
        foreach (var row in rows)
        {
            sb.Append(string.Join(',',
                Escape(row.FileName), Escape(row.SourcePath), Escape(row.Status), Escape(row.OutputPath),
                row.SourceBytes.ToString(CultureInfo.InvariantCulture),
                row.OutputBytes > 0 ? row.OutputBytes.ToString(CultureInfo.InvariantCulture) : string.Empty,
                row.SavedPercent is { } saved ? saved.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty,
                Escape(row.Error)));
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        // Leading = + - @ would run as a formula when the file is opened in Excel.
        if (value[0] is '=' or '+' or '@' || (value[0] == '-' && value.Length > 1 && !char.IsDigit(value[1])))
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
