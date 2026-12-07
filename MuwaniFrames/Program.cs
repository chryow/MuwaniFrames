using System.Windows.Forms;
using MuwaniFrames.Core.Engine;

namespace MuwaniFrames;

internal static class Program
{
    public static AppLogger Logger { get; } = new();

    [STAThread]
    private static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        Application.ThreadException += (_, args) =>
        {
            Logger.WriteCrash("Application.ThreadException", args.Exception);
            ShowCrashNotice(args.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            Logger.WriteCrash("AppDomain.UnhandledException", ex);
            if (ex is not null)
            {
                ShowCrashNotice(ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.WriteCrash("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };

        ApplicationConfiguration.Initialize();
        Logger.Info("MuwaniFrames v1.2.0 starting.");
        Application.Run(new MainForm(Logger));
    }

    private static void ShowCrashNotice(Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"MuwaniFrames encountered an unexpected error and wrote diagnostics to:\n{Logger.CrashLogPath}\n\n{ex.Message}",
                "MuwaniFrames — Diagnostic Report",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Ignore secondary UI errors during fatal crash reporting
        }
    }
}
