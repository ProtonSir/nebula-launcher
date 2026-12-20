using System.Text.Json;

namespace PvPPractice;

public sealed class ModrinthHit
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "mods";
    public long Downloads { get; set; }
    public string IconUrl { get; set; } = "";
}

public sealed class ModrinthGalleryItem
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Featured { get; set; }
}

public sealed class ModrinthProjectDetails
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Body { get; set; } = "";
    public string ProjectType { get; set; } = "mod";
    public string Category { get; set; } = "mods";
    public string IconUrl { get; set; } = "";
    public long Downloads { get; set; }
    public long Followers { get; set; }
    public List<string> Categories { get; set; } = new();
    public List<string> Loaders { get; set; } = new();
    public List<string> GameVersions { get; set; } = new();
    public string License { get; set; } = "";
    public string Updated { get; set; } = "";
    public string Published { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string IssuesUrl { get; set; } = "";
    public string WikiUrl { get; set; } = "";
    public string ProjectUrl { get; set; } = "";
    public List<ModrinthGalleryItem> Gallery { get; set; } = new();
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
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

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
                Slug = GetString(hit, "slug"),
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

    public async Task<ModrinthProjectDetails> GetProjectDetailsAsync(string projectId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new InvalidOperationException("Modrinth project id is missing.");

        string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId.Trim());
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "PvPPracticeLauncher/2.0 (pvp-practice.pages.dev)");
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        string pType = GetString(root, "project_type");
        string slug = GetString(root, "slug");
        string cat = pType switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaders",
            _ => "mods",
        };
        string pathType = pType switch
        {
            "resourcepack" => "resourcepack",
            "shader" => "shader",
            _ => "mod",
        };

        var details = new ModrinthProjectDetails
        {
            ProjectId = GetString(root, "id"),
            Slug = slug,
            Title = GetString(root, "title"),
            Description = GetString(root, "description"),
            Body = GetString(root, "body"),
            ProjectType = pType,
            Category = cat,
            IconUrl = GetString(root, "icon_url"),
            Downloads = root.TryGetProperty("downloads", out JsonElement d) && d.TryGetInt64(out long dl) ? dl : 0,
            Followers = root.TryGetProperty("followers", out JsonElement fl) && fl.TryGetInt64(out long flv) ? flv : 0,
            Updated = GetString(root, "updated"),
            Published = GetString(root, "published"),
            SourceUrl = GetString(root, "source_url"),
            IssuesUrl = GetString(root, "issues_url"),
            WikiUrl = GetString(root, "wiki_url"),
            ProjectUrl = !string.IsNullOrWhiteSpace(slug)
                ? "https://modrinth.com/" + pathType + "/" + slug
                : "https://modrinth.com/project/" + projectId,
        };

        if (root.TryGetProperty("license", out JsonElement lic) && lic.ValueKind == JsonValueKind.Object)
        {
            string licName = GetString(lic, "name");
            string licId = GetString(lic, "id");
            details.License = !string.IsNullOrWhiteSpace(licName) ? licName : licId;
        }
        if (root.TryGetProperty("categories", out JsonElement cats) && cats.ValueKind == JsonValueKind.Array)
            foreach (JsonElement c in cats.EnumerateArray())
                if (c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                    details.Categories.Add(c.GetString()!);
        if (root.TryGetProperty("loaders", out JsonElement loaders) && loaders.ValueKind == JsonValueKind.Array)
            foreach (JsonElement l in loaders.EnumerateArray())
                if (l.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(l.GetString()))
                    details.Loaders.Add(l.GetString()!);
        if (root.TryGetProperty("game_versions", out JsonElement gvs) && gvs.ValueKind == JsonValueKind.Array)
            foreach (JsonElement gv in gvs.EnumerateArray())
                if (gv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(gv.GetString()))
                    details.GameVersions.Add(gv.GetString()!);
        if (root.TryGetProperty("gallery", out JsonElement gal) && gal.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement g in gal.EnumerateArray())
            {
                string gUrl = GetString(g, "url");
                if (string.IsNullOrWhiteSpace(gUrl)) continue;
                details.Gallery.Add(new ModrinthGalleryItem
                {
                    Url = gUrl,
                    Title = GetString(g, "title"),
                    Description = GetString(g, "description"),
                    Featured = g.TryGetProperty("featured", out JsonElement feat) && feat.ValueKind == JsonValueKind.True,
                });
            }
        }
        return details;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _iconCache =
        new(StringComparer.OrdinalIgnoreCase);

    public string GetCachedIcon(string? projectId) =>
        !string.IsNullOrWhiteSpace(projectId) && _iconCache.TryGetValue(projectId, out string? url) ? url : "";

    /// <summary>
    /// Batch-fetches Modrinth icon_url values for installed project IDs in a single API call
    /// and caches them for the session so Installed mods show real logos just like Browse.
    /// </summary>
    public async Task FetchIconsBatchAsync(IEnumerable<string> projectIds, CancellationToken ct)
    {
        List<string> missing = projectIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && !_iconCache.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();
        if (missing.Count == 0) return;
        try
        {
            string idsJson = JsonSerializer.Serialize(missing);
            string url = ApiBase + "/projects?ids=" + Uri.EscapeDataString(idsJson);
            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(12), ct);
            using HttpResponseMessage response = await _http.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string id = GetString(item, "id");
                string icon = GetString(item, "icon_url");
                if (!string.IsNullOrWhiteSpace(id))
                    _iconCache[id] = icon;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Modrinth batch icon lookup failed: " + ex.Message);
        }
    }

    /// <summary>Installs the newest compatible file for a Modrinth project into the game folder.</summary>
    public async Task<ExtraModRecord> InstallAsync(
        string projectId,
        string title,
        string category,
        IProgress<string>? status,
        CancellationToken ct,
        IProgress<double>? downloadProgress = null)
    {
        category = NormalizeCategory(category);
        status?.Report("Finding compatible " + (category == "resourcepacks" ? "resource pack" : category == "shaders" ? "shader" : "Fabric 1.21.11 mod") + " version...");

        JsonElement version = default;
        bool hasVersion = false;

        if (category == "mods")
        {
            string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                         Uri.EscapeDataString("[\"" + Loader + "\"]") + "&game_versions=" +
                         Uri.EscapeDataString("[\"" + GameVersion + "\"]");
            List<JsonElement> list = await FetchVersionsAsync(url, ct).ConfigureAwait(false);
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
            List<JsonElement> list = await FetchVersionsAsync(url, ct).ConfigureAwait(false);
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
            List<JsonElement> list = await FetchVersionsAsync(irisUrl, ct).ConfigureAwait(false);
            JsonElement? chosen = PickNewestZip(list);
            if (!chosen.HasValue)
            {
                string anyUrl = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version";
                list = await FetchVersionsAsync(anyUrl, ct).ConfigureAwait(false);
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
        try
        {
            await Downloader.DownloadAsync(_http, fileUrl, target, hashes, downloadProgress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user: remove the partial download and any half-written target file.
            DeleteFileQuietly(target);
            DeleteFileQuietly(target + ".part");
            throw;
        }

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
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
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

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not delete partial Modrinth file: " + ex.Message);
        }
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
