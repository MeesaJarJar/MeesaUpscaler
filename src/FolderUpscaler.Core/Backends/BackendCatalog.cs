namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Static metadata for backends that is available before an instance is created.
/// </summary>
internal static class BackendCatalog
{
    /// <summary>Gets the user-facing display name for a backend kind.</summary>
    public static string DisplayName(BackendKind kind) => kind switch
    {
        BackendKind.Kandinsky => KandinskyBackend.DisplayNameValue,
        _ => EsrganBackend.DisplayNameValue,
    };
}
