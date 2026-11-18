namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Process-wide counters used by tests and the benchmark tool to verify that tiles really ran
/// in parallel. These are diagnostics only and do not affect scheduling.
/// </summary>
internal static class EngineDiagnostics
{
    private static int _activeTileWorkers;
    private static int _maxConcurrentTileWorkers;
    private static long _tileRuns;

    /// <summary>Gets the largest number of tile workers observed since the last reset.</summary>
    public static int MaxConcurrentTileWorkers => Volatile.Read(ref _maxConcurrentTileWorkers);

    /// <summary>Gets the number of tile runs started since the last reset.</summary>
    public static long TileRuns => Interlocked.Read(ref _tileRuns);

    public static void Reset()
    {
        Volatile.Write(ref _maxConcurrentTileWorkers, 0);
        Interlocked.Exchange(ref _tileRuns, 0);
    }

    internal static void TileStarted()
    {
        int active = Interlocked.Increment(ref _activeTileWorkers);
        int observed = Volatile.Read(ref _maxConcurrentTileWorkers);
        while (active > observed)
        {
            int previous = Interlocked.CompareExchange(
                ref _maxConcurrentTileWorkers,
                active,
                observed);
            if (previous == observed)
            {
                break;
            }

            observed = previous;
        }

        Interlocked.Increment(ref _tileRuns);
    }

    internal static void TileFinished() => Interlocked.Decrement(ref _activeTileWorkers);
}
