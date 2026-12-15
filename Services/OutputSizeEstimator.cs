using System.Globalization;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>Predicts the output size before converting, when the settings make that possible.</summary>
public static class OutputSizeEstimator
{
    private const double LosslessCompressionRatio = 0.6;

    // Typical LAME VBR rates in kbps for -q:a 0..9.
    private static readonly int[] Mp3VbrKbps = [245, 225, 190, 175, 165, 130, 115, 100, 85, 65];

    /// <returns>Bytes, or null when the size depends on the content (constant quality, stream copy).</returns>
    public static long? Estimate(AudioFileItem item, ConversionPreset preset)
    {
        TimeSpan length = item.SegmentStart is { } start && item.SegmentEnd is { } end && end > start
            ? end - start
            : item.Duration;
        double seconds = length.TotalSeconds;
        if (preset.ChangesSpeed && preset.PlaybackSpeed > 0) seconds /= preset.PlaybackSpeed;
        if (seconds <= 0 || preset.IsStreamCopy) return null;

        if (preset.TargetMediaType == MediaType.Video)
        {
            if (preset.VideoCodec == OutputVideoCodec.Copy) return null;
            if (preset.UseTargetFileSize) return (long)(preset.TargetFileSizeMb * 1_000_000);
            double? video = ParseBitsPerSecond(preset.GetEffectiveVideoBitrate());
            double? audio = ParseBitsPerSecond(preset.GetEffectiveVideoAudioBitrate());
            return video is null || audio is null ? null : (long)Math.Round((video.Value + audio.Value) * seconds / 8);
        }

        if (preset.IsLossless)
        {
            double pcm = PcmBytes(item, preset, seconds);
            return (long)Math.Round(preset.Format == OutputAudioFormat.WAV ? pcm : pcm * LosslessCompressionRatio);
        }

        double? bitsPerSecond = preset.Format == OutputAudioFormat.MP3 && preset.UseVbr
            ? Mp3VbrKbps[Math.Clamp(preset.VbrQuality, 0, Mp3VbrKbps.Length - 1)] * 1000d
            : ParseBitsPerSecond(preset.Bitrate);
        return bitsPerSecond is null ? null : (long)Math.Round(bitsPerSecond.Value * seconds / 8);
    }

    private static double PcmBytes(AudioFileItem item, ConversionPreset preset, double seconds)
    {
        int rate = preset.Resampling switch
        {
            ResampleQuality.CD_44k => 44100,
            ResampleQuality.Studio_48k => 48000,
            ResampleQuality.HiRes_96k => 96000,
            ResampleQuality.HiRes_192k => 192000,
            _ => item.SampleRate > 0 ? item.SampleRate : 44100
        };
        int bits = preset.BitDepth switch
        {
            BitDepthOption.Bits_16 => 16,
            BitDepthOption.Bits_24 => 24,
            BitDepthOption.Bits_32Float => 32,
            // 1-bit DSD and unknown depths come out as ordinary PCM.
            _ => item.BitsPerSample >= 8 ? item.BitsPerSample : 24
        };
        int channels = item.Channels > 0 ? item.Channels : 2;
        return (double)rate * channels * bits / 8 * seconds;
    }

    /// <summary>"320k", "8M" or "8000000"; anything else (such as "Auto") is unknown.</summary>
    private static double? ParseBitsPerSecond(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string value = text.Trim().ToLowerInvariant();
        double multiplier = value[^1] switch { 'k' => 1_000, 'm' => 1_000_000, _ => 1 };
        if (multiplier > 1) value = value[..^1];
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number > 0
            ? number * multiplier
            : null;
    }
}
