using System.Windows.Shell;

namespace VTMediaConvert.Helpers;

/// <summary>Decides what the taskbar button shows for the current work.</summary>
internal static class TaskbarProgress
{
    public static (TaskbarItemProgressState State, double Value) From(bool running, bool paused, bool failed, double percent)
    {
        double value = Math.Clamp(percent / 100d, 0, 1);
        if (running)
            return (paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal, value);
        // A finished run with failures stays red until the user looks at the window.
        return failed ? (TaskbarItemProgressState.Error, 1) : (TaskbarItemProgressState.None, 0);
    }
}
