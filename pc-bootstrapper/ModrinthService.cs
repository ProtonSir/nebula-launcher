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

/// <summary>Modrinth v2 API access, filtered to Minecraft 1.21.11 + Fabric. CurseForge and local .jar uploads are not supported.</summary>
public sealed class ModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    public const string GameVersion = "1.21.11";
    public const string Loader = "fabric";

    private readonly HttpClient _http;

    public ModrinthService(HttpClient http)
    {
        _http = http;
    }

    private static string ProjectType(string category) => category switch
    {
        "resourcepacks" => "resourcepack",
        "shaders" => "shader",
        _ => "mod",
    };

    public async Task<List<ModrinthHit>> SearchAsync(string query, string category, CancellationToken ct)
    {
        var facets = new List<string> { "[\"project_type:" + ProjectType(category) + "\"]", "[\"versions:" + GameVersion + "\"]" };
        if (ProjectType(category) == "mod")
            facets.Add("[\"categories:" + Loader + "\"]");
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
            string author = "";
            if (hit.TryGetProperty("authors", out JsonElement authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
                author = authors[0].TryGetProperty("username", out JsonElement u) ? u.GetString() ?? "" : "";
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
        category = category is "resourcepacks" or "shaders" ? category : "mods";
        string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                     Uri.EscapeDataString("[\"" + Loader + "\"]") + "&game_versions=" + Uri.EscapeDataString("[\"" + GameVersion + "\"]");

        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(25), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "PvPPracticeLauncher/2.0 (pvp-practice.pages.dev)");
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("No Minecraft " + GameVersion + " Fabric version was found on Modrinth for this project.");

        JsonElement version = doc.RootElement[0];
        string versionId = GetString(version, "id");
        string fileUrl = "";
        string fileName = "";
        var hashes = new Dictionary<string, string>();
        if (version.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array)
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
        if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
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
