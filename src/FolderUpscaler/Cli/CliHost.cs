namespace FolderUpscaler.Cli;

internal static class CliHost
{
    public static bool IsCliInvocation(string[] args)
    {
        foreach (string argument in args)
        {
            if (argument.Equals("--cli", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--version", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("-v", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
