using System.Windows.Forms;
using VelvetClip.Core.Engine;

namespace VelvetClip;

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
        Logger.Info("VelvetClip v1.0 starting.");
        Application.Run(new MainForm(Logger));
    }

    private static void ShowCrashNotice(Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"VelvetClip encountered an unexpected error and wrote diagnostics to:\n{Logger.CrashLogPath}\n\n{ex.Message}",
                "VelvetClip — Diagnostic Report",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Ignore secondary UI errors during fatal crash reporting
        }
    }
}
