namespace VTMediaConvert.Services;

internal static class PcmAudioEncoding
{
    /// <summary>
    /// A plain WAV header cannot describe more than 4 GB. RF64 can, but reserving room for it adds a chunk that some
    /// old devices do not expect, so it is only asked for when the file may get that large (or its size is unknown).
    /// </summary>
    internal static string[] GetLargeWavArguments(TimeSpan duration, int sampleRate, int channels)
    {
        const int widestSample = 8; // 64-bit float, the most this app writes
        double bytes = duration.TotalSeconds * (sampleRate > 0 ? sampleRate : 192000) * (channels > 0 ? channels : 8) * widestSample;
        return duration > TimeSpan.Zero && bytes < uint.MaxValue ? [] : ["-rf64", "auto"];
    }

    internal static string GetWavCodec(int bitsPerSample, string? sourceCodec = null) => sourceCodec switch
    {
        "pcm_u8" or "pcm_s8" => "pcm_u8",
        "pcm_s16le" or "pcm_s16be" or "pcm_u16le" or "pcm_u16be" => "pcm_s16le",
        "pcm_s24le" or "pcm_s24be" or "pcm_u24le" or "pcm_u24be" => "pcm_s24le",
        "pcm_s32le" or "pcm_s32be" or "pcm_u32le" or "pcm_u32be" => "pcm_s32le",
        "pcm_f32le" or "pcm_f32be" => "pcm_f32le",
        "pcm_f64le" or "pcm_f64be" => "pcm_f64le",
        _ => bitsPerSample switch
        {
            > 32 => "pcm_f64le",
            > 24 => "pcm_s32le",
            > 16 => "pcm_s24le",
            > 8 => "pcm_s16le",
            > 0 => "pcm_u8",
            // Unknown precision must not silently truncate a Hi-Res source.
            _ => "pcm_f64le"
        }
    };
}
