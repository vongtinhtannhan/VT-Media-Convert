using System.IO;
using System.Text;

namespace VTMediaConvert.Services;

public static class AppLogService
{
    private static readonly object Gate = new();
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private const int RetainedLogs = 3;
    public static string LogDirectory => AppPaths.LocalDirectory;

    public static void Write(string category, string message, Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                string directory = LogDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "app.log");
                RotateIfNeeded(path);

                string entry = $"[{DateTimeOffset.Now:O}] [{category}] {message}"
                    + (exception == null ? string.Empty : Environment.NewLine + exception)
                    + Environment.NewLine;
                File.AppendAllText(path, entry, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never prevent the application from handling the original error.
        }
    }

    private static void RotateIfNeeded(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < MaxLogBytes) return;

        string oldest = path + "." + RetainedLogs;
        if (File.Exists(oldest)) File.Delete(oldest);
        for (int index = RetainedLogs - 1; index >= 1; index--)
        {
            string current = path + "." + index;
            if (File.Exists(current)) File.Move(current, path + "." + (index + 1));
        }
        File.Move(path, path + ".1");
    }
}
