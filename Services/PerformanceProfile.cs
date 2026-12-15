namespace VTMediaConvert.Services;

/// <summary>
/// Chooses a conservative conversion worker count from the host's CPU and
/// memory budget. Users can disable automatic tuning and keep the manual value.
/// </summary>
public static class PerformanceProfile
{
    public static int GetRecommendedWorkerCount(int logicalCores, long availableMemoryBytes, bool gpuAcceleration = false)
    {
        if (logicalCores <= 0) throw new ArgumentOutOfRangeException(nameof(logicalCores));

        // Scale with core count: up to 16 cores keeps the legacy <=4 behavior
        // (16 cores -> 4, preserving existing tests); beyond that grow to 8 max.
        int workers = logicalCores <= 16
            ? Math.Clamp(logicalCores / 2, 1, 4)
            : Math.Min(4 + (logicalCores - 16) / 4, 8);
        workers = Math.Clamp(workers, 1, 8);
        if (availableMemoryBytes > 0 && availableMemoryBytes < 8L * 1024 * 1024 * 1024)
            workers = Math.Min(workers, 2);
        if (gpuAcceleration)
            workers = Math.Min(workers, 2);

        return workers;
    }

    public static int GetRecommendedWorkerCount(bool gpuAcceleration = false)
    {
        long memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return GetRecommendedWorkerCount(Environment.ProcessorCount, memory, gpuAcceleration);
    }
}
