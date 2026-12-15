using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VTMediaConvert.Services.AudioCd;

/// <summary>Source of raw CD-DA sectors (2352 bytes each). Abstracted so ripping logic is testable.</summary>
public interface ICdSectorSource : IDisposable
{
    string Description { get; }
    CdToc ReadToc();
    /// <summary>Raw CD-Text packs, or null when the disc/drive has none.</summary>
    byte[]? ReadCdTextPacks();
    /// <summary>Reads <paramref name="count"/> sectors starting at <paramref name="lba"/> into <paramref name="destination"/>.</summary>
    void ReadSectors(long lba, int count, Span<byte> destination);
}

/// <summary>Reads an audio CD through Windows IOCTLs (IOCTL_CDROM_READ_TOC_EX / IOCTL_CDROM_RAW_READ).</summary>
public sealed class CdDriveReader : ICdSectorSource
{
    private const uint IoctlCdromReadTocEx = 0x00024054;
    private const uint IoctlCdromRawRead = 0x0002403E;
    private const int TrackModeCdda = 2;
    private const byte TocFormatToc = 0x00;
    private const byte TocFormatCdText = 0x05;
    /// <summary>Most drives accept at most 64 KiB per raw read: 27 sectors. 26 keeps a safety margin.</summary>
    public const int MaxSectorsPerRead = 26;

    private readonly SafeFileHandle _handle;

    private CdDriveReader(SafeFileHandle handle, string driveLetter)
    {
        _handle = handle;
        Description = $"Ổ {driveLetter}:";
    }

    public string Description { get; }

    /// <summary>Drive letters (e.g. "E") of every optical drive.</summary>
    public static IReadOnlyList<string> GetOpticalDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name[..1].ToUpperInvariant()).ToList();

    public static CdDriveReader Open(string driveLetter)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Rip CD chỉ hỗ trợ Windows.");
        string letter = driveLetter.Trim().TrimEnd(':', '\\')[..1].ToUpperInvariant();
        var handle = CreateFile($@"\\.\{letter}:", 0x80000000 /* GENERIC_READ */, 0x3 /* SHARE_READ|WRITE */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException($"Không mở được ổ {letter}: ({new Win32Exception(Marshal.GetLastWin32Error()).Message}).");
        return new CdDriveReader(handle, letter);
    }

    public CdToc ReadToc()
    {
        byte[] output = new byte[804]; // CDROM_TOC: 4-byte header + 100 x 8-byte TRACK_DATA
        int read = ReadTocEx(TocFormatToc, output);
        if (read < 12)
            throw new IOException("Không đọc được mục lục (TOC) của đĩa. Đĩa có thể trống hoặc không phải CD.");

        int dataLength = (output[0] << 8 | output[1]) + 2;
        var tracks = new List<CdTocTrack>();
        long? leadOut = null;
        for (int pos = 4; pos + 8 <= Math.Min(read, dataLength); pos += 8)
        {
            byte control = (byte)(output[pos + 1] & 0x0F); // TRACK_DATA: Control is the low nibble
            int number = output[pos + 2];
            long lba = output[pos + 4] << 24 | output[pos + 5] << 16 | output[pos + 6] << 8 | output[pos + 7];
            if (number == 0xAA) leadOut = lba;
            else if (number is >= 1 and <= 99) tracks.Add(new CdTocTrack(number, lba, (control & 0x04) == 0));
        }
        if (tracks.Count == 0 || leadOut is null)
            throw new IOException("Mục lục đĩa không hợp lệ.");
        return new CdToc(tracks, leadOut.Value);
    }

    public byte[]? ReadCdTextPacks()
    {
        byte[] output = new byte[4 + 18 * 2048];
        int read;
        try { read = ReadTocEx(TocFormatCdText, output); }
        catch (IOException) { return null; } // Most drives/discs simply have no CD-Text.
        if (read <= 4) return null;
        int length = Math.Min(read, (output[0] << 8 | output[1]) + 2);
        return length > 4 ? output.AsSpan(4, length - 4).ToArray() : null;
    }

    public void ReadSectors(long lba, int count, Span<byte> destination)
    {
        if (count <= 0) return;
        if (destination.Length < count * CdToc.SectorBytes)
            throw new ArgumentException("Bộ đệm quá nhỏ.", nameof(destination));
        // RAW_READ_INFO { LARGE_INTEGER DiskOffset; ULONG SectorCount; TRACK_MODE_TYPE TrackMode; }
        Span<byte> info = stackalloc byte[16];
        BitConverter.TryWriteBytes(info[0..8], lba * 2048); // DiskOffset is expressed in 2048-byte units
        BitConverter.TryWriteBytes(info[8..12], count);
        BitConverter.TryWriteBytes(info[12..16], TrackModeCdda);
        unsafe
        {
            fixed (byte* input = info)
            fixed (byte* output = destination)
            {
                if (!DeviceIoControl(_handle, IoctlCdromRawRead, input, 16, output, count * CdToc.SectorBytes, out int returned, IntPtr.Zero))
                    throw new IOException($"Lỗi đọc sector {lba}–{lba + count - 1}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                if (returned < count * CdToc.SectorBytes)
                    throw new IOException($"Ổ đĩa trả về thiếu dữ liệu ở sector {lba}.");
            }
        }
    }

    private int ReadTocEx(byte format, byte[] output)
    {
        // CDROM_READ_TOC_EX: Format:4 | Reserved:3 | Msf:1, SessionTrack, Reserved2, Reserved3. Msf = 0 -> LBA addresses.
        Span<byte> request = stackalloc byte[4];
        request[0] = format;
        request[1] = format == TocFormatToc ? (byte)1 : (byte)0;
        unsafe
        {
            fixed (byte* input = request)
            fixed (byte* buffer = output)
            {
                if (!DeviceIoControl(_handle, IoctlCdromReadTocEx, input, 4, buffer, output.Length, out int returned, IntPtr.Zero))
                    throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return returned;
            }
        }
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint code, byte* inBuffer, int inSize,
        byte* outBuffer, int outSize, out int bytesReturned, IntPtr overlapped);
}
