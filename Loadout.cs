using System.IO;
using System.Text.Json;

namespace RiftLive;

public static class Loadout
{
    static readonly Dictionary<string, GuideEntry> Guide = GuidePane.Catalog.ToDictionary(x => x.Id);
    public static readonly Dictionary<int, GuideEntry> Champions =
        JsonSerializer.Deserialize<Dictionary<int, string>>(App.Read("Guide/champion-ids.json"))!
            .ToDictionary(pair => pair.Key, pair => Guide[pair.Value]);

    static readonly Dictionary<string, int> Trees = new()
    {
        ["Precision"] = 8000, ["Domination"] = 8100, ["Sorcery"] = 8200, ["Inspiration"] = 8300, ["Resolve"] = 8400
    };

    public static readonly Dictionary<int, string> Spells = new()
    {
        [4] = "Flash", [14] = "Ignite", [11] = "Smite", [12] = "Teleport", [7] = "Heal", [21] = "Barrier",
        [1] = "Cleanse", [3] = "Exhaust", [6] = "Ghost", [13] = "Clarity", [32] = "Mark"
    };
    public static readonly Dictionary<int, string>[] Shards =
    [
        new() { [5008] = "Adaptive Force", [5005] = "Attack Speed", [5007] = "Ability Haste" },
        new() { [5008] = "Adaptive Force", [5010] = "Move Speed", [5001] = "Health Scaling" },
        new() { [5011] = "Health", [5013] = "Tenacity", [5001] = "Health Scaling" }
    ];

    public static GuideEntry Spell(int id) => new($"s{id}", "Spells", Spells[id], "", []);

    public static IEnumerable<GuideEntry> Icons(IEnumerable<string> ids) =>
        ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id =>
            Guide.GetValueOrDefault(id) ?? new GuideEntry("", "", $"Unavailable ({id})", "", []));

    public static string Describe(IEnumerable<string> values) =>
        string.Join("  ·  ", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => Guide.GetValueOrDefault(v)?.Name ?? "Unavailable"));

    public static PlayerBuild Suggested(int champion, string[] items, int[] perks)
    {
        string[] slots = ["", "", "", "", "", "", ""];
        string primary = "", secondary = "";
        if (perks.Length == 9)
        {
            for (int i = 0; i < 6; i++)
            {
                var key = $"r{perks[i]}";
                if (!Guide.TryGetValue(key, out var rune) || rune.Tree == null) continue;
                if (i < 4) { primary = rune.Tree; slots[i] = key; }
                else if (rune.Row is >= 1 and <= 3) { secondary = rune.Tree; slots[rune.Row + 3] = key; }
            }
        }
        return new("Meta " + Champions[champion].Name, Champions[champion].Id,
            items.Where(id => Guide.GetValueOrDefault(id)?.Buy == true).Distinct().ToArray(), primary, secondary, slots);
    }

    static int CheckChampion(DraftSession draft, PlayerBuild build)
    {
        var id = draft.Me?.ChampionId ?? 0;
        if (!draft.Active || id <= 0 || Champions.GetValueOrDefault(id)?.Id != build.Champion)
            throw new InvalidOperationException("The build must match your current champion.");
        return id;
    }

    public static object Page(DraftSession draft, PlayerBuild build, int[] shards)
    {
        CheckChampion(draft, build);
        var ids = new List<int>();
        if (build.Primary == null || build.Secondary == null || build.Primary == build.Secondary ||
            !Trees.TryGetValue(build.Primary, out var primary) || !Trees.TryGetValue(build.Secondary, out var secondary) ||
            shards.Length != 3 || !shards.Select((id, i) => Shards[i].ContainsKey(id)).All(valid => valid) || build.Runes.Length != 7)
            throw new InvalidOperationException("Choose valid rune paths and shards.");
        for (int i = 0; i < build.Runes.Length; i++)
        {
            var key = build.Runes[i];
            if (i >= 4 && key == "") continue;
            if (key == null || !Guide.TryGetValue(key, out var rune) || rune.Tree != (i < 4 ? build.Primary : build.Secondary)
                || rune.Row != (i < 4 ? i : i - 3) || !int.TryParse(key.AsSpan(1), out var id))
                throw new InvalidOperationException("This rune setup is no longer available. Update the saved build.");
            ids.Add(id);
        }
        if (ids.Count != 6) throw new InvalidOperationException("Select exactly two secondary runes.");
        return new { name = "Rift Live · " + build.Name[..Math.Min(16, build.Name.Length)], primaryStyleId = primary,
            subStyleId = secondary, selectedPerkIds = ids.Concat(shards).ToArray(), current = true };
    }

    static string Digest(string content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)))[..24];

    public static void Install(string leagueFolder, DraftSession draft, PlayerBuild[] sets)
    {
        if (sets.Length == 0) throw new InvalidOperationException("No available builds.");
        var paths = sets.Take(3).Select((build, i) => WriteItems(leagueFolder, draft, build, i)).ToArray();
        // A user-edited set no longer has our original digest. Never remove it or a manual export.
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(paths[0])!, "RiftLive-auto-*.json"))
        {
            if (paths.Contains(path, StringComparer.OrdinalIgnoreCase) || new FileInfo(path).Length > 65536 ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            if (Path.GetFileName(path) == $"RiftLive-auto-{Digest(File.ReadAllText(path))}.json") File.Delete(path);
        }
    }

    public static void AddItems(string leagueFolder, DraftSession draft, PlayerBuild build) =>
        WriteItems(leagueFolder, draft, build, null);

    static string WriteItems(string leagueFolder, DraftSession draft, PlayerBuild build, int? order)
    {
        if (draft.Source == "classic") throw new InvalidOperationException("Use League Client for Classic items.");
        var champion = CheckChampion(draft, build);
        string[] items = build.Items.Where(x => !string.IsNullOrEmpty(x)).ToArray();
        if (items.Length == 0 || items.Any(id => Guide.GetValueOrDefault(id)?.Buy != true))
            throw new InvalidOperationException("Update the items in this saved build.");
        var title = "Rift Live · " + build.Name;
        var body = JsonSerializer.Serialize(new { title, type = "custom", map = "any", mode = "any",
            associatedChampions = new[] { champion }, associatedMaps = Array.Empty<int>(), priority = order == 0, sortrank = 100 - (order ?? 100),
            blocks = new[] { new { type = title, items = items.Select(id => new { id, count = 1 }) } } });
        // Only use the bundled champion key in paths, never a build name or a value read from a save.
        var folder = Path.Combine(leagueFolder, "Config", "Champions", Champions[champion].Id, "Recommended");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"RiftLive-{(order == null ? "" : "auto-")}{Digest(body)}.json");
        if (File.Exists(path))
        {
            if (order != null && File.ReadAllText(path) == body) return path;
            throw new InvalidOperationException("This item set already exists.");
        }
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, body);
            File.Move(temp, path, false);
        }
        finally { File.Delete(temp); }
        return path;
    }
}
