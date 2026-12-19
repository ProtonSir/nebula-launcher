using System.Text.Json.Serialization;

namespace PvPPractice;

/// <summary>Contents of pc-manifest.json hosted on Cloudflare Pages.</summary>
public sealed class PackManifest
{
    [JsonPropertyName("pack_version")]
    public string PackVersion { get; set; } = "";

    [JsonPropertyName("minecraft_version")]
    public string MinecraftVersion { get; set; } = "";

    [JsonPropertyName("fabric_loader_version")]
    public string FabricLoaderVersion { get; set; } = "";

    [JsonPropertyName("mrpack_url")]
    public string MrpackUrl { get; set; } = "";

    [JsonPropertyName("mrpack_sha256")]
    public string MrpackSha256 { get; set; } = "";
}

public readonly record struct ProgressUpdate(string Status, double? Fraction);

public sealed class SyncResult
{
    public string PackVersion { get; init; } = "";
    public string MinecraftVersion { get; init; } = "";
    public string FabricLoaderVersion { get; init; } = "";
    public bool OfflineFallback { get; init; }
}
