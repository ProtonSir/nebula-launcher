using System.Diagnostics;

namespace PvPPractice;

public static class SelfInstaller
{
    /// <summary>
    /// If the exe is not running from %AppData%\PvPPractice\app, copy it there,
    /// start the installed copy with the same arguments, and return true so the
    /// caller can exit.
    /// </summary>
    public static bool RestartFromInstallDirIfNeeded(string[] args)
    {
        string current = Path.GetFullPath(Environment.ProcessPath ?? Application.ExecutablePath);
        string target = Path.GetFullPath(AppPaths.InstalledExe);
        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
            return false;

        Directory.CreateDirectory(AppPaths.AppDir);
        try
        {
            File.Copy(current, target, true);
            Log.Info("Installed launcher to " + target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The installed copy may be running (file is locked). Use it if it exists.
            Log.Warn("Could not replace installed exe: " + ex.Message);
            if (!File.Exists(target))
                throw;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = target,
            WorkingDirectory = AppPaths.AppDir,
            UseShellExecute = false,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);
        Process.Start(startInfo);
        Log.Info("Started installed copy.");
        return true;
    }
}
