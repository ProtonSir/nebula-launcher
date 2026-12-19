using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace PvPPractice;

/// <summary>
/// Downloads the .mrpack (or uses a local test file), installs the mods from
/// Modrinth CDN, extracts overrides, removes stale managed files, and updates
/// managed_files.json. Never touches saves/, screenshots/, options.txt, tiers.txt.
/// Skips the download and extraction when the same pack version is already installed.
/// </summary>
public sealed class PackSyncer
{
    private const int MaxParallelDownloads = 2;
    private const int MaxDownloadAttempts = 5;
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
        bool forceSync,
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
            return await ApplyPackAsync(full, null, previous, forceSync, progress, ct);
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

        if (!forceSync
            && string.Equals(manifest.PackVersion, config.InstalledPackVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(previous.PackVersion, manifest.PackVersion, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(AppPaths.GameDir))
        {
            Log.Info($"Pack {manifest.PackVersion} is already installed. Skipping pack download and override extraction.");
            progress.Report(new ProgressUpdate("Pack is up to date.", 1));
            return new SyncResult
            {
                PackVersion = manifest.PackVersion,
                MinecraftVersion = manifest.MinecraftVersion,
                FabricLoaderVersion = manifest.FabricLoaderVersion,
            };
        }

        Directory.CreateDirectory(AppPaths.TempDir);
        string tempMrpack = Path.Combine(AppPaths.TempDir, "pack-" + Guid.NewGuid().ToString("N") + ".mrpack");

        try
        {
            progress.Report(new ProgressUpdate("Downloading pack update...", 0));
            var downloadProgress = new Progress<double>(r => progress.Report(new ProgressUpdate("Downloading pack update...", r)));
            Dictionary<string, string>? mrpackHashes = string.IsNullOrWhiteSpace(manifest.MrpackSha256)
                ? null
                : new Dictionary<string, string> { ["sha256"] = manifest.MrpackSha256.Trim() };

            await DownloadFileAsync(manifest.MrpackUrl, tempMrpack, downloadProgress, mrpackHashes, ct);
            if (mrpackHashes != null)
                Log.Info("mrpack SHA-256 OK.");

            return await ApplyPackAsync(tempMrpack, manifest, previous, forceSync, progress, ct);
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
        bool forceSync,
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

        // Skip override extraction when this pack version was already applied and its files still exist.
        bool skipOverrides = !forceSync
            && string.Equals(previous.PackVersion, packVersion, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(AppPaths.GameDir)
            && previous.Files.Count > 0
            && AllManagedFilesExist(previous.Files);

        if (skipOverrides)
            Log.Info($"Pack {packVersion} was already applied and all managed files exist. Skipping override extraction.");
        else if (forceSync)
            Log.Info("Force sync requested: applying pack files again.");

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

        // 2. Download missing/mismatched mods in parallel (max 2 at a time), verifying hashes.
        int total = mods.Count;
        int done = 0;
        progress.Report(new ProgressUpdate($"Checking mods (0/{total})...", total == 0 ? 1 : 0));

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
                        TryDelete(target + ".part");
                        Log.Info("Mod OK: " + rel);
                    }
                    else
                    {
                        Exception? lastError = null;
                        bool downloaded = false;
                        foreach (string url in file.Downloads)
                        {
                            try
                            {
                                await DownloadFileAsync(url, target, null, file.Hashes, ct);
                                lastError = null;
                                downloaded = true;
                                break;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                lastError = ex;
                                Log.Warn($"Download failed for {rel} from {url}: {ex.Message}");
                            }
                        }

                        if (!downloaded || lastError != null)
                            throw new IOException("Could not download " + rel + ". " + lastError?.Message, lastError);

                        Log.Info("Downloaded: " + rel);
                    }

                    int n = Interlocked.Increment(ref done);
                    progress.Report(new ProgressUpdate($"Checking mods ({n}/{total})...", total == 0 ? 1 : (double)n / total));
                }
                finally
                {
                    gate.Release();
                }
            }, ct));
        }
        await Task.WhenAll(tasks);

        // 3. Extract overrides/ and client-overrides/ into game\ (unless already applied).
        int overrideCount = 0;
        if (skipOverrides)
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string entryName = entry.FullName.Replace('\\', '/');
                string? prefix = OverridePrefixes.FirstOrDefault(p => entryName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (prefix == null || entryName.EndsWith('/'))
                    continue;
                string? rel = GamePaths.NormalizeRelative(entryName.Substring(prefix.Length));
                if (rel == null || GamePaths.IsProtected(rel))
                    continue;
                desired.Add(rel);
            }
        }
        else
        {
            progress.Report(new ProgressUpdate("Installing pack files...", null));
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
        }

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
        Log.Info($"Pack sync done: {mods.Count} mods checked, {overrideCount} overrides extracted, {removed} stale files removed.");

        // 5. Save the managed file list only after everything succeeded.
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

    private static bool AllManagedFilesExist(IEnumerable<string> files)
    {
        foreach (string raw in files)
        {
            string? rel = GamePaths.NormalizeRelative(raw);
            if (rel == null || !File.Exists(GamePaths.ToFullPath(rel)))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Downloads a file to "&lt;destination&gt;.part" and moves it into place only after the
    /// download is complete and the hashes match. Retries up to 5 times with exponential
    /// backoff and resumes with an HTTP Range header when part of the file exists.
    /// </summary>
    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<double>? progress,
        Dictionary<string, string>? expectedHashes,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string partPath = destinationPath + ".part";
        Exception? lastError = null;

        for (int attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadToPartAsync(url, partPath, progress, ct);

                if (expectedHashes != null && !HashesMatch(partPath, expectedHashes))
                {
                    TryDelete(partPath);
                    throw new InvalidDataException("Downloaded file failed its integrity check: " + Path.GetFileName(destinationPath));
                }

                File.Move(partPath, destinationPath, true);
                return;
            }
            catch (Exception ex) when (IsTransientDownloadError(ex) && !ct.IsCancellationRequested)
            {
                lastError = ex;
                Log.Warn($"Download attempt {attempt}/{MaxDownloadAttempts} failed for {url}: {ex.Message}");
                if (attempt < MaxDownloadAttempts)
                {
                    int delaySeconds = (int)Math.Min(30, Math.Pow(2, attempt - 1) * 2);
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct);
                }
            }
        }

        throw new IOException("Download failed after " + MaxDownloadAttempts + " attempts: " + url, lastError);
    }

    private async Task DownloadToPartAsync(string url, string partPath, IProgress<double>? progress, CancellationToken ct)
    {
        long existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (existing > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(partPath);
            throw new HttpRequestException("Server rejected the resume range. The download will start again.");
        }
        response.EnsureSuccessStatusCode();

        bool append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (!append)
            existing = 0;

        long contentLength = response.Content.Headers.ContentLength ?? -1;
        long totalBytes = contentLength >= 0 ? existing + contentLength : -1;

        await using Stream source = await response.Content.ReadAsStreamAsync(ct);
        await using var destination = new FileStream(
            partPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            useAsync: true);

        byte[] buffer = new byte[81920];
        long received = existing;
        long receivedThisResponse = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;
            receivedThisResponse += read;
            if (progress != null && totalBytes > 0)
                progress.Report(Math.Clamp((double)received / totalBytes, 0, 1));
        }

        if (contentLength >= 0 && receivedThisResponse != contentLength)
            throw new IOException($"Connection closed before the file finished ({receivedThisResponse} of {contentLength} bytes).");
    }

    private static bool IsTransientDownloadError(Exception ex) =>
        ex is IOException or HttpRequestException or SocketException or TaskCanceledException;

    private static bool HashesMatch(string filePath, Dictionary<string, string> hashes)
    {
        try
        {
            string? sha512 = GetHash(hashes, "sha512");
            string? sha256 = GetHash(hashes, "sha256");
            string? sha1 = GetHash(hashes, "sha1");
            if (sha512 == null && sha1 == null && sha256 == null)
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (sha512 != null)
            {
                string actual = Convert.ToHexString(SHA512.HashData(stream));
                if (!actual.Equals(sha512, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (sha256 != null)
            {
                stream.Position = 0;
                string actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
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
