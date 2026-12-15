using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;

namespace VTMediaConvert.ViewModels;

/// <summary>Choices behind the rotate / subtitle / speed / logo section of the video settings.</summary>
public partial class MainViewModel
{
    public IReadOnlyList<Choice<VideoRotation>> VideoRotationChoices { get; } =
    [
        new(VideoRotation.None, "Không xoay"),
        new(VideoRotation.Clockwise90, "Xoay phải 90°"),
        new(VideoRotation.CounterClockwise90, "Xoay trái 90°"),
        new(VideoRotation.Rotate180, "Xoay 180°")
    ];

    [RelayCommand]
    public void ChooseVideoLogo()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh logo (nên dùng PNG nền trong suốt)",
            Filter = "Ảnh|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Tất cả tệp|*.*"
        };
        if (dialog.ShowDialog() == true) CurrentSettings.LogoPath = dialog.FileName;
    }

    [RelayCommand]
    public void ClearVideoLogo() => CurrentSettings.LogoPath = null;
}
