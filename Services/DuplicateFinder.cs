using System.IO;
using System.IO.Hashing;

namespace VTMediaConvert.Services;

/// <summary>Finds byte-identical files: size first, then sampled blocks, then a full hash of the survivors.</summary>
public static class DuplicateFinder
{
    private const int Block = 64 * 1024;

    public static List<List<string>> FindGroups(IEnumerable<string> paths, CancellationToken token = default)
    {
        var bySize = new Dictionary<long, List<string>>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) continue;
                if (!bySize.TryGetValue(info.Length, out var list)) bySize[info.Length] = list = [];
                list.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }

        var result = new List<List<string>>();
        foreach (var sameSize in bySize.Values.Where(l => l.Count > 1))
        {
            foreach (var sampled in GroupBy(sameSize, p => Hash(p, sampleOnly: true), token).Where(g => g.Count > 1))
                foreach (var full in GroupBy(sampled, p => Hash(p, sampleOnly: false), token).Where(g => g.Count > 1))
                    result.Add(full);
        }
        return result;
    }

    private static IEnumerable<List<string>> GroupBy(List<string> files, Func<string, ulong?> hash, CancellationToken token)
    {
        var groups = new Dictionary<ulong, List<string>>();
        foreach (string file in files)
        {
            token.ThrowIfCancellationRequested();
            if (hash(file) is not { } h) continue;
            if (!groups.TryGetValue(h, out var list)) groups[h] = list = [];
            list.Add(file);
        }
        return groups.Values;
    }

    private static ulong? Hash(string path, bool sampleOnly)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var hasher = new XxHash64();
            var buffer = new byte[Block];
            if (sampleOnly)
            {
                long length = stream.Length;
                foreach (long offset in new[] { 0L, Math.Max(0, length / 2 - Block / 2), Math.Max(0, length - Block) })
                {
                    stream.Position = offset;
                    int read = stream.Read(buffer, 0, buffer.Length);
                    hasher.Append(buffer.AsSpan(0, read));
                }
            }
            else
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    hasher.Append(buffer.AsSpan(0, read));
            }
            return hasher.GetCurrentHashAsUInt64();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
