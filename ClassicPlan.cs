using System.IO;
using System.Text.Json;

namespace RiftLive;

public class ClassicPlan
{
    record Mastery(int Id, string Name, int RowIndex, int MaxRank, int RequiresMastery);
    record Row(int PointsRequired, Mastery?[] Masteries);
    record Tree(string Name, Row[] Rows);
    record Catalog(Tree[] Trees);

    public static ListingRow[] MasteryCatalog(string json)
    {
        var catalog = JsonSerializer.Deserialize<Catalog>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (catalog?.Trees is not { Length: 3 }) throw new FormatException();
        var entries = new Dictionary<int, ListingRow>();
        foreach (var tree in catalog.Trees)
        {
            if (tree?.Rows is not { Length: 6 }) throw new FormatException();
            foreach (var row in tree.Rows)
            {
                if (row?.Masteries == null) throw new FormatException();
                foreach (var m in row.Masteries.OfType<Mastery>())
                {
                    var entry = new ListingRow(m.Name, "", null, m.Id, m.MaxRank, m.RequiresMastery);
                    if (string.IsNullOrWhiteSpace(m.Name) || m.MaxRank is < 1 or > 30 || entry.Group != tree.Name ||
                        entry.Tier is < 1 or > 6 || entry.Tier != m.RowIndex + 1 || row.PointsRequired != 4 * m.RowIndex ||
                        entries.ContainsKey(m.Id)) throw new FormatException();
                    var detail = Lang.T("Plan.Row", Meta.MasteryGroup(entry.Group), entry.Tier, entry.Max);
                    if (entry.Requires != 0)
                    {
                        if (!entries.TryGetValue(entry.Requires, out var parent) || parent.Group != entry.Group || parent.Tier >= entry.Tier)
                            throw new FormatException();
                        detail += Lang.T("Plan.Requires", parent.Name, parent.Max);
                    }
                    entries.Add(m.Id, entry with { Detail = detail });
                }
            }
        }
        return entries.Values.ToArray();
    }

    readonly Dictionary<ListingRow, int> points = [];
    public int Count => points.Values.Sum();
    public string Summary => string.Join("  ·  ", points.Select(p => $"{p.Key.Name} ×{p.Value}"));

    public void Save(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(points.OrderBy(p => p.Key.Tier)
                .SelectMany(p => Enumerable.Repeat(p.Key.Name, p.Value))));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public static ClassicPlan Load(string path, ListingRow[] rows)
    {
        if (new FileInfo(path).Length > 16384) throw new JsonException();
        var names = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path));
        if (names is not { Length: > 0 and <= 30 }) throw new JsonException();
        var plan = new ClassicPlan();
        foreach (var name in names)
        {
            var matches = rows.Where(r => r.Name == name).ToArray();
            if (matches.Length != 1 || !plan.Change(matches[0], 1)) throw new JsonException();
        }
        return plan;
    }

    public bool Change(ListingRow item, int delta)
    {
        if (delta is not (-1 or 1) || Count + delta > 30) return false;
        var next = points.GetValueOrDefault(item) + delta;
        if (next < 0) return false;
        var group = points.Where(p => p.Key.Group == item.Group);
        if (item.MasteryId == 0)
        {
            int slots = item.Group switch { "Quintessence" => 3, "Mark" or "Seal" or "Glyph" => 9, _ => 0 };
            if (group.Sum(p => p.Value) + delta > slots) return false;
        }
        else
        {
            if (next > item.Max || item.Tier is < 1 or > 6) return false;
            if (next > 0 && item.Requires != 0 && !group.Any(p => p.Key.MasteryId == item.Requires && p.Value == p.Key.Max)) return false;
            if (delta < 0 && group.Any(p => p.Key.Requires == item.MasteryId)) return false;
            foreach (int tier in group.Select(p => p.Key.Tier).Append(item.Tier).Distinct())
            {
                int before = group.Where(p => p.Key.Tier < tier).Sum(p => p.Value);
                if (item.Tier < tier) before += delta;
                if (before < 4 * (tier - 1)) return false;
            }
        }
        if (next == 0) points.Remove(item);
        else points[item] = next;
        return true;
    }
}
