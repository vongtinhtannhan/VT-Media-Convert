using System.IO;

namespace VTMediaConvert.Services;

/// <summary>
/// Command line: <c>VTMediaConvert.exe [--start] [file|folder ...]</c>.
/// Paths are added to the conversion queue; <c>--start</c> then converts them with the current settings.
/// Used by Explorer ("Open with", drag onto the exe/shortcut, right-click menu) and by scripts.
/// </summary>
public sealed record CommandLineOptions(IReadOnlyList<string> Paths, bool StartConversion, bool ShowHelp, IReadOnlyList<string> MissingPaths,
    string? PresetName = null, string? OutputDirectory = null)
{
    public static readonly CommandLineOptions Empty = new([], false, false, []);

    public bool HasWork => Paths.Count > 0 || StartConversion || PresetName is not null || OutputDirectory is not null;

    public const string HelpText =
        "Cách dùng: VTMediaConvert.exe [--start] [--preset \"tên\"] [--output \"thư mục\"] [tệp hoặc thư mục ...]\n\n" +
        "  tệp/thư mục   Thêm vào hàng đợi chuyển đổi (ảnh sẽ vào tab Ảnh).\n" +
        "  --start       Chuyển đổi ngay các tệp vừa truyền (không kèm tệp: cả hàng đợi).\n" +
        "  --preset TÊN  Chọn preset theo tên (không phân biệt hoa thường) trước khi chuyển đổi.\n" +
        "  --output DIR  Đặt thư mục đầu ra.\n" +
        "  --help, /?    Hiện hướng dẫn này.\n\n" +
        "Nếu ứng dụng đang mở, các tệp được chuyển sang cửa sổ hiện có.";

    public static CommandLineOptions Parse(IEnumerable<string> args, string? workingDirectory = null)
    {
        var paths = new List<string>();
        var missing = new List<string>();
        bool start = false, help = false;
        string? presetName = null, outputDirectory = null;
        var list = args.ToList();
        for (int index = 0; index < list.Count; index++)
        {
            string arg = list[index].Trim().Trim('"');
            if (arg.Length == 0) continue;

            string lowered = arg.ToLowerInvariant();
            string? optionValue = null;
            string? optionName = null;
            foreach (string name in new[] { "--preset", "--output" })
            {
                if (lowered == name)
                {
                    optionName = name;
                    if (index + 1 < list.Count) optionValue = list[++index].Trim().Trim('"');
                }
                else if (lowered.StartsWith(name + "=", StringComparison.Ordinal))
                {
                    optionName = name;
                    optionValue = arg[(name.Length + 1)..].Trim().Trim('"');
                }
            }
            if (optionName is not null)
            {
                if (!string.IsNullOrWhiteSpace(optionValue))
                {
                    if (optionName == "--preset") presetName = optionValue; else outputDirectory = optionValue;
                }
                continue;
            }
            switch (arg.ToLowerInvariant())
            {
                case "--start" or "/start" or "-s":
                    start = true;
                    continue;
                case "--help" or "-h" or "/?" or "/help":
                    help = true;
                    continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal)) continue; // Unknown option: ignore.

            string full;
            try { full = Path.GetFullPath(arg, workingDirectory ?? Environment.CurrentDirectory); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                missing.Add(arg);
                continue;
            }
            if (File.Exists(full) || Directory.Exists(full))
            {
                if (!paths.Contains(full, StringComparer.OrdinalIgnoreCase)) paths.Add(full);
            }
            else
            {
                missing.Add(arg);
            }
        }
        return new CommandLineOptions(paths, start, help, missing, presetName, outputDirectory);
    }

    /// <summary>Serialized form sent to an already running instance (one argument per line, cwd first).</summary>
    public static string Serialize(IEnumerable<string> args, string workingDirectory) =>
        string.Join('\n', new[] { workingDirectory }.Concat(args.Select(a => a.Replace('\n', ' '))));

    public static CommandLineOptions Deserialize(string payload)
    {
        var lines = payload.Split('\n');
        return lines.Length == 0 ? Empty : Parse(lines.Skip(1), lines[0]);
    }
}
