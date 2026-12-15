using System.IO;

namespace VTMediaConvert.Services;

/// <summary>Single place for the per-user data folders (settings, queue, history, logs).</summary>
internal static class AppPaths
{
    /// <summary>Set by the test run so it never reads or overwrites the user's real data.</summary>
    internal static string? RootOverride { get; set; }

    public static string RoamingDirectory => Resolve(Environment.SpecialFolder.ApplicationData, "Roaming");

    public static string LocalDirectory => Resolve(Environment.SpecialFolder.LocalApplicationData, "Local");

    private static string Resolve(Environment.SpecialFolder folder, string overrideName) => RootOverride is { } root
        ? Path.Combine(root, overrideName)
        : Path.Combine(Environment.GetFolderPath(folder), "VTMediaConvert");
}
