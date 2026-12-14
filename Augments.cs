using System.Text.Json;

namespace RiftLive;

// CommunityDragon cherry-augments.json: names and rarity for the Arena/Mayhem augments.
public record Augment(int Id, string Name, string Vietnamese, string Rarity)
{
    public static readonly Augment[] All = Load();

    static Augment[] Load() =>
        JsonSerializer.Deserialize<Row[]>(App.Read("Guide/augments.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Where(row => row.Id > 0 && !string.IsNullOrWhiteSpace(row.Name))
            .Select(row => new Augment(row.Id, row.Name!, row.Vi ?? "", row.Rarity switch
            {
                "kGold" => "Gold", "kPrismatic" => "Prismatic", "kEventChoice" => "Event", _ => "Silver"
            }))
            .DistinctBy(x => x.Id).ToArray();

    record Row(int Id, string? Name, string? Vi, string? Rarity);

    // Names to try when matching OCR text.
    public IEnumerable<string> Names => string.IsNullOrWhiteSpace(Vietnamese) || Vietnamese == Name ? [Name] : [Name, Vietnamese];

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static Augment? Find(int id) => All.FirstOrDefault(x => x.Id == id);

    // Unmatched names keep their text so the hint still shows something.
    public static Augment[] Named(IEnumerable<string> names) => names
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Select(name => All.FirstOrDefault(x => Same(x.Name, name) || Same(x.Vietnamese, name))
            ?? new Augment(0, name, "", ""))
        .ToArray();

    public string Color => Rarity switch
    {
        "Gold" => "#E8B84B", "Prismatic" => "#B07CFF", "Event" => "#56E2C6", "Silver" => "#C0C8D4", _ => "#ABBBCE"
    };
}
