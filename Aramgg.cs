using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace RiftLive;

public static class Aramgg
{
    const string Api = "https://data.dtodo.cn/api/v1/en/";
    static readonly string Folder = Path.Combine(Path.GetDirectoryName(Preferences.FilePath)!, "aramgg");
    public record Stat(int Id, int Rank, int Total, double? Win, double? Pick, int Games);
    record Snapshot(string Version, Stat[] Rows, int Champion = 0, bool Demo = false);
    record Manifest(string Version, int[] Champions, bool Demo = false);

    // Calls are serialized on the UI dispatcher; OCR only reads the last committed file.
    public sealed class StaticFeed(string folder, Func<string, CancellationToken, Task<string>> get)
    {
        Manifest? manifest;
        readonly Dictionary<int, DateTime> nextRead = [];
        DateTime nextCheck;
        bool busy;

        public async Task<bool> Poll(int champion, CancellationToken token)
        {
            if (busy || token.IsCancellationRequested) return false;
            busy = true;
            try
            {
                var now = DateTime.UtcNow;
                if (now >= nextCheck)
                {
                    nextCheck = now.AddMinutes(5);
                    var update = JsonSerializer.Deserialize<Manifest>(await get("manifest.json", token));
                    if (update is not { Version.Length: > 0 and <= 32, Champions.Length: > 0 and <= 1000 }) return false;
                    if (update.Version != manifest?.Version) nextRead.Clear();
                    manifest = update;
                    nextCheck = now.AddHours(1);
                }
                if (champion <= 0 || manifest is not { Demo: false } || !manifest.Champions.Contains(champion) ||
                    nextRead.GetValueOrDefault(champion) > now) return false;
                nextRead[champion] = now.AddMinutes(5);
                var path = Path.Combine(folder, $"{champion}.json");
                if (Read(path)?.Version == manifest.Version)
                {
                    nextRead[champion] = nextCheck;
                    return false;
                }
                var data = JsonSerializer.Deserialize<Snapshot>(await get($"{champion}.json", token));
                if (!Valid(data) || data!.Champion != champion || data.Version != manifest.Version) return false;
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(folder);
                Write(path, data);
                nextRead[champion] = nextCheck;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or JsonException or OperationCanceledException)
            {
                return false;
            }
            finally { busy = false; }
        }
    }

    public static StaticFeed CreateFeed()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(typeof(Aramgg).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "RiftLiveDataUrl").Value!),
            Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1_000_000
        };
        return new StaticFeed(Folder, http.GetStringAsync);
    }

    static bool Valid(Snapshot? entry) => entry is { Demo: false, Rows.Length: > 0 and <= 2000, Version.Length: > 0 and <= 64 } &&
        entry.Rows.All(r => r is { Id: > 0, Rank: > 0, Games: >= 0, Total: <= 1_000_000, Win: null or >= 0 and <= 1, Pick: null or >= 0 and <= 1 }
            && r.Rank <= r.Total) && entry.Rows.DistinctBy(r => r.Id).Count() == entry.Rows.Length;

    static void Write(string path, Snapshot data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(data));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public static Stat[] Parse(string json, int champion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) throw new JsonException();
        var tuple = root[0].ValueKind == JsonValueKind.Array ? root[0] : root;
        if (tuple.GetArrayLength() < 2 || !int.TryParse(tuple[0].ToString(), out var id) || id != champion ||
            tuple[1].ValueKind != JsonValueKind.String) throw new JsonException();
        using var payload = JsonDocument.Parse(tuple[1].GetString()!);
        if (!payload.RootElement.TryGetProperty("augments", out var augments) || augments.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        var rows = new List<Stat>();
        foreach (var item in augments.EnumerateObject())
        {
            if (!int.TryParse(item.Name, out var augment) || augment <= 0) continue;
            var s = item.Value;
            if (s.ValueKind != JsonValueKind.Object) continue;
            int Number(string name) => s.TryGetProperty(name, out var value) && int.TryParse(value.ToString(), out var n) ? n : 0;
            double? Rate(string name, string legacy) => (s.TryGetProperty(name, out var value) || s.TryGetProperty(legacy, out value)) &&
                double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate) && rate is >= 0 and <= 1 ? rate : null;
            int rank = Number("rank"), total = Number("total");
            if (rank <= 0 || rank > total) continue;
            rows.Add(new(augment, rank, total, Rate("winRate", "win_rate"), Rate("pickRate", "pick_rate"),
                Math.Max(Number("games"), Number("num_games"))));
        }
        return rows.Count > 0 ? rows.ToArray() : throw new JsonException("No ranked augments");
    }

    static Snapshot? Read(string path)
    {
        try
        {
            var entry = File.Exists(path) ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)) : null;
            return Valid(entry) ? entry : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static Stat[] Cached(int champion) => Read(Path.Combine(Folder, $"{champion}.json"))?.Rows ?? [];

    public static async Task Sync(string folder, IEnumerable<int> champions, string version,
        Func<int, Task<string>> fetch, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(version)) throw new JsonException();
        Directory.CreateDirectory(folder);
        using var guard = File.Open(Path.Combine(folder, "sync.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        foreach (var id in champions)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, $"{id}.json");
            if (Read(path)?.Version == version) continue;
            var rows = Parse(await fetch(id).ConfigureAwait(false), id);
            Write(path, new Snapshot(version, rows, id));
        }
    }

    public static async Task Refresh(string key, CancellationToken token)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { BaseAddress = new Uri(Api), Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 6_000_000 };
            using var config = JsonDocument.Parse(await http.GetStringAsync("config.json", token));
            var version = config.RootElement.GetProperty("dataVersion").GetString() ?? throw new JsonException();
            http.DefaultRequestHeaders.Authorization = new("Bearer", key.Trim());
            var ids = Loadout.Champions.Keys.ToArray();
            await Sync(Folder, ids, version, async id =>
            {
                await Task.Delay(1100, token).ConfigureAwait(false);
                return await http.GetStringAsync($"data/champion-augments/{id}.json", token).ConfigureAwait(false);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or FormatException or KeyNotFoundException or OperationCanceledException)
        {
            // Never log the request or credentials.
            System.Diagnostics.Trace.WriteLine($"ARAMGG sync stopped: {ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode}");
        }
    }
}
