using System.Text.Json;
using System.Windows.Media;

namespace RiftLive;

// CommunityDragon cherry-augments.json: names and rarity for the Arena/Mayhem augments.
public record Augment(int Id, string Name, string Vietnamese, string Rarity, string? Icon = null, string? LargeIcon = null, string? Description = null)
{
    // CommunityDragon serves the icons under the lowercased asset path without the /lol-game-data prefix.
    const string IconBase = "https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/default";
    // Follows the language setting; English stays the fallback.
    public string Label => Lang.Vietnamese && Vietnamese != "" ? Vietnamese : Name;
    public string Other => Lang.Vietnamese ? Name : Vietnamese;
    public string RarityLabel => Rarity switch
    {
        "Gold" => Lang.T("Rarity.Gold"), "Silver" => Lang.T("Rarity.Silver"),
        "Prismatic" => Lang.T("Rarity.Prismatic"), "Event" => Lang.T("Rarity.Event"), _ => Rarity
    };
    public string? IconUrl => Icon == null ? null : IconBase + "/assets/" + Relative(Icon);
    public string? LargeIconUrl => LargeIcon == null ? null : IconBase + "/assets/" + Relative(LargeIcon);
    public ImageSource? LargeIconImage => Icons.Get(LargeIconUrl);

    // Stored paths repeat the asset root ("/lol-game-data/assets/ASSETS/..."); the CDN serves one lowercase "assets".
    static string Relative(string icon) => string.Join("/", icon.ToLowerInvariant()
        .Split('/', StringSplitOptions.RemoveEmptyEntries).SkipWhile(part => part is "lol-game-data" or "assets"));

    public static readonly Augment[] All = Load();

    static Augment[] Load() =>
        JsonSerializer.Deserialize<Row[]>(App.Read("Guide/augments.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Where(row => row.Id > 0 && !string.IsNullOrWhiteSpace(row.Name))
            .Select(row => new Augment(row.Id, row.Name!, row.Vi ?? "", row.Rarity switch
            {
                "kGold" => "Gold", "kPrismatic" => "Prismatic", "kEventChoice" => "Event", _ => "Silver"
            }, row.Icon, row.LargeIcon, row.Description))
            .DistinctBy(x => x.Id).ToArray();

    record Row(int Id, string? Name, string? Vi, string? Rarity, string? Icon, string? LargeIcon, string? Description);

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
        "Gold" => Palette.Hex("Accent.GoldRarity"), "Prismatic" => Palette.Hex("Accent.Purple"), "Event" => Palette.Hex("Accent.Teal"),
        "Silver" => Palette.Hex("Accent.Silver"), _ => Palette.Hex("Accent.Neutral")
    };
}
