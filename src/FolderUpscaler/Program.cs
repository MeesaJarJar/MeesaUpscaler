using FolderUpscaler.Cli;
using FolderUpscaler.Ui;

namespace FolderUpscaler;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (CliHost.IsCliInvocation(args))
        {
            using var console = ConsoleSession.Attach();
            return CliRunner.RunAsync(args, console.Out, console.Error).GetAwaiter().GetResult();
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Application.ThreadException += (_, eventArgs) =>
            ShowFatalError(eventArgs.Exception, allowDialog: true);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
            {
                ShowFatalError(exception, allowDialog: false);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            eventArgs.SetObserved();
            ShowFatalError(eventArgs.Exception, allowDialog: false);
        };

        try
        {
            Application.Run(new MainForm());
            return 0;
        }
        catch (Exception exception)
        {
            ShowFatalError(exception, allowDialog: true);
            return 1;
        }
    }

    private static void ShowFatalError(Exception exception, bool allowDialog)
    {
        string message = GetFriendlyMessage(exception);
        try
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FolderUpscaler");
            Directory.CreateDirectory(folder);
            File.AppendAllText(
                Path.Combine(folder, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}");
        }
        catch
        {
            // Crash logging is best effort only.
        }

        if (!allowDialog)
        {
            return;
        }

        try
        {
            MessageBox.Show(
                $"{AppInfo.Title} hit an unexpected error.\n\n{message}\n\n" +
                "Details were written to %AppData%\\FolderUpscaler\\error.log.",
                AppInfo.Title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Never let the error reporter throw.
        }
    }

    private static string GetFriendlyMessage(Exception exception)
    {
        Exception root = exception.GetBaseException();
        string message = root.Message.Trim();
        return string.IsNullOrEmpty(message) ? root.GetType().Name : message;
    }
}
