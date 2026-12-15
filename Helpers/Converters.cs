using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VTMediaConvert.Models;

namespace VTMediaConvert.Helpers;

public class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ConversionStatus status)
        {
            return status switch
            {
                ConversionStatus.Ready => new SolidColorBrush(Color.FromRgb(148, 163, 184)),       // Slate-400
                ConversionStatus.Converting => new SolidColorBrush(Color.FromRgb(56, 189, 248)),   // Sky-400
                ConversionStatus.Completed => new SolidColorBrush(Color.FromRgb(34, 197, 94)),     // Green-500
                ConversionStatus.Failed => new SolidColorBrush(Color.FromRgb(239, 68, 68)),        // Red-500
                ConversionStatus.Cancelled => new SolidColorBrush(Color.FromRgb(249, 115, 22)),    // Orange-500
                _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
            };
        }
        return new SolidColorBrush(Colors.Gray);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class StatusToBadgeBackgroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ConversionStatus status)
        {
            return status switch
            {
                ConversionStatus.Ready => new SolidColorBrush(Color.FromArgb(40, 148, 163, 184)),
                ConversionStatus.Converting => new SolidColorBrush(Color.FromArgb(50, 56, 189, 248)),
                ConversionStatus.Completed => new SolidColorBrush(Color.FromArgb(50, 34, 197, 94)),
                ConversionStatus.Failed => new SolidColorBrush(Color.FromArgb(50, 239, 68, 68)),
                ConversionStatus.Cancelled => new SolidColorBrush(Color.FromArgb(50, 249, 115, 22)),
                _ => new SolidColorBrush(Color.FromArgb(30, 255, 255, 255))
            };
        }
        return new SolidColorBrush(Colors.Transparent);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class InverseBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b) return !b;
        return true;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b) return !b;
        return false;
    }
}

public class BooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool flag && flag;
        bool invert = parameter?.ToString()?.Equals("invert", StringComparison.OrdinalIgnoreCase) == true;
        if (invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class EnumToDisplayNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is BitDepthOption bitDepth)
        {
            return bitDepth switch
            {
                BitDepthOption.Original => "Giữ nguyên gốc",
                BitDepthOption.Bits_16 => "16-bit (Chuẩn CD)",
                BitDepthOption.Bits_24 => "24-bit (Hi-Res)",
                BitDepthOption.Bits_32Float => "32-bit Float",
                _ => bitDepth.ToString()
            };
        }

        if (value is ResampleQuality resample)
        {
            return resample switch
            {
                ResampleQuality.None => "Giữ nguyên gốc",
                ResampleQuality.CD_44k => "44.1 kHz (CD)",
                ResampleQuality.Studio_48k => "48.0 kHz",
                ResampleQuality.HiRes_96k => "96.0 kHz",
                ResampleQuality.HiRes_192k => "192.0 kHz",
                _ => resample.ToString()
            };
        }

        if (value is OutputVideoCodec vCodec)
        {
            return vCodec switch
            {
                OutputVideoCodec.H264 => "H.264 / AVC (Phổ thông)",
                OutputVideoCodec.HEVC_H265 => "H.265 / HEVC (Siêu nén)",
                OutputVideoCodec.AV1 => "AV1 (Đỉnh cao tương lai)",
                OutputVideoCodec.VP9 => "VP9 (Chuẩn Web/YouTube)",
                OutputVideoCodec.Copy => "Stream Copy (Không nén lại)",
                _ => vCodec.ToString()
            };
        }

        if (value is VideoContainer vContainer)
        {
            return vContainer switch
            {
                VideoContainer.MP4 => "MP4 (.mp4)",
                VideoContainer.MKV => "MKV (.mkv)",
                VideoContainer.WebM => "WebM (.webm)",
                VideoContainer.MOV => "QuickTime (.mov)",
                _ => vContainer.ToString()
            };
        }

        if (value is NoiseReductionLevel noise)
        {
            return noise switch
            {
                NoiseReductionLevel.Off => "Tắt",
                NoiseReductionLevel.Light => "Nhẹ (giữ chi tiết)",
                NoiseReductionLevel.Medium => "Vừa (băng cassette)",
                NoiseReductionLevel.Strong => "Mạnh (nhiễu nhiều)",
                _ => noise.ToString()
            };
        }

        if (value is DeinterlaceMode deinterlace)
        {
            return deinterlace switch
            {
                DeinterlaceMode.Off => "Tắt",
                DeinterlaceMode.Auto => "Tự động (chỉ khung hình xen kẽ)",
                DeinterlaceMode.Always => "Luôn khử xen kẽ",
                _ => deinterlace.ToString()
            };
        }

        if (value is VideoResolution vRes)
        {
            return vRes switch
            {
                VideoResolution.Original => "Giữ nguyên gốc",
                VideoResolution.Res_4K => "4K Ultra HD (2160p)",
                VideoResolution.Res_2K => "2K Quad HD (1440p)",
                VideoResolution.Res_1080p => "1080p Full HD",
                VideoResolution.Res_720p => "720p HD",
                VideoResolution.Res_480p => "480p SD",
                _ => vRes.ToString()
            };
        }

        return value?.ToString() ?? string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class FormatToBadgeBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string text = value?.ToString()?.ToUpperInvariant() ?? string.Empty;
        if (text.Contains("DSD") || text.Contains("DSF") || text.Contains("DFF"))
            return new SolidColorBrush(Color.FromRgb(245, 158, 11)); // Gold
        if (text.Contains("FLAC"))
            return new SolidColorBrush(Color.FromRgb(0, 255, 135)); // Neon Emerald
        if (text.Contains("WAV") || text.Contains("ALAC") || text.Contains("AIFF"))
            return new SolidColorBrush(Color.FromRgb(0, 245, 255)); // Studio Cyan
        return new SolidColorBrush(Color.FromRgb(167, 139, 250)); // Violet
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class FormatToBadgeBackgroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string text = value?.ToString()?.ToUpperInvariant() ?? string.Empty;
        if (text.Contains("DSD") || text.Contains("DSF") || text.Contains("DFF"))
            return new SolidColorBrush(Color.FromArgb(40, 245, 158, 11));
        if (text.Contains("FLAC"))
            return new SolidColorBrush(Color.FromArgb(35, 0, 255, 135));
        if (text.Contains("WAV") || text.Contains("ALAC") || text.Contains("AIFF"))
            return new SolidColorBrush(Color.FromArgb(35, 0, 245, 255));
        return new SolidColorBrush(Color.FromArgb(35, 167, 139, 250));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasValue = value switch
        {
            string s => !string.IsNullOrWhiteSpace(s),
            null => false,
            _ => true
        };
        bool invert = parameter?.ToString()?.Equals("invert", StringComparison.OrdinalIgnoreCase) == true;
        if (invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class DiscRipModeToDisplayNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DiscRipMode mode)
        {
            return mode switch
            {
                DiscRipMode.RemuxLossless => "Remux Lossless (Copy gốc MKV/MP4 - 0 mất chất lượng)",
                DiscRipMode.Transcode => "Nén lại MP4 / MKV (Tiết kiệm dung lượng, GPU)",
                DiscRipMode.AudioExtraction => "Bóc tách Nhạc / Soundtrack (FLAC / MP3 / WAV)",
                _ => mode.ToString()
            };
        }
        return value?.ToString() ?? string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}
