namespace VTMediaConvert.Services;

/// <summary>Pulls one audio or subtitle track out of a video without re-encoding it.</summary>
public static class MediaExtractionService
{
    /// <summary>Container extension that holds the codec as-is.</summary>
    public static string GetAudioCopyExtension(string codec)
    {
        string c = (codec ?? string.Empty).Trim().ToLowerInvariant();
        if (c.StartsWith("pcm_", StringComparison.Ordinal)) return ".wav";
        return c switch
        {
            "aac" or "alac" => ".m4a",
            "mp3" => ".mp3",
            "mp2" => ".mp2",
            "flac" => ".flac",
            "opus" => ".opus",
            "vorbis" => ".ogg",
            "ac3" => ".ac3",
            "eac3" => ".eac3",
            "dts" => ".dts",
            "truehd" => ".thd",
            _ => ".mka"
        };
    }

    /// <summary>Extension of a subtitle file FFmpeg can write for the codec; null when it cannot (e.g. DVD bitmaps).</summary>
    public static string? GetSubtitleExtension(string codec) =>
        (codec ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "subrip" or "srt" or "mov_text" or "webvtt" or "text" => ".srt",
            "ass" or "ssa" => ".ass",
            "hdmv_pgs_subtitle" => ".sup",
            _ => null
        };

    /// <summary>Arguments without the output path (FfmpegRunner adds it).</summary>
    public static List<string> BuildAudioCopyArguments(string inputPath, int audioOrdinal)
    {
        if (audioOrdinal < 0) throw new ArgumentOutOfRangeException(nameof(audioOrdinal));
        return ["-i", inputPath, "-map", $"0:a:{audioOrdinal}", "-vn", "-sn", "-c:a", "copy"];
    }
}
