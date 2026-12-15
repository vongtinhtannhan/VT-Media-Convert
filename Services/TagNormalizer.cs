using System.Text.RegularExpressions;

namespace VTMediaConvert.Services;

/// <summary>Small helpers that tidy tags for a batch of files.</summary>
public static partial class TagNormalizer
{
    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
        { "a", "an", "the", "of", "and", "or", "in", "on", "at", "to", "for", "by", "with", "vs" };

    [GeneratedRegex(@"^\s*(?:\d{1,3}\s*[-._)]\s*)?(?<artist>.+?)\s+-\s+(?<title>.+?)\s*$")]
    private static partial Regex ArtistTitlePattern();

    /// <summary>"Artist - Title" or "01 - Artist - Title" (no extension) into its parts.</summary>
    public static bool TryParseFileName(string nameWithoutExtension, out string artist, out string title)
    {
        artist = title = string.Empty;
        var match = ArtistTitlePattern().Match(nameWithoutExtension ?? string.Empty);
        if (!match.Success) return false;
        artist = Regex.Replace(match.Groups["artist"].Value, @"\s+", " ").Trim();
        title = Regex.Replace(match.Groups["title"].Value, @"\s+", " ").Trim();
        return artist.Length > 0 && title.Length > 0;
    }

    /// <summary>Capitalises words, leaving short joining words lower-case except at the start.</summary>
    public static string ToTitleCase(string value)
    {
        var words = Regex.Split((value ?? string.Empty).Trim(), @"\s+").Where(w => w.Length > 0).ToArray();
        for (int i = 0; i < words.Length; i++)
        {
            string lower = words[i].ToLowerInvariant();
            words[i] = i > 0 && SmallWords.Contains(lower) ? lower : char.ToUpperInvariant(lower[0]) + lower[1..];
        }
        return string.Join(' ', words);
    }
}
