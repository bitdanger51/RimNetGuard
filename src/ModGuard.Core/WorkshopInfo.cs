using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModGuard;

public sealed class WorkshopItem
{
    public long Subs { get; set; } = -1;
    public DateTime Fetched { get; set; }
}

// Public Steam subscriber counts (api.steampowered.com, no key) used only to decide the high-confidence list.
// Cached for a day; on failure the old value is kept, and an unknown count never counts as trusted.
public static class WorkshopInfo
{
    public const long MinSubs = 1000;
    static readonly Regex IdRx = new($@"[\\/]{Edition.Current.SteamAppId}[\\/](\d+)$", RegexOptions.Compiled);

    public static string WorkshopId(ModInfo m) =>
        m.Dirs.Select(d => IdRx.Match(d.TrimEnd('\\', '/'))).FirstOrDefault(x => x.Success)?.Groups[1].Value;

    public static Dictionary<string, WorkshopItem> Get(GamePaths p, ICollection<string> ids, TimeSpan budget)
    {
        var path = Path.Combine(p.GuardDir, "workshop-cache.json");
        Dictionary<string, WorkshopItem> cache;
        try { cache = JsonSerializer.Deserialize<Dictionary<string, WorkshopItem>>(File.ReadAllText(path)) ?? new(); }
        catch { cache = new(); }

        var stale = ids.Where(i => !cache.TryGetValue(i, out var w) || w.Subs < 0 || DateTime.UtcNow - w.Fetched > TimeSpan.FromDays(1)).ToList();
        if (stale.Count > 0)
        {
            try
            {
                using var http = new HttpClient { Timeout = budget };
                using var cts = new CancellationTokenSource(budget);
                foreach (var kv in FetchSubs(http, stale, cts.Token).GetAwaiter().GetResult())
                    cache[kv.Key] = new WorkshopItem { Subs = kv.Value, Fetched = DateTime.UtcNow };
                Directory.CreateDirectory(p.GuardDir);
                File.WriteAllText(path, JsonSerializer.Serialize(cache));
            }
            catch (Exception e) { Log.Write("workshop info failed: " + e.Message); }
        }
        return ids.Where(cache.ContainsKey).ToDictionary(i => i, i => cache[i]);
    }

    static async Task<Dictionary<string, long>> FetchSubs(HttpClient http, List<string> ids, CancellationToken ct)
    {
        var r = new Dictionary<string, long>();
        for (int i = 0; i < ids.Count; i += 100)
        {
            var chunk = ids.Skip(i).Take(100).ToList();
            var form = new List<KeyValuePair<string, string>> { new("itemcount", chunk.Count.ToString()) };
            for (int k = 0; k < chunk.Count; k++) form.Add(new($"publishedfileids[{k}]", chunk[k]));
            using var resp = await http.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", new FormUrlEncodedContent(form), ct);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            foreach (var f in doc.RootElement.GetProperty("response").GetProperty("publishedfiledetails").EnumerateArray())
                if (f.TryGetProperty("subscriptions", out var s) && s.TryGetInt64(out var n))
                    r[f.GetProperty("publishedfileid").GetString()] = n;
        }
        return r;
    }
}
