using System.Windows;

namespace VTMediaConvert.Helpers;

internal static class DragGesture
{
    /// <summary>True once the pointer has moved farther than Windows allows for a click.</summary>
    public static bool IsDrag(Point pressed, Point current) =>
        Math.Abs(current.X - pressed.X) > SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(current.Y - pressed.Y) > SystemParameters.MinimumVerticalDragDistance;
}
