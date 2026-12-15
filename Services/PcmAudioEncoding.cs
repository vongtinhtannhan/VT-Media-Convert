namespace VTMediaConvert.Services;

internal static class PcmAudioEncoding
{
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
