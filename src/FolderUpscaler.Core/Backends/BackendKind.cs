namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Selects the super-resolution backend used by a batch run.
/// </summary>
public enum BackendKind
{
    /// <summary>
    /// Embedded Real-ESRGAN x4plus ONNX model running through ONNX Runtime, using DirectML
    /// when available and falling back to CPU.
    /// </summary>
    Esrgan = 0,

    /// <summary>
    /// Kandinsky ImageSR 2.0 hosted by the local Python sidecar. Requires a CUDA-capable GPU;
    /// the sidecar loads the model on first use.
    /// </summary>
    Kandinsky = 1,
}
