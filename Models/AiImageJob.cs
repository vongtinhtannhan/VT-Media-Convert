using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public sealed record AiImagePreset(string Name, string ModelName);

public sealed record AiImageSettings(AiImagePreset Preset, int Scale, ImageOutputFormat Format);

public sealed partial class AiImageJob(string filePath, AiImageSettings settings, int width, int height) : ObservableObject
{
    public string FilePath { get; } = filePath;
    public string FileName => Path.GetFileName(FilePath);
    public int Width { get; } = width;
    public int Height { get; } = height;
    public AiImageSettings Settings { get; } = settings;
    public string PresetText => $"{Settings.Preset.Name} · {Settings.Scale}× · {Settings.Format}";
    public string SizeText => $"{Width} × {Height} → {Width * Settings.Scale} × {Height * Settings.Scale}";

    [ObservableProperty] private ImageConversionStatus _status;
    [ObservableProperty] private string _statusText = "Đang chờ";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string? _outputFilePath;
}
