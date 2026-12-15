namespace VTMediaConvert.Services;

/// <summary>
/// Serializes watch-folder imports so bursts from FileSystemWatcher cannot start
/// overlapping metadata scans or conversions.
/// </summary>
internal sealed class WatchFolderImportCoordinator(Func<string, CancellationToken, Task> processAsync)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task EnqueueAsync(string filePath, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            await processAsync(filePath, token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
