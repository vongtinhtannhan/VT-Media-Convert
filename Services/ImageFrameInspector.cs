using System.Buffers.Binary;
using System.IO;

namespace VTMediaConvert.Services;

/// <summary>
/// Tells whether an image holds more than one picture (GIF, APNG, animated WebP or AVIF,
/// multi-page TIFF, any HEIC/HEIF).
/// The image converter writes a single frame, so such a source must not be deleted afterwards.
/// </summary>
internal static class ImageFrameInspector
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Looks at the file content, not the extension. Every GIF counts as multi-frame. A file that
    /// exists but cannot be inspected also returns true: keeping a source is always the safe answer.
    /// </summary>
    public static bool MayHaveMultipleFrames(string path)
    {
        if (Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)) return true;
        if (HeicDecoder.IsHeif(path)) return true; // bursts, depth maps and Live Photo data live inside
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read < header.Length) return false;

            if (header.StartsWith("GIF8"u8)) return true;
            if (header[4..8].SequenceEqual("ftyp"u8)) return IsImageSequence(stream, header);
            if (header.StartsWith(PngSignature)) return IsAnimatedPng(stream);
            if (header.StartsWith("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8)) return IsAnimatedWebP(stream);
            if (header.StartsWith("II"u8) || header.StartsWith("MM"u8)) return IsMultiPageTiff(stream, header);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogService.Write("SourceCleanup", $"Không kiểm tra được số khung hình của '{path}'; giữ lại file gốc.", ex);
            return true;
        }
    }

    /// <summary>An animated PNG declares an acTL chunk before its first image data chunk.</summary>
    private static bool IsAnimatedPng(Stream stream)
    {
        Span<byte> chunk = stackalloc byte[8];
        long position = PngSignature.Length;
        while (position + chunk.Length <= stream.Length)
        {
            stream.Position = position;
            stream.ReadExactly(chunk);
            if (chunk[4..].SequenceEqual("acTL"u8)) return true;
            if (chunk[4..].SequenceEqual("IDAT"u8)) return false;
            position += 12L + BinaryPrimitives.ReadUInt32BigEndian(chunk); // length + type + data + CRC
        }
        return false;
    }

    /// <summary>An animated AVIF lists the "avis" (image sequence) brand in its first box.</summary>
    private static bool IsImageSequence(Stream stream, ReadOnlySpan<byte> header)
    {
        int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header), 512);
        if (size < 12) return true; // not a layout we understand: keep the file
        var box = new byte[size];
        stream.Position = 0;
        stream.ReadExactly(box);
        for (int offset = 8; offset + 4 <= box.Length; offset += 4)
        {
            var brand = box.AsSpan(offset, 4);
            if (brand.SequenceEqual("avis"u8) || brand.SequenceEqual("msf1"u8)) return true;
        }
        return false;
    }

    private static bool IsAnimatedWebP(Stream stream)
    {
        Span<byte> chunk = stackalloc byte[8];
        long position = 12;
        while (position + chunk.Length <= stream.Length)
        {
            stream.Position = position;
            stream.ReadExactly(chunk);
            if (chunk[..4].SequenceEqual("ANIM"u8) || chunk[..4].SequenceEqual("ANMF"u8)) return true;
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            position += 8L + length + (length & 1); // chunks are padded to an even size
        }
        return false;
    }

    /// <summary>A TIFF has several pictures when its first image directory points to another one.</summary>
    private static bool IsMultiPageTiff(Stream stream, ReadOnlySpan<byte> header)
    {
        bool little = header[0] == (byte)'I';
        ushort version = little ? BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) : BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
        if (version == 43) return true; // BigTIFF is not parsed here: keep it.
        if (version != 42) return false;

        uint directory = little ? BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) : BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        Span<byte> value = stackalloc byte[4];
        stream.Position = directory;
        stream.ReadExactly(value[..2]);
        ushort entries = little ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);
        stream.Position = directory + 2L + entries * 12L;
        stream.ReadExactly(value);
        return BinaryPrimitives.ReadUInt32LittleEndian(value) != 0; // zero in either byte order
    }
}
