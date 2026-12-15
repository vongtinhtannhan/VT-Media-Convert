using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;

namespace VTMediaConvert.ViewModels;

public sealed record Choice<T>(T Value, string Label);

/// <summary>Rotate, flip, crop and watermark settings of the Images tab. Not saved between launches.</summary>
public partial class MainViewModel
{
    [ObservableProperty] private ImageRotation _selectedImageRotation = ImageRotation.None;
    [ObservableProperty] private bool _flipImageHorizontal;
    [ObservableProperty] private CropAspect _selectedImageCrop = CropAspect.Original;
    [ObservableProperty] private OverlayPosition _selectedWatermarkPosition = OverlayPosition.BottomRight;
    [ObservableProperty] private double _watermarkOpacity = 0.8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWatermark), nameof(WatermarkName))]
    private string? _watermarkPath;

    public bool HasWatermark => !string.IsNullOrWhiteSpace(WatermarkPath);
    public string WatermarkName => HasWatermark ? Path.GetFileName(WatermarkPath!) : "Chưa chọn ảnh watermark";

    public IReadOnlyList<Choice<ImageRotation>> ImageRotationChoices { get; } =
    [
        new(ImageRotation.None, "Không xoay"),
        new(ImageRotation.Clockwise90, "Xoay phải 90°"),
        new(ImageRotation.CounterClockwise90, "Xoay trái 90°"),
        new(ImageRotation.Rotate180, "Xoay 180°")
    ];

    public IReadOnlyList<Choice<CropAspect>> ImageCropChoices { get; } =
    [
        new(CropAspect.Original, "Giữ nguyên khung"),
        new(CropAspect.Square, "Vuông 1:1"),
        new(CropAspect.Ratio4x3, "Ngang 4:3"),
        new(CropAspect.Ratio16x9, "Ngang 16:9"),
        new(CropAspect.Ratio9x16, "Dọc 9:16")
    ];

    public IReadOnlyList<Choice<OverlayPosition>> WatermarkPositionChoices { get; } =
    [
        new(OverlayPosition.BottomRight, "Dưới phải"),
        new(OverlayPosition.BottomLeft, "Dưới trái"),
        new(OverlayPosition.TopRight, "Trên phải"),
        new(OverlayPosition.TopLeft, "Trên trái"),
        new(OverlayPosition.Center, "Giữa ảnh")
    ];

    private ImageEditOptions CurrentImageEdits() => new(SelectedImageRotation, FlipImageHorizontal, SelectedImageCrop,
        WatermarkPath, SelectedWatermarkPosition, WatermarkOpacity);

    [RelayCommand]
    public void ChooseWatermark()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh làm watermark (nên dùng PNG nền trong suốt)",
            Filter = "Ảnh|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Tất cả tệp|*.*"
        };
        if (dialog.ShowDialog() == true) WatermarkPath = dialog.FileName;
    }

    [RelayCommand]
    public void ClearWatermark() => WatermarkPath = null;
}
