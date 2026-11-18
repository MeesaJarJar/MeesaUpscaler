namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Formats exceptions as single-line, user-facing messages.
/// </summary>
internal static class ErrorText
{
    public static string Describe(Exception exception)
    {
        Exception root = exception.GetBaseException();
        string message = root.Message.Trim();
        return string.IsNullOrEmpty(message) ? root.GetType().Name : message;
    }
}
