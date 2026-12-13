using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RiftLive;

public record LpNotice(long GameId, string QueueType, int? LeaguePointsDelta);
public record LpEntry(long GameId, long Played, int Queue, int Champion, string Role, int Delta)
{
    [JsonIgnore] public string Name => Loadout.Champions.GetValueOrDefault(Champion)?.Name ?? $"Champion {Champion}";
    [JsonIgnore] public string Mode => Queue == 420 ? "Solo/Duo" : "Flex";
    [JsonIgnore] public string Line => $"{DateTimeOffset.FromUnixTimeMilliseconds(Played).LocalDateTime:yyyy-MM-dd HH:mm}   ·   {Mode}   ·   {Name}   ·   {Role}   ·   {Delta:+0;-0;0} LP";
}

public record LpHistory(LpEntry[] Entries)
{
    public string Heading => Entries.Length == 0 ? "No verified LP changes yet" : $"LP by champion and role   ·   {Entries.Length} recorded {(Entries.Length == 1 ? "game" : "games")}";
    public string Totals => string.Join("\n", Entries.GroupBy(e => (e.Mode, e.Name, e.Role)).Select(g =>
        $"{g.Key.Mode}   ·   {g.Key.Name}   ·   {g.Key.Role}   ·   {g.Sum(e => (long)e.Delta):+0;-0;0} LP   ({g.Count()})"));

    static string Position(FinishedPlayer player) => player.Timeline switch
    {
        { Lane: "BOTTOM", Role: "DUO_SUPPORT" } => "Support",
        { Lane: "BOTTOM", Role: "DUO_CARRY" } => "Bot",
        { Lane: "MIDDLE" or "MID" } => "Mid",
        { Lane: "TOP" } => "Top",
        { Lane: "JUNGLE" } => "Jungle",
        _ => "Unknown role"
    };

    public static LpHistory Merge(string folder, string puuid, Result[] games, IEnumerable<LpNotice> notices)
    {
        if (string.IsNullOrWhiteSpace(puuid)) throw new JsonException();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(puuid)));
        var path = Path.Combine(folder, $"lp-{hash}.json");
        Directory.CreateDirectory(folder);
        // Serialize the read-modify-write across app instances as well as refreshes.
        using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var entries = File.Exists(path) ? JsonSerializer.Deserialize<List<LpEntry>>(File.ReadAllText(path)) ?? throw new JsonException() : new List<LpEntry>();
        if (entries.Any(e => e == null || e.GameId <= 0 || e.Queue is not (420 or 440) || e.Played is <= 0 or > 253402300799999 || e.Champion <= 0)) throw new JsonException();
        bool changed = false;
        foreach (var r in games)
        {
            var g = r.Game;
            if (g.QueueId is not (420 or 440) || g.GameId <= 0 || g.GameCreation is <= 0 or > 253402300799999 || r.Me.ChampionId <= 0) continue;
            var role = Position(r.Me);
            int index = entries.FindIndex(e => e.GameId == g.GameId && e.Queue == g.QueueId);
            if (index >= 0)
            {
                var saved = entries[index];
                if (saved.Role == "Unknown role" && role != saved.Role &&
                    saved.Champion == r.Me.ChampionId && saved.Played == g.GameCreation)
                {
                    entries[index] = saved with { Role = role };
                    changed = true;
                }
                continue;
            }
            var queue = g.QueueId == 420 ? "RANKED_SOLO_5x5" : "RANKED_FLEX_SR";
            var changes = notices.Where(n => n?.GameId == g.GameId && n.QueueType == queue && n.LeaguePointsDelta.HasValue)
                .Select(n => n.LeaguePointsDelta!.Value).Distinct().ToArray();
            if (changes.Length != 1) continue;
            entries.Add(new(g.GameId, g.GameCreation, g.QueueId, r.Me.ChampionId, role, changes[0]));
            changed = true;
        }
        if (changed)
        {
            var temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(entries));
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        return new(entries.OrderByDescending(e => e.Played).ToArray());
    }
}
