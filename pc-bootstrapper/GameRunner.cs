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

public sealed class LaunchSpec
{
    public string Username { get; init; } = "";
    public string Uuid { get; init; } = "";
    public string VersionName { get; init; } = "";
    public int RamMb { get; init; } = 2048;
    public bool Fullscreen { get; init; }
    public int ResWidth { get; init; } = 1280;
    public int ResHeight { get; init; } = 720;
}

/// <summary>Installs Minecraft + Fabric + Java 21 with CmlLib.Core and starts the game.</summary>
public sealed class GameRunner
{
    private const int InstallAttempts = 4;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private readonly MinecraftPath _path;
    private readonly MinecraftLauncher _launcher;

    public GameRunner()
    {
        _path = new MinecraftPath(AppPaths.GameDir);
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
        return FindJavaExecutable(false) != null;
    }

    /// <summary>Finds java.exe / javaw.exe under the game runtime folder.</summary>
    public static string? FindJavaExecutable(bool windowless)
    {
        string runtimeDir = Path.Combine(AppPaths.GameDir, "runtime");
        if (!Directory.Exists(runtimeDir))
            return null;
        try
        {
            string wanted = windowless ? "javaw.exe" : "java.exe";
            string? found = Directory.EnumerateFiles(runtimeDir, wanted, SearchOption.AllDirectories)
                .OrderByDescending(p => p.Contains("java-runtime-delta", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (found != null)
                return found;
            string other = windowless ? "java.exe" : "javaw.exe";
            return Directory.EnumerateFiles(runtimeDir, other, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not check Java runtime: " + ex.Message);
            return null;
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
            progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files and Java 21 ({e.ProgressedTasks}/{e.TotalTasks})...", fraction));
        });

        var byteProgress = new Progress<ByteProgress>(e =>
        {
            string done = FormatMb(e.ProgressedBytes);
            string total = FormatMb(e.TotalBytes);
            double? fraction = e.TotalBytes > 0 ? (double)e.ProgressedBytes / e.TotalBytes : null;
            progress.Report(new ProgressUpdate($"Downloading Minecraft {pack.MinecraftVersion} assets... {done} / {total} MB", fraction));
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

                progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files and Java 21 runtime...", 0));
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
        ex is IOException or HttpRequestException or SocketException or TaskCanceledException or TimeoutException;

    public async Task<Process> BuildAndStartAsync(LaunchSpec spec, CancellationToken ct)
    {
        var version = await _launcher.GetVersionAsync(spec.VersionName, ct);
        string? javaPath = _launcher.GetJavaPath(version);
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = _launcher.GetDefaultJavaPath();
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = FindJavaExecutable(true) ?? FindJavaExecutable(false);
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            throw new InvalidOperationException("The Java 21 runtime was not found. Run Mod Health: Check And Repair, then try again.");

        Log.Info("Java path: " + javaPath);
        Log.Info($"Launching {spec.VersionName} as '{spec.Username}' with max RAM {spec.RamMb} MB, fullscreen={spec.Fullscreen}, {spec.ResWidth}x{spec.ResHeight}.");

        var options = new MLaunchOption
        {
            Session = MSession.CreateOfflineSession(spec.Username),
            JavaPath = javaPath,
            MaximumRamMb = spec.RamMb,
            MinimumRamMb = Math.Min(512, spec.RamMb),
            FullScreen = spec.Fullscreen,
            ScreenWidth = spec.ResWidth,
            ScreenHeight = spec.ResHeight,
            GameLauncherName = "PvP Practice",
            GameLauncherVersion = "2.0.0",
        };

        Process process = await _launcher.BuildProcessAsync(spec.VersionName, options, ct);
        if (!process.Start())
            throw new InvalidOperationException("Minecraft could not be started.");
        return process;
    }

    /// <summary>Runs "java.exe -version" and returns the exit code and the version text.</summary>
    public static (int ExitCode, string Output) TestJava()
    {
        string? java = FindJavaExecutable(false) ?? FindJavaExecutable(true);
        if (java == null)
            return (-1, "Java runtime not found under " + Path.Combine(AppPaths.GameDir, "runtime"));
        var psi = new ProcessStartInfo(java, "-version")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start java.exe.");
        string stderr = process.StandardError.ReadToEnd();
        string stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(true); } catch { }
            return (-2, "Java did not answer in 15 seconds.");
        }
        string output = (stderr + "\n" + stdout).Trim();
        string firstLine = output.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return (process.ExitCode, firstLine + (firstLine.Length < output.Length ? "\n" + output : ""));
    }

    private static string FormatMb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0");
}
