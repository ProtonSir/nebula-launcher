namespace PvPPractice;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CliOptions options;
        try
        {
            options = CliOptions.Parse(args);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "PvP Practice", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Log.Init();
        Log.Info("=== PvP Practice launcher 1.0.0 starting. Args: " + string.Join(' ', args) + " ===");

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI error.", e.Exception);
            MessageBox.Show(
                "Unexpected error:\n" + e.Exception.Message + "\n\nLog file:\n" + AppPaths.LogPath,
                "PvP Practice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("Unhandled error.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task error.", e.Exception);
            e.SetObserved();
        };

        // First run: copy the exe to %AppData%\PvPPractice\app and start that copy.
        try
        {
            if (SelfInstaller.RestartFromInstallDirIfNeeded(args))
                return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Self-install failed.", ex);
            MessageBox.Show(
                "Could not install the launcher to:\n" + AppPaths.Root + "\n\n" + ex.Message,
                "PvP Practice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }

        ShortcutHelper.EnsureShortcuts();

        Application.Run(new SplashForm(options));
        Log.Info("Launcher exit.");
        return 0;
    }
}
