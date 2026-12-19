namespace PvPPractice;

/// <summary>All files the launcher owns live under %AppData%\PvPPractice.</summary>
public static class AppPaths
{
    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PvPPractice");

    public static string AppDir => Path.Combine(Root, "app");
    public static string InstalledExe => Path.Combine(AppDir, "PvPPractice.exe");
    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string ManagedFilesPath => Path.Combine(Root, "managed_files.json");
    public static string GameDir => Path.Combine(Root, "game");
    public static string LogsDir => Path.Combine(Root, "logs");
    public static string LogPath => Path.Combine(LogsDir, "bootstrapper.log");
    public static string TempDir => Path.Combine(Root, "tmp");

    public static string DesktopShortcut
    {
        get
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop))
                desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
            return Path.Combine(desktop, "PvP Practice.lnk");
        }
    }

    public static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "Windows", "Start Menu", "Programs", "PvP Practice.lnk");
}
