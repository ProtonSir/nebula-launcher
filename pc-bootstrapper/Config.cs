using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PvPPractice;

public sealed class LauncherConfig
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("installed_pack_version")]
    public string InstalledPackVersion { get; set; } = "";

    /// <summary>0 means auto (50% of system RAM, clamped to 2048..4096 MB).</summary>
    [JsonPropertyName("ram_mb")]
    public int RamMb { get; set; } = 0;

    [JsonPropertyName("installed_mc_version")]
    public string InstalledMcVersion { get; set; } = "";

    [JsonPropertyName("installed_fabric_version")]
    public string InstalledFabricVersion { get; set; } = "";
}

public static class UserName
{
    private static readonly Regex Pattern = new("^[a-zA-Z0-9_]{3,16}$", RegexOptions.Compiled);

    public static bool IsValid(string? name) => !string.IsNullOrEmpty(name) && Pattern.IsMatch(name);
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static LauncherConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigPath))
            {
                var config = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(AppPaths.ConfigPath), Options);
                if (config != null)
                {
                    config.Username ??= "";
                    config.InstalledPackVersion ??= "";
                    config.InstalledMcVersion ??= "";
                    config.InstalledFabricVersion ??= "";
                    return config;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read config.json: " + ex.Message);
        }
        return new LauncherConfig();
    }

    public static void Save(LauncherConfig config)
    {
        Directory.CreateDirectory(AppPaths.Root);
        string temp = AppPaths.ConfigPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));
        File.Move(temp, AppPaths.ConfigPath, true);
    }
}

public sealed class ManagedState
{
    [JsonPropertyName("pack_version")]
    public string PackVersion { get; set; } = "";

    [JsonPropertyName("minecraft_version")]
    public string MinecraftVersion { get; set; } = "";

    [JsonPropertyName("fabric_loader_version")]
    public string FabricLoaderVersion { get; set; } = "";

    [JsonPropertyName("files")]
    public List<string> Files { get; set; } = new();
}

public static class ManagedFilesStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ManagedState Load()
    {
        try
        {
            if (File.Exists(AppPaths.ManagedFilesPath))
            {
                var state = JsonSerializer.Deserialize<ManagedState>(File.ReadAllText(AppPaths.ManagedFilesPath), Options);
                if (state != null)
                {
                    state.PackVersion ??= "";
                    state.MinecraftVersion ??= "";
                    state.FabricLoaderVersion ??= "";
                    state.Files ??= new List<string>();
                    return state;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read managed_files.json: " + ex.Message);
        }
        return new ManagedState();
    }

    public static void Save(ManagedState state)
    {
        Directory.CreateDirectory(AppPaths.Root);
        string temp = AppPaths.ManagedFilesPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Options));
        File.Move(temp, AppPaths.ManagedFilesPath, true);
    }
}
