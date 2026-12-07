namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Adapts a plain callback to <see cref="IProgress{T}"/> without posting to a captured
/// synchronization context.
/// </summary>
internal sealed class ActionProgress<T>(Action<T> callback) : IProgress<T>
{
    public void Report(T value) => callback(value);
}
