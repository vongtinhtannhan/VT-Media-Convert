using System.Buffers.Binary;
using System.IO;

namespace VTMediaConvert.Services;

internal static class WavInputRepair
{
    internal static async Task<string?> CreateRepairedCopyAsync(string sourcePath, CancellationToken cancellationToken)
    {
        if (!string.Equals(Path.GetExtension(sourcePath), ".wav", StringComparison.OrdinalIgnoreCase))
            return null;

        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, useAsync: true);
        if (!HasEmptyTrailingList(source, cancellationToken))
            return null;

        string repairedPath = Path.Combine(Path.GetTempPath(), $"vt-wav-{Guid.NewGuid():N}.wav");
        bool created = false;
        try
        {
            await using var repaired = new FileStream(repairedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true);
            created = true;
            source.Position = 0;
            await source.CopyToAsync(repaired, cancellationToken);
            repaired.SetLength(repaired.Length - 8);
            repaired.Position = 4;
            byte[] riffSize = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(riffSize, (uint)(repaired.Length - 8));
            await repaired.WriteAsync(riffSize, cancellationToken);
            return repairedPath;
        }
        catch
        {
            if (created)
            {
                try { File.Delete(repairedPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static bool HasEmptyTrailingList(Stream source, CancellationToken cancellationToken)
    {
        long trailingChunk = source.Length - 8;
        if (trailingChunk < 12 || trailingChunk > uint.MaxValue)
            return false;

        Span<byte> header = stackalloc byte[12];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) != trailingChunk)
            return false;

        Span<byte> chunk = header[..8];
        source.Position = trailingChunk;
        source.ReadExactly(chunk);
        if (!chunk[..4].SequenceEqual("LIST"u8) || BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]) != 0)
            return false;

        // Confirm the trailing bytes are a chunk header outside the audio payload.
        source.Position = 12;
        bool hasFormat = false;
        bool hasAudio = false;
        while (source.Position + chunk.Length <= trailingChunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.ReadExactly(chunk);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            hasFormat |= chunk[..4].SequenceEqual("fmt "u8) && size >= 16;
            hasAudio |= chunk[..4].SequenceEqual("data"u8) && size > 0;
            source.Position += (long)size + (size & 1);
        }

        return source.Position == trailingChunk && hasFormat && hasAudio;
    }
}
