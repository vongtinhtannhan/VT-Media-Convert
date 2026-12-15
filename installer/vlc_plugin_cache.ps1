# Creates (or, with -CheckOnly, checks) LibVLC's plugin cache, plugins\plugins.dat.
# Without it LibVLC loads all ~320 plugin DLLs on every start, which takes 10-90 s when they are not in the disk cache.
# LibVLC ignores a cache entry when the DLL's size or modified time differs, so packaging must keep file times.
# Run this in its own process: the LibVLC DLLs stay loaded (and locked) until that process exits.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LibVlcDir,
    [switch]$CheckOnly
)

$ErrorActionPreference = "Stop"
$LibVlcDir = (Resolve-Path -LiteralPath $LibVlcDir).ProviderPath
$cachePath = Join-Path $LibVlcDir "plugins\plugins.dat"

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class VlcCacheNative
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr libvlc_new(int argc, string[] argv);
    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
    public static extern void libvlc_release(IntPtr instance);
}
"@

foreach ($name in "libvlccore.dll", "libvlc.dll") {
    # 8 = LOAD_WITH_ALTERED_SEARCH_PATH: resolve dependencies next to the DLL.
    if ([VlcCacheNative]::LoadLibraryEx((Join-Path $LibVlcDir $name), [IntPtr]::Zero, 8) -eq [IntPtr]::Zero) {
        throw "Cannot load $name from '$LibVlcDir' (Win32 error $([Runtime.InteropServices.Marshal]::GetLastWin32Error()))."
    }
}

$vlcArgs = @("--quiet")
if (-not $CheckOnly) { $vlcArgs += "--reset-plugins-cache" }
$timer = [Diagnostics.Stopwatch]::StartNew()
$instance = [VlcCacheNative]::libvlc_new($vlcArgs.Count, $vlcArgs)
$elapsed = $timer.ElapsedMilliseconds
if ($instance -eq [IntPtr]::Zero) { throw "libvlc_new failed." }
$loaded = @((Get-Process -Id $PID).Modules | Where-Object { $_.ModuleName -like "lib*_plugin.dll" }).Count
[VlcCacheNative]::libvlc_release($instance)

if (-not (Test-Path -LiteralPath $cachePath)) { throw "LibVLC plugin cache is missing: $cachePath" }
$total = @(Get-ChildItem -LiteralPath (Join-Path $LibVlcDir "plugins") -Recurse -Filter "lib*_plugin.dll").Count
Write-Host "LibVLC started in $elapsed ms, loading $loaded of $total plugins."
# A valid cache needs only a handful of plugins; a stale one makes LibVLC load them all again.
if ($CheckOnly -and $loaded -gt 20) { throw "LibVLC plugin cache is not being used (loaded $loaded of $total plugins)." }
