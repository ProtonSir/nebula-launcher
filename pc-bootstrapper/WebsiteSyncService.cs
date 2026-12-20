using System.Text.Json;
using System.Text.Json.Serialization;

namespace PvPPractice;

public sealed class LeaderboardEntry
{
    public int Rank { get; set; }
    public string Name { get; set; } = "";
    public int Points { get; set; }
    public string Tier { get; set; } = "";
    public int Streak { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
}

public sealed class LeaderboardData
{
    public string Filter { get; set; } = "overall";
    public string SeasonName { get; set; } = "";
    public string Status { get; set; } = "offline";
    public List<LeaderboardEntry> Entries { get; set; } = new();
    public long FetchedAtMs { get; set; }
    public bool FromCache { get; set; }
}

public sealed class PlayerStanding
{
    public string Name { get; set; } = "";
    public int Rank { get; set; }
    public int Points { get; set; }
    public string Tier { get; set; } = "";
    public int Streak { get; set; }
    public int PointsToNext { get; set; }
}

/// <summary>
/// Reads the Cloudflare-cached leaderboard JSON. Data is cached in memory for 5 minutes;
/// switching between Leaderboard, My Profile and Friends uses the cache with no new requests.
/// </summary>
public sealed class WebsiteSyncService
{
    public const string ApiBase = "https://pvp-practice-api.protonsir.workers.dev";
    public const string PagesBase = "https://pvp-practice.pages.dev";
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime At, LeaderboardData Data)> _boards = new();
    private readonly Dictionary<string, (DateTime At, PlayerStanding? Data)> _players = new();

    public async Task<LeaderboardData> GetLeaderboardAsync(string filter, CancellationToken ct)
    {
        filter = filter is "today" or "weekly" ? filter : "overall";
        lock (_lock)
        {
            if (_boards.TryGetValue(filter, out var hit) && DateTime.UtcNow - hit.At < CacheTime)
            {
                hit.Data.FromCache = true;
                return hit.Data;
            }
        }

        LeaderboardData? fresh = await FetchBoardAsync(filter, ct);
        lock (_lock)
        {
            if (fresh != null)
            {
                _boards[filter] = (DateTime.UtcNow, fresh);
                return fresh;
            }
            if (_boards.TryGetValue(filter, out var stale))
            {
                stale.Data.FromCache = true;
                return stale.Data;
            }
        }

        return new LeaderboardData
        {
            Filter = filter,
            Status = "offline",
            FetchedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    private async Task<LeaderboardData?> FetchBoardAsync(string filter, CancellationToken ct)
    {
        string query = "board=" + Uri.EscapeDataString(filter) + "&mode=overall";
        string[] urls =
        {
            ApiBase + "/api/leaderboard?" + query,
            PagesBase + "/api/leaderboard?" + query,
        };

        foreach (string url in urls)
        {
            try
            {
                using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), ct);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Origin", PagesBase);
                request.Headers.TryAddWithoutValidation("Referer", PagesBase + "/");
                using HttpResponseMessage response = await Net.Client.SendAsync(request, cts.Token);
                string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!response.IsSuccessStatusCode || !contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn($"Leaderboard endpoint returned HTTP {(int)response.StatusCode} ({contentType}): {url}");
                    continue;
                }
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                var data = new LeaderboardData
                {
                    Filter = filter,
                    Status = "ok",
                    FetchedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                };
                if (root.TryGetProperty("season", out JsonElement season) && season.TryGetProperty("name", out JsonElement seasonName))
                    data.SeasonName = seasonName.GetString() ?? "";
                if (root.TryGetProperty("entries", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in entries.EnumerateArray())
                    {
                        data.Entries.Add(new LeaderboardEntry
                        {
                            Rank = GetInt(e, "rank"),
                            Name = GetString(e, "playerName"),
                            Points = GetInt(e, "points"),
                            Tier = GetString(e, "tierName"),
                            Streak = GetInt(e, "currentStreak"),
                            Wins = GetInt(e, "wins"),
                            Losses = GetInt(e, "losses"),
                        });
                    }
                }
                Log.Info($"Leaderboard '{filter}' loaded: {data.Entries.Count} entries from {url}");
                return data;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.Warn($"Leaderboard fetch failed ({url}): {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>Looks up one player's global standing (cached 5 minutes). Returns null when the player is unknown.</summary>
    public async Task<PlayerStanding?> GetPlayerAsync(string ign, CancellationToken ct)
    {
        if (!UserName.IsValid(ign))
            return null;
        string key = ign.ToLowerInvariant();
        lock (_lock)
        {
            if (_players.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheTime)
                return hit.Data;
        }

        PlayerStanding? standing = null;
        try
        {
            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), ct);
            string url = ApiBase + "/api/player/" + Uri.EscapeDataString(ign);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Origin", PagesBase);
            using HttpResponseMessage response = await Net.Client.SendAsync(request, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement e = doc.RootElement;
                standing = new PlayerStanding
                {
                    Name = GetString(e, "playerName"),
                    Rank = GetInt(e, "overallRank"),
                    Points = GetInt(e, "overallPoints"),
                    Tier = GetString(e, "overallRankName"),
                    Streak = GetInt(e, "currentStreak"),
                    PointsToNext = GetInt(e, "pointsToNextRank"),
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Warn("Player standing fetch failed: " + ex.Message);
        }

        lock (_lock)
        {
            _players[key] = (DateTime.UtcNow, standing);
        }
        return standing;
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i))
            return i;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d))
            return (int)Math.Round(d);
        return 0;
    }
}
