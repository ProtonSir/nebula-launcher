using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PvPPractice;

/// <summary>
/// Downloads the .mrpack (or uses a local test file), installs the mods from
/// Modrinth CDN, extracts overrides, removes stale managed files, and updates
/// managed_files.json. Never touches saves/, screenshots/, options.txt, tiers.txt.
/// </summary>
public sealed class PackSyncer
{
    private const int MaxParallelDownloads = 4;
    private const string IndexEntryName = "modrinth.index.json";
    private static readonly string[] OverridePrefixes = { "overrides/", "client-overrides/" };

    private readonly HttpClient _http;

    public PackSyncer(HttpClient http)
    {
        _http = http;
    }

    public async Task<SyncResult> SyncAsync(
        string? localMrpack,
        LauncherConfig config,
        ManagedState previous,
        IProgress<ProgressUpdate> progress,
        CancellationToken ct)
    {
        CleanTempDir();

        if (!string.IsNullOrWhiteSpace(localMrpack))
        {
            string full = Path.GetFullPath(localMrpack);
            if (!File.Exists(full))
                throw new FileNotFoundException("The local .mrpack file was not found: " + full, full);
            Log.Info("Using local mrpack: " + full);
            return await ApplyPackAsync(full, null, previous, progress, ct);
        }

        var manifest = await FetchManifestAsync(ct);
        if (manifest == null)
        {
            if (CanUseOfflineFallback(config, previous))
            {
                Log.Warn("Update server is unreachable. Using installed pack " + config.InstalledPackVersion + ".");
                progress.Report(new ProgressUpdate("Offline: starting installed pack...", null));
                return OfflineResult(config, previous);
            }
            throw new InvalidOperationException("Could not reach the update server. Check your internet connection and try again.");
        }

        Log.Info($"Manifest: pack={manifest.PackVersion} mc={manifest.MinecraftVersion} fabric={manifest.FabricLoaderVersion} url={manifest.MrpackUrl}");
        Directory.CreateDirectory(AppPaths.TempDir);
        string tempMrpack = Path.Combine(AppPaths.TempDir, "pack-" + Guid.NewGuid().ToString("N") + ".mrpack");

        try
        {
            progress.Report(new ProgressUpdate("Downloading pack update...", 0));
            var downloadProgress = new Progress<double>(r => progress.Report(new ProgressUpdate("Downloading pack update...", r)));
            await DownloadFileAsync(manifest.MrpackUrl, tempMrpack, downloadProgress, ct);

            if (!string.IsNullOrWhiteSpace(manifest.MrpackSha256))
            {
                string actual = await ComputeSha256Async(tempMrpack, ct);
                if (!actual.Equals(manifest.MrpackSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded pack file failed its integrity check. Try again later.");
                Log.Info("mrpack SHA-256 OK.");
            }

            return await ApplyPackAsync(tempMrpack, manifest, previous, progress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && CanUseOfflineFallback(config, previous))
        {
            Log.Warn("Pack update failed (" + ex.Message + "). Using installed pack " + config.InstalledPackVersion + ".");
            progress.Report(new ProgressUpdate("Update failed. Starting installed pack...", null));
            return OfflineResult(config, previous);
        }
        finally
        {
            TryDelete(tempMrpack);
        }
    }

    private static SyncResult OfflineResult(LauncherConfig config, ManagedState previous) => new()
    {
        PackVersion = string.IsNullOrWhiteSpace(previous.PackVersion) ? config.InstalledPackVersion : previous.PackVersion,
        MinecraftVersion = previous.MinecraftVersion,
        FabricLoaderVersion = previous.FabricLoaderVersion,
        OfflineFallback = true,
    };

    private static bool CanUseOfflineFallback(LauncherConfig config, ManagedState previous) =>
        !string.IsNullOrWhiteSpace(config.InstalledPackVersion)
        && !string.IsNullOrWhiteSpace(previous.MinecraftVersion)
        && !string.IsNullOrWhiteSpace(previous.FabricLoaderVersion)
        && Directory.Exists(AppPaths.GameDir);

    private async Task<PackManifest?> FetchManifestAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(CliOptions.ManifestUrl, ct);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(ct);
            var manifest = JsonSerializer.Deserialize<PackManifest>(json);
            if (manifest == null
                || string.IsNullOrWhiteSpace(manifest.PackVersion)
                || string.IsNullOrWhiteSpace(manifest.MinecraftVersion)
                || string.IsNullOrWhiteSpace(manifest.FabricLoaderVersion)
                || string.IsNullOrWhiteSpace(manifest.MrpackUrl))
            {
                throw new InvalidDataException("pc-manifest.json is missing required fields.");
            }
            manifest.PackVersion = manifest.PackVersion.Trim();
            manifest.MinecraftVersion = manifest.MinecraftVersion.Trim();
            manifest.FabricLoaderVersion = manifest.FabricLoaderVersion.Trim();
            manifest.MrpackUrl = manifest.MrpackUrl.Trim();
            manifest.MrpackSha256 = manifest.MrpackSha256?.Trim() ?? "";
            return manifest;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Could not fetch pc-manifest.json: " + ex.Message);
            return null;
        }
    }

    private async Task<SyncResult> ApplyPackAsync(
        string mrpackPath,
        PackManifest? manifest,
        ManagedState previous,
        IProgress<ProgressUpdate> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.GameDir);

        using ZipArchive zip = ZipFile.OpenRead(mrpackPath);
        ZipArchiveEntry indexEntry = zip.GetEntry(IndexEntryName)
            ?? throw new InvalidDataException("The pack file does not contain modrinth.index.json.");

        MrpackIndex index;
        using (Stream indexStream = indexEntry.Open())
        {
            index = await JsonSerializer.DeserializeAsync<MrpackIndex>(indexStream, cancellationToken: ct)
                ?? throw new InvalidDataException("The pack index is empty.");
        }

        if (!string.Equals(index.Game, "minecraft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The pack file is not a Minecraft modpack.");

        string minecraftVersion = FirstNonEmpty(
            manifest?.MinecraftVersion,
            index.Dependencies.TryGetValue("minecraft", out string? mc) ? mc : null);
        string fabricVersion = FirstNonEmpty(
            manifest?.FabricLoaderVersion,
            index.Dependencies.TryGetValue("fabric-loader", out string? fl) ? fl : null);
        string packVersion = FirstNonEmpty(manifest?.PackVersion, index.VersionId);

        if (string.IsNullOrWhiteSpace(minecraftVersion) || string.IsNullOrWhiteSpace(fabricVersion) || string.IsNullOrWhiteSpace(packVersion))
            throw new InvalidDataException("The pack index is missing Minecraft, Fabric, or pack version information.");

        Log.Info($"Pack '{index.Name}' version {packVersion}: Minecraft {minecraftVersion}, Fabric {fabricVersion}");

        // 1. Build the wanted file set and list the CDN files to download.
        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<(string RelativePath, MrpackFile File)>();

        foreach (MrpackFile file in index.Files)
        {
            if (string.Equals(file.Env?.Client, "unsupported", StringComparison.OrdinalIgnoreCase))
                continue;

            string? rel = GamePaths.NormalizeRelative(file.Path);
            if (rel == null)
                throw new InvalidDataException("The pack contains an unsafe file path: " + file.Path);
            if (GamePaths.IsProtected(rel))
            {
                Log.Warn("Skipping protected path from pack: " + rel);
                continue;
            }
            if (file.Downloads.Count == 0 || string.IsNullOrWhiteSpace(file.Downloads[0]))
            {
                Log.Warn("Skipping file without download URL: " + rel);
                continue;
            }

            desired.Add(rel);
            mods.Add((rel, file));
        }

        // 2. Download mods in parallel (max 4 at a time), verifying hashes.
        int total = mods.Count;
        int done = 0;
        progress.Report(new ProgressUpdate($"Downloading mods (0/{total})...", total == 0 ? 1 : 0));

        using var gate = new SemaphoreSlim(MaxParallelDownloads);
        var tasks = new List<Task>(total);
        foreach (var (rel, file) in mods)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    string target = GamePaths.ToFullPath(rel);
                    if (File.Exists(target) && HashesMatch(target, file.Hashes))
                    {
                        Log.Info("Mod OK: " + rel);
                    }
                    else
                    {
                        Exception? lastError = null;
                        foreach (string url in file.Downloads)
                        {
                            try
                            {
                                await DownloadFileAsync(url, target, null, ct);
                                lastError = null;
                                break;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                lastError = ex;
                                Log.Warn($"Download failed for {rel} from {url}: {ex.Message}");
                            }
                        }

                        if (lastError != null)
                            throw new IOException("Could not download " + rel + ". " + lastError.Message, lastError);

                        if (!HashesMatch(target, file.Hashes))
                        {
                            TryDelete(target);
                            throw new InvalidDataException("Downloaded mod failed its integrity check: " + rel);
                        }
                        Log.Info("Downloaded: " + rel);
                    }

                    int n = Interlocked.Increment(ref done);
                    progress.Report(new ProgressUpdate($"Downloading mods ({n}/{total})...", total == 0 ? 1 : (double)n / total));
                }
                finally
                {
                    gate.Release();
                }
            }, ct));
        }
        await Task.WhenAll(tasks);

        // 3. Extract overrides/ and client-overrides/ into game\.
        progress.Report(new ProgressUpdate("Installing pack files...", null));
        int overrideCount = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string entryName = entry.FullName.Replace('\\', '/');
            string? prefix = OverridePrefixes.FirstOrDefault(p => entryName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (prefix == null || entryName.EndsWith('/'))
                continue;

            string rawRel = entryName.Substring(prefix.Length);
            string? rel = GamePaths.NormalizeRelative(rawRel);
            if (rel == null)
            {
                Log.Warn("Skipping unsafe override path: " + entryName);
                continue;
            }
            if (GamePaths.IsProtected(rel))
            {
                Log.Warn("Skipping protected override path: " + rel);
                continue;
            }

            ct.ThrowIfCancellationRequested();
            string target = GamePaths.ToFullPath(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            desired.Add(rel);
            overrideCount++;
        }
        Log.Info("Extracted overrides: " + overrideCount + " files.");

        // 4. Delete stale files from the previous pack version.
        progress.Report(new ProgressUpdate("Cleaning old pack files...", null));
        int removed = 0;
        foreach (string oldRaw in previous.Files)
        {
            string? oldRel = GamePaths.NormalizeRelative(oldRaw);
            if (oldRel == null || GamePaths.IsProtected(oldRel) || desired.Contains(oldRel))
                continue;

            string oldPath = GamePaths.ToFullPath(oldRel);
            if (!File.Exists(oldPath))
                continue;
            try
            {
                File.Delete(oldPath);
                removed++;
                Log.Info("Removed stale file: " + oldRel);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not remove stale file " + oldRel + ": " + ex.Message);
            }
        }
        Log.Info($"Pack sync done: {mods.Count} mods, {overrideCount} overrides, {removed} stale files removed.");

        // 5. Save the new managed file list only after everything succeeded.
        var state = new ManagedState
        {
            PackVersion = packVersion,
            MinecraftVersion = minecraftVersion,
            FabricLoaderVersion = fabricVersion,
            Files = desired.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
        };
        ManagedFilesStore.Save(state);

        return new SyncResult
        {
            PackVersion = packVersion,
            MinecraftVersion = minecraftVersion,
            FabricLoaderVersion = fabricVersion,
        };
    }

    private async Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct)
    {
        using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? -1;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        Directory.CreateDirectory(AppPaths.TempDir);
        string partPath = Path.Combine(AppPaths.TempDir, Guid.NewGuid().ToString("N") + ".part");

        try
        {
            await using (Stream source = await response.Content.ReadAsStreamAsync(ct))
            await using (var destination = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    if (progress != null && totalBytes > 0)
                        progress.Report(Math.Clamp((double)received / totalBytes, 0, 1));
                }
            }
            File.Move(partPath, destinationPath, true);
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static bool HashesMatch(string filePath, Dictionary<string, string> hashes)
    {
        try
        {
            string? sha512 = GetHash(hashes, "sha512");
            string? sha1 = GetHash(hashes, "sha1");
            if (sha512 == null && sha1 == null)
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (sha512 != null)
            {
                string actual = Convert.ToHexString(SHA512.HashData(stream));
                if (!actual.Equals(sha512, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (sha1 != null)
            {
                stream.Position = 0;
                string actual = Convert.ToHexString(SHA1.HashData(stream));
                if (!actual.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? GetHash(Dictionary<string, string> hashes, string name)
    {
        foreach (var pair in hashes)
        {
            if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value.Trim();
        }
        return null;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    private static void CleanTempDir()
    {
        try
        {
            if (!Directory.Exists(AppPaths.TempDir))
                return;
            foreach (string file in Directory.EnumerateFiles(AppPaths.TempDir))
                TryDelete(file);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not clean temp folder: " + ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort only.
        }
    }
}
