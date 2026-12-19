using System.Runtime.InteropServices;

namespace PvPPractice;

public static class ShortcutHelper
{
    public const string ShortcutName = "PvP Practice";

    public static void EnsureShortcuts()
    {
        try
        {
            CreateShortcut(AppPaths.DesktopShortcut);
        }
        catch (Exception ex)
        {
            Log.Warn("Desktop shortcut failed: " + ex.Message);
        }

        try
        {
            CreateShortcut(AppPaths.StartMenuShortcut);
        }
        catch (Exception ex)
        {
            Log.Warn("Start Menu shortcut failed: " + ex.Message);
        }
    }

    private static void CreateShortcut(string lnkPath)
    {
        if (!File.Exists(AppPaths.InstalledExe))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            Log.Warn("WScript.Shell is not available. Shortcut not created: " + lnkPath);
            return;
        }

        object shellObject = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shell = shellObject;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = AppPaths.InstalledExe;
            shortcut.WorkingDirectory = AppPaths.AppDir;
            shortcut.IconLocation = AppPaths.InstalledExe + ",0";
            shortcut.Description = ShortcutName;
            shortcut.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellObject);
        }
    }
}
