namespace VTMediaConvert.Models;

public enum ImageRotation { None, Clockwise90, Rotate180, CounterClockwise90 }

public enum CropAspect { Original, Square, Ratio4x3, Ratio16x9, Ratio9x16 }

public enum OverlayPosition { TopLeft, TopRight, BottomLeft, BottomRight, Center }

/// <summary>Changes applied to every picture of a batch: rotate, flip, crop, then resize, then watermark.</summary>
public sealed record ImageEditOptions(
    ImageRotation Rotation,
    bool FlipHorizontal,
    CropAspect Crop,
    string? WatermarkPath,
    OverlayPosition WatermarkPosition,
    double WatermarkOpacity)
{
    public static ImageEditOptions None { get; } =
        new(ImageRotation.None, false, CropAspect.Original, null, OverlayPosition.BottomRight, 0.8);

    /// <summary>True when the output no longer holds everything the source shows.</summary>
    public bool DiscardsContent => Crop != CropAspect.Original || !string.IsNullOrWhiteSpace(WatermarkPath);
}
