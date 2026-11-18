namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Resolves Auto worker counts and hard worker/session limits.
/// </summary>
internal static class WorkerCount
{
    /// <summary>Value that selects the automatic worker count.</summary>
    public const int Auto = 0;

    /// <summary>Maximum number of GPU inference sessions kept in a pool.</summary>
    public const int MaxGpuSessions = 4;

    // Auto values are deliberately conservative. CPU inference is already internally
    // parallel, so two concurrent tile runs capture file-level overlap without heavy
    // oversubscription. DirectML runs through a pool of independent sessions; three
    // sessions is the default, with a 3 -> 2 -> 1 creation fallback when a session cannot
    // be created or warmed. Explicit worker counts up to 64 are supported; the GPU session
    // pool remains capped at MaxGpuSessions.
    public const int CpuAuto = 2;
    public const int GpuAuto = 3;

    /// <summary>
    /// Resolves the configured worker count for the requested execution mode.
    /// </summary>
    public static int Resolve(int requested, bool useGpu)
    {
        if (requested != Auto)
        {
            return requested;
        }

        return useGpu ? GpuAuto : CpuAuto;
    }

    /// <summary>
    /// Resolves the worker count that should actually be used after a possible CPU fallback.
    /// </summary>
    public static int ResolveActual(int requested, bool actualUsesGpu)
    {
        if (requested != Auto)
        {
            return requested;
        }

        return actualUsesGpu ? GpuAuto : CpuAuto;
    }
}
