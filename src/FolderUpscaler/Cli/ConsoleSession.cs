using System.Runtime.InteropServices;
using System.Text;

namespace FolderUpscaler.Cli;

/// <summary>
/// Attaches a GUI-subsystem process to the console that launched it, or allocates one.
/// Leaves redirected standard handles untouched.
/// </summary>
internal sealed class ConsoleSession : IDisposable
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const int FileTypeChar = 2;
    private const int FileTypeDisk = 1;
    private const int FileTypePipe = 3;

    private readonly StreamWriter? _outputWriter;
    private readonly StreamWriter? _errorWriter;

    private ConsoleSession(TextWriter output, TextWriter error, StreamWriter? outputWriter, StreamWriter? errorWriter)
    {
        Out = output;
        Error = error;
        _outputWriter = outputWriter;
        _errorWriter = errorWriter;
    }

    public TextWriter Out { get; }

    public TextWriter Error { get; }

    public static ConsoleSession Attach()
    {
        bool outputRedirected = IsRedirected(StdOutputHandle);
        bool errorRedirected = IsRedirected(StdErrorHandle);

        try
        {
            if (!outputRedirected || !errorRedirected)
            {
                if (!AttachConsole(AttachParentProcess) && GetConsoleWindow() == IntPtr.Zero)
                {
                    AllocConsole();
                }

                try
                {
                    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                }
                catch
                {
                    // Some console hosts reject code page changes; Unicode output is best effort.
                }
            }
        }
        catch
        {
            // A missing console must not stop CLI execution.
        }

        TextWriter output = Console.Out;
        TextWriter error = Console.Error;
        StreamWriter? outputWriter = null;
        StreamWriter? errorWriter = null;

        if (!outputRedirected)
        {
            try
            {
                Stream stream = Console.OpenStandardOutput();
                if (stream != Stream.Null)
                {
                    outputWriter = new StreamWriter(stream, new UTF8Encoding(false))
                    {
                        AutoFlush = true,
                    };
                    output = outputWriter;
                    Console.SetOut(outputWriter);
                }
            }
            catch
            {
                // Fall back to the pre-existing writer.
            }
        }

        if (!errorRedirected)
        {
            try
            {
                Stream stream = Console.OpenStandardError();
                if (stream != Stream.Null)
                {
                    errorWriter = new StreamWriter(stream, new UTF8Encoding(false))
                    {
                        AutoFlush = true,
                    };
                    error = errorWriter;
                    Console.SetError(errorWriter);
                }
            }
            catch
            {
                // Fall back to the pre-existing writer.
            }
        }

        return new ConsoleSession(output, error, outputWriter, errorWriter);
    }

    public void Dispose()
    {
        _outputWriter?.Flush();
        _errorWriter?.Flush();
        _outputWriter?.Dispose();
        _errorWriter?.Dispose();
    }

    private static bool IsRedirected(int standardHandle)
    {
        IntPtr handle = GetStdHandle(standardHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            return false;
        }

        int type = GetFileType(handle);
        return type is FileTypeDisk or FileTypePipe;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetFileType(IntPtr hFile);
}
