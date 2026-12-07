using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Whole-image upscale backend. Implementations own their model sessions or child process and
/// must produce exactly <c>targetScale</c> times the source dimensions.
/// </summary>
internal interface IUpscaleBackend : IDisposable
{
    /// <summary>Gets the user-facing backend name, such as "Real-ESRGAN x4plus".</summary>
    string DisplayName { get; }

    /// <summary>Gets the scale factor the backend's model natively produces.</summary>
    int NativeScale { get; }

    /// <summary>Gets a value indicating whether the backend is running on a GPU.</summary>
    bool UsesGpu { get; }

    /// <summary>Gets a short execution-mode description such as "GPU (DirectML)" or "CPU".</summary>
    string ModeDescription { get; }

    /// <summary>Gets the maximum number of concurrent upscale calls this backend can serve.</summary>
    int MaxConcurrency { get; }

    /// <summary>
    /// Loads model sessions or starts the child process once, before the first file is processed.
    /// </summary>
    void Warmup(IProgress<string>? log);

    /// <summary>
    /// Upscales a decoded source image and returns a new image at exactly
    /// <paramref name="targetScale"/> times the source dimensions. The caller owns both images.
    /// </summary>
    Image<Rgba32> Upscale(Image<Rgba32> source, int targetScale, CancellationToken ct);
}
