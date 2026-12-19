using System.Diagnostics;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;

namespace PvPPractice;

/// <summary>Installs Minecraft + Fabric + Java with CmlLib.Core and starts the game offline.</summary>
public sealed class GameRunner
{
    private readonly MinecraftPath _path = new(AppPaths.GameDir);
    private readonly MinecraftLauncher _launcher;

    public GameRunner()
    {
        var parameters = MinecraftLauncherParameters.CreateDefault(_path, Net.Client);
        _launcher = new MinecraftLauncher(parameters);
    }

    public async Task<string> InstallAsync(SyncResult pack, IProgress<ProgressUpdate> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.GameDir);

        var fabricInstaller = new FabricInstaller(Net.Client);
        progress.Report(new ProgressUpdate($"Installing Fabric {pack.FabricLoaderVersion}...", null));
        string versionName = await fabricInstaller.Install(pack.MinecraftVersion, pack.FabricLoaderVersion, _path);
        Log.Info("Fabric version profile: " + versionName);

        progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files...", 0));

        var fileProgress = new Progress<InstallerProgressChangedEventArgs>(e =>
        {
            double? fraction = e.TotalTasks > 0 ? (double)e.ProgressedTasks / e.TotalTasks : null;
            progress.Report(new ProgressUpdate($"Checking game files ({e.ProgressedTasks}/{e.TotalTasks})...", fraction));
        });

        var byteProgress = new Progress<ByteProgress>(e =>
        {
            string done = FormatMb(e.ProgressedBytes);
            string total = FormatMb(e.TotalBytes);
            double? fraction = e.TotalBytes > 0 ? (double)e.ProgressedBytes / e.TotalBytes : null;
            progress.Report(new ProgressUpdate($"Downloading game files... {done} / {total} MB", fraction));
        });

        await _launcher.InstallAsync(versionName, fileProgress, byteProgress, ct);
        Log.Info("Minecraft and Java runtime files are ready.");
        return versionName;
    }

    public async Task<Process> BuildAndStartAsync(string username, string versionName, int ramMb, CancellationToken ct)
    {
        var version = await _launcher.GetVersionAsync(versionName, ct);
        string? javaPath = _launcher.GetJavaPath(version);
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = _launcher.GetDefaultJavaPath();
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            throw new InvalidOperationException("The Java 21 runtime was not found. Check your internet connection and try again.");

        Log.Info("Java path: " + javaPath);
        Log.Info($"Launching {versionName} as '{username}' with max RAM {ramMb} MB.");

        var options = new MLaunchOption
        {
            Session = MSession.CreateOfflineSession(username),
            JavaPath = javaPath,
            MaximumRamMb = ramMb,
            MinimumRamMb = 512,
            GameLauncherName = "PvP Practice",
            GameLauncherVersion = "1.0.0",
        };

        Process process = await _launcher.BuildProcessAsync(versionName, options, ct);
        if (!process.Start())
            throw new InvalidOperationException("Minecraft could not be started.");
        return process;
    }

    private static string FormatMb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0");
}
