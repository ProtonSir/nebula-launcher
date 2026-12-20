using System.Text.Json;

namespace PvPPractice;

public sealed class ModrinthHit
{
    public string ProjectId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "mods";
    public long Downloads { get; set; }
    public string IconUrl { get; set; } = "";
}

/// <summary>Modrinth v2 API access, filtered per category for Minecraft 1.21.11 + Fabric. CurseForge and local .jar uploads are not supported.</summary>
public sealed class ModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    public const string GameVersion = "1.21.11";
    public const string Loader = "fabric";
    private static readonly string[] ResourcePackVersions = { "1.21.11", "1.21.10", "1.21.8", "1.21.4", "1.21" };

    private readonly HttpClient _http;

    public ModrinthService(HttpClient http)
    {
        _http = http;
    }

    private static string NormalizeCategory(string category) => category switch
    {
        "resourcepacks" => "resourcepacks",
        "shaders" => "shaders",
        _ => "mods",
    };

    public async Task<List<ModrinthHit>> SearchAsync(string query, string category, CancellationToken ct)
    {
        category = NormalizeCategory(category);
        var facets = new List<string>();
        if (category == "mods")
        {
            facets.Add("[\"project_type:mod\"]");
            facets.Add("[\"categories:" + Loader + "\"]");
            facets.Add("[\"versions:" + GameVersion + "\"]");
        }
        else if (category == "resourcepacks")
        {
            facets.Add("[\"project_type:resourcepack\"]");
            facets.Add("[" + string.Join(",", ResourcePackVersions.Select(v => "\"versions:" + v + "\"")) + "]");
        }
        else
        {
            facets.Add("[\"project_type:shader\"]");
            facets.Add("[\"categories:iris\"]");
        }

        string url = ApiBase + "/search?query=" + Uri.EscapeDataString(query ?? "") +
                     "&limit=24&index=downloads&facets=" + Uri.EscapeDataString("[" + string.Join(",", facets) + "]");

        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "PvPPracticeLauncher/2.0 (pvp-practice.pages.dev)");
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        var results = new List<ModrinthHit>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hits", out JsonElement hits))
            return results;
        foreach (JsonElement hit in hits.EnumerateArray())
        {
            // Modrinth /v2/search returns "author" as a string, not an "authors" array.
            string author = GetString(hit, "author");
            if (string.IsNullOrWhiteSpace(author) && hit.TryGetProperty("authors", out JsonElement authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
            {
                JsonElement first = authors[0];
                author = first.ValueKind == JsonValueKind.String
                    ? first.GetString() ?? ""
                    : first.TryGetProperty("username", out JsonElement u) ? u.GetString() ?? "" : "";
            }
            results.Add(new ModrinthHit
            {
                ProjectId = GetString(hit, "project_id"),
                Title = GetString(hit, "title"),
                Author = author,
                Description = GetString(hit, "description"),
                Category = category,
                Downloads = hit.TryGetProperty("downloads", out JsonElement d) && d.TryGetInt64(out long dl) ? dl : 0,
                IconUrl = GetString(hit, "icon_url"),
            });
        }
        return results;
    }

    /// <summary>Installs the newest compatible file for a Modrinth project into the game folder.</summary>
    public async Task<ExtraModRecord> InstallAsync(string projectId, string title, string category, IProgress<string>? status, CancellationToken ct)
    {
        category = NormalizeCategory(category);

        JsonElement version = default;
        bool hasVersion = false;

        if (category == "mods")
        {
            string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                         Uri.EscapeDataString("[\"" + Loader + "\"]") + "&game_versions=" +
                         Uri.EscapeDataString("[\"" + GameVersion + "\"]");
            List<JsonElement> list = await FetchVersionsAsync(url, ct);
            if (list.Count > 0)
            {
                version = list[0];
                hasVersion = true;
            }
        }
        else if (category == "resourcepacks")
        {
            // Resource packs have no loader tag. Pick the newest version for any 1.21.x, else the latest .zip.
            string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version";
            List<JsonElement> list = await FetchVersionsAsync(url, ct);
            JsonElement? fallback = null;
            foreach (JsonElement v in list)
            {
                if (!HasZipFile(v))
                    continue;
                fallback ??= v;
                if (MatchesGameVersionPrefix(v, "1.21"))
                {
                    version = v;
                    hasVersion = true;
                    break;
                }
            }
            if (!hasVersion && fallback.HasValue)
            {
                version = fallback.Value;
                hasVersion = true;
            }
        }
        else
        {
            // Iris shaders: try the iris loader first, then fall back to any version file.
            string irisUrl = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                             Uri.EscapeDataString("[\"iris\"]");
            List<JsonElement> list = await FetchVersionsAsync(irisUrl, ct);
            JsonElement? chosen = PickNewestZip(list);
            if (!chosen.HasValue)
            {
                string anyUrl = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version";
                list = await FetchVersionsAsync(anyUrl, ct);
                chosen = PickNewestZip(list);
            }
            if (chosen.HasValue)
            {
                version = chosen.Value;
                hasVersion = true;
            }
        }

        if (!hasVersion)
        {
            string message = category == "mods"
                ? "No Minecraft " + GameVersion + " Fabric version was found on Modrinth for this project."
                : category == "resourcepacks"
                    ? "No Minecraft 1.21.x resource pack file was found on Modrinth for this project."
                    : "No Iris shader file was found on Modrinth for this project.";
            throw new InvalidOperationException(message);
        }

        string fileUrl = "";
        string fileName = "";
        var hashes = new Dictionary<string, string>();
        if (version.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0)
        {
            JsonElement chosen = files[0];
            foreach (JsonElement f in files.EnumerateArray())
            {
                if (f.TryGetProperty("primary", out JsonElement p) && p.ValueKind == JsonValueKind.True)
                {
                    chosen = f;
                    break;
                }
            }
            // Prefer a .zip file when the primary is not a supported type (resource packs / shaders).
            if (files.GetArrayLength() > 0)
            {
                string primaryName = GetString(chosen, "filename");
                if (!IsSupportedFileName(primaryName))
                {
                    foreach (JsonElement f in files.EnumerateArray())
                    {
                        if (IsSupportedFileName(GetString(f, "filename")))
                        {
                            chosen = f;
                            break;
                        }
                    }
                }
            }
            fileUrl = GetString(chosen, "url");
            fileName = GetString(chosen, "filename");
            if (chosen.TryGetProperty("hashes", out JsonElement h) && h.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in h.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        hashes[prop.Name] = prop.Value.GetString() ?? "";
            }
        }
        if (string.IsNullOrWhiteSpace(fileUrl) || string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException("The Modrinth version has no downloadable file.");

        fileName = Path.GetFileName(fileName);
        if (!IsSupportedFileName(fileName))
            throw new InvalidOperationException("The Modrinth file type is not supported.");

        string subFolder = category == "resourcepacks" ? "resourcepacks" : category == "shaders" ? "shaderpacks" : "mods";
        string relative = subFolder + "/" + fileName;
        string target = Path.Combine(AppPaths.GameDir, subFolder, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        status?.Report("Downloading " + fileName + "...");
        await Downloader.DownloadAsync(_http, fileUrl, target, hashes, null, ct);

        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(fileName);

        var record = new ExtraModRecord
        {
            ProjectId = projectId,
            Title = title,
            Category = category,
            Path = relative,
            Url = fileUrl,
            Hashes = hashes,
            InstalledAt = DateTimeOffset.UtcNow.ToString("o"),
        };

        List<ExtraModRecord> all = ExtraModsStore.Load();
        all.RemoveAll(r => r.ProjectId == projectId);
        all.Add(record);
        ExtraModsStore.Save(all);
        Log.Info($"Modrinth install: {title} ({relative})");
        return record;
    }

    private async Task<List<JsonElement>> FetchVersionsAsync(string url, CancellationToken ct)
    {
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(25), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "PvPPracticeLauncher/2.0 (pvp-practice.pages.dev)");
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token);
        var list = new List<JsonElement>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return list;
        foreach (JsonElement item in doc.RootElement.EnumerateArray())
            list.Add(item.Clone());
        return list;
    }

    private static bool IsSupportedFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    private static bool HasZipFile(JsonElement version)
    {
        if (!version.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement f in files.EnumerateArray())
            if (GetString(f, "filename").EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool MatchesGameVersionPrefix(JsonElement version, string prefix)
    {
        if (!version.TryGetProperty("game_versions", out JsonElement gv) || gv.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement v in gv.EnumerateArray())
        {
            if (v.ValueKind == JsonValueKind.String)
            {
                string? s = v.GetString();
                if (!string.IsNullOrEmpty(s) && (s == prefix || s.StartsWith(prefix + ".", StringComparison.Ordinal)))
                    return true;
            }
        }
        return false;
    }

    private static JsonElement? PickNewestZip(List<JsonElement> versions)
    {
        foreach (JsonElement v in versions)
            if (HasZipFile(v))
                return v;
        return null;
    }

    public void Remove(string projectId)
    {
        List<ExtraModRecord> all = ExtraModsStore.Load();
        ExtraModRecord? record = all.FirstOrDefault(r => r.ProjectId == projectId);
        if (record == null)
            return;
        string path = Path.GetFullPath(Path.Combine(AppPaths.GameDir, record.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (path.StartsWith(Path.GetFullPath(AppPaths.GameDir), StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            try { File.Delete(path); } catch (Exception ex) { Log.Warn("Could not remove extra mod file: " + ex.Message); }
        }
        all.Remove(record);
        ExtraModsStore.Save(all);
        Log.Info("Modrinth remove: " + record.Title);
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
