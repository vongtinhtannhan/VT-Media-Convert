using System.Runtime.InteropServices;

namespace VTMediaConvert.Services;

/// <summary>
/// Stops Windows from sleeping while work is running. The request belongs to the calling
/// thread, so <see cref="Set"/> must always be called from the UI thread.
/// </summary>
internal sealed class KeepAwakeService(Func<uint, uint>? setState = null)
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    private readonly Func<uint, uint> _setState = setState ?? SetThreadExecutionState;
    private bool _busy;

    public void Set(bool busy)
    {
        if (busy == _busy) return;
        _busy = busy;
        _setState(busy ? Continuous | SystemRequired : Continuous);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
