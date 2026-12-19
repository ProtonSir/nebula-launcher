using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;

namespace PvPPractice;

public sealed record InstallOutcome(string VersionName, bool InstalledNow);

/// <summary>Installs Minecraft + Fabric + Java with CmlLib.Core and starts the game offline.</summary>
public sealed class GameRunner
{
    private const int InstallAttempts = 4;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private readonly MinecraftPath _path = new(AppPaths.GameDir);
    private readonly MinecraftLauncher _launcher;

    public GameRunner()
    {
        var parameters = MinecraftLauncherParameters.CreateDefault(_path, Net.Client);
        _launcher = new MinecraftLauncher(parameters);
    }

    public static string ExpectedVersionName(SyncResult pack) =>
        $"fabric-loader-{pack.FabricLoaderVersion}-{pack.MinecraftVersion}";

    private static bool GameFilesExist(SyncResult pack)
    {
        string versionName = ExpectedVersionName(pack);
        string versionJson = Path.Combine(AppPaths.GameDir, "versions", versionName, versionName + ".json");
        if (!File.Exists(versionJson))
            return false;

        string runtimeDir = Path.Combine(AppPaths.GameDir, "runtime");
        if (!Directory.Exists(runtimeDir))
            return false;

        try
        {
            return Directory.EnumerateFiles(runtimeDir, "javaw.exe", SearchOption.AllDirectories).Any()
                || Directory.EnumerateFiles(runtimeDir, "java.exe", SearchOption.AllDirectories).Any();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not check Java runtime: " + ex.Message);
            return false;
        }
    }

    public async Task<InstallOutcome> InstallAsync(
        SyncResult pack,
        LauncherConfig config,
        bool repair,
        IProgress<ProgressUpdate> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.GameDir);

        if (!repair
            && string.Equals(config.InstalledMcVersion, pack.MinecraftVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(config.InstalledFabricVersion, pack.FabricLoaderVersion, StringComparison.OrdinalIgnoreCase)
            && GameFilesExist(pack))
        {
            string existingName = ExpectedVersionName(pack);
            Log.Info($"Game install skipped: Minecraft {pack.MinecraftVersion}, Fabric {pack.FabricLoaderVersion}, profile and Java runtime already installed.");
            progress.Report(new ProgressUpdate("Game files are ready.", 1));
            return new InstallOutcome(existingName, false);
        }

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

        Exception? lastError = null;
        for (int attempt = 1; attempt <= InstallAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (attempt > 1)
                {
                    progress.Report(new ProgressUpdate($"Connection lost. Retrying game files ({attempt}/{InstallAttempts})...", null));
                    Log.Info($"Retrying game install, attempt {attempt}/{InstallAttempts}.");
                    await Task.Delay(RetryDelay, ct);
                }

                var fabricInstaller = new FabricInstaller(Net.Client);
                progress.Report(new ProgressUpdate($"Installing Fabric {pack.FabricLoaderVersion}...", null));
                string versionName = await fabricInstaller.Install(pack.MinecraftVersion, pack.FabricLoaderVersion, _path);
                Log.Info("Fabric version profile: " + versionName);

                progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files...", 0));
                await _launcher.InstallAsync(versionName, fileProgress, byteProgress, ct);
                Log.Info("Minecraft and Java runtime files are ready.");
                return new InstallOutcome(versionName, true);
            }
            catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested && attempt < InstallAttempts)
            {
                lastError = ex;
                Log.Warn($"Game install attempt {attempt}/{InstallAttempts} failed: {ex.Message}");
            }
        }

        throw new IOException("Could not install game files after " + InstallAttempts + " attempts. " + lastError?.Message, lastError);
    }

    private static bool IsTransient(Exception ex) =>
        ex is IOException or HttpRequestException or SocketException or TaskCanceledException;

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
