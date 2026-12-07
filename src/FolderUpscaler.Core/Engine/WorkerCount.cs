using FolderUpscaler.Core.Backends;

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

    // The Kandinsky sidecar owns one GPU pipeline and serializes requests, so extra file
    // workers only overlap decode/save work. Auto therefore stays at one, and explicit
    // values above this cap are reduced to keep RAM bounded.
    public const int KandinskyAuto = 1;
    public const int KandinskyMaxWorkers = 4;

    /// <summary>
    /// Resolves the configured worker count for the requested execution mode.
    /// </summary>
    public static int Resolve(int requested, bool useGpu) =>
        Resolve(requested, useGpu, BackendKind.Esrgan);

    /// <summary>
    /// Resolves the configured worker count for a backend and execution mode.
    /// </summary>
    public static int Resolve(int requested, bool useGpu, BackendKind backend)
    {
        if (requested != Auto)
        {
            return CapForBackend(requested, backend);
        }

        if (backend == BackendKind.Kandinsky)
        {
            return KandinskyAuto;
        }

        return useGpu ? GpuAuto : CpuAuto;
    }

    /// <summary>
    /// Resolves the worker count that should actually be used after a possible CPU fallback.
    /// </summary>
    public static int ResolveActual(int requested, bool actualUsesGpu) =>
        ResolveActual(requested, actualUsesGpu, BackendKind.Esrgan);

    /// <summary>
    /// Resolves the worker count that should actually be used for a backend after a possible
    /// CPU fallback.
    /// </summary>
    public static int ResolveActual(int requested, bool actualUsesGpu, BackendKind backend)
    {
        if (requested != Auto)
        {
            return CapForBackend(requested, backend);
        }

        if (backend == BackendKind.Kandinsky)
        {
            return KandinskyAuto;
        }

        return actualUsesGpu ? GpuAuto : CpuAuto;
    }

    private static int CapForBackend(int resolved, BackendKind backend) =>
        backend == BackendKind.Kandinsky
            ? Math.Min(resolved, KandinskyMaxWorkers)
            : resolved;
}
