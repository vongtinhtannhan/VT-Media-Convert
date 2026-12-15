using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VTMediaConvert.Services;

/// <summary>Suspends/resumes every active FFmpeg process as one queue-level pause operation.</summary>
internal sealed class FfmpegProcessPauseCoordinator
{
    private readonly object _sync = new();
    private readonly HashSet<Process> _processes = new();
    private readonly Action<Process> _suspend;
    private readonly Action<Process> _resume;
    private bool _isPaused;

    internal FfmpegProcessPauseCoordinator(Action<Process>? suspend = null, Action<Process>? resume = null)
    {
        _suspend = suspend ?? SuspendProcess;
        _resume = resume ?? ResumeProcess;
    }

    internal bool IsPaused { get { lock (_sync) return _isPaused; } }

    internal void Register(Process process)
    {
        lock (_sync)
        {
            _processes.Add(process);
            if (_isPaused && !HasExited(process))
            {
                try { _suspend(process); }
                catch
                {
                    _processes.Remove(process);
                    throw;
                }
            }
        }
    }

    internal void Unregister(Process process)
    {
        lock (_sync) _processes.Remove(process);
    }

    internal void Pause()
    {
        lock (_sync)
        {
            if (_isPaused) return;
            var suspended = new List<Process>();
            try
            {
                foreach (Process process in _processes)
                {
                    if (HasExited(process)) continue;
                    _suspend(process);
                    suspended.Add(process);
                }
                _isPaused = true;
            }
            catch
            {
                foreach (Process process in suspended)
                {
                    try { _resume(process); }
                    catch (Exception ex) { AppLogService.Write("Queue", "Không thể khôi phục một tiến trình sau lỗi tạm dừng.", ex); }
                }
                throw;
            }
        }
    }

    internal void Resume()
    {
        lock (_sync)
        {
            if (!_isPaused) return;
            List<Exception>? failures = null;
            foreach (Process process in _processes)
            {
                if (HasExited(process)) continue;
                try { _resume(process); }
                catch (Exception ex) { (failures ??= new()).Add(ex); }
            }
            _isPaused = false;
            if (failures is not null)
                throw new AggregateException("Không thể tiếp tục tất cả tiến trình FFmpeg đang tạm dừng.", failures);
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    private static void SuspendProcess(Process process)
    {
        EnsureWindows();
        int status = NtSuspendProcess(process.Handle);
        if (status < 0) throw new Win32Exception(RtlNtStatusToDosError(status), "Windows không thể tạm dừng tiến trình FFmpeg.");
    }

    private static void ResumeProcess(Process process)
    {
        EnsureWindows();
        int status = NtResumeProcess(process.Handle);
        if (status < 0) throw new Win32Exception(RtlNtStatusToDosError(status), "Windows không thể tiếp tục tiến trình FFmpeg.");
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Tạm dừng tiến trình FFmpeg yêu cầu Windows.");
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int RtlNtStatusToDosError(int status);
}
