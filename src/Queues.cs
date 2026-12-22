namespace RiftLive;

// League queue, mode and position vocabulary: ids and tokens in, stable keys or display text out.
// Pure and stateless, so the live match, history, lobby, draft, overlay and Riot API can share it
// without linking the public-site parsers.
public static class Queues
{
    public static string Label(string mode) => mode switch { "aram-mayhem" => Lang.T("Mode.AramMayhem"), "aram" => Lang.T("Mode.Aram"), "arena" => Lang.T("Mode.Arena"), "classic" => Lang.T("Mode.Classic"), "urf" => Lang.T("Mode.Urf"), "aram-mayhem-classic" => Lang.T("Mode.MayhemClassic"), _ => Lang.T("Mode.Ranked") };
    public static string? BotLabel(int queue) => queue switch
    {
        870 => Lang.T("Meta.BotIntro"),
        880 => Lang.T("Meta.BotBeginner"),
        890 => Lang.T("Meta.BotIntermediate"),
        _ => null
    };
    public static bool BotRift(int queue) => BotLabel(queue) != null;
    // One queue-name source for the live match, profile history and post-game rows.
    public static string QueueLabel(int queue, string? fallback = null) => BotLabel(queue) ?? queue switch
    {
        420 => Lang.T("Mode.SoloDuo"), 440 => Lang.T("Mode.Flex"), 400 => Lang.T("Mode.NormalDraft"),
        450 => Lang.T("Mode.Aram"), 2400 => Lang.T("Mode.AramMayhem"), 480 => Lang.T("Mode.Swiftplay"),
        490 => Lang.T("Mode.Quickplay"), 710 => Lang.T("Mode.Ranked5"), 1700 or 1710 or 1740 or 1750 => Lang.T("Mode.Arena"),
        4310 => Lang.T("Mode.Classic"), _ => fallback ?? Lang.T("Match.Match")
    };
    public static string? ModeFor(int queue) => queue switch
    {
        _ when BotRift(queue) => "ranked",
        2400 or 2410 or 3270 => "aram-mayhem", 450 or 3220 => "aram",
        400 or 420 or 430 or 440 or 480 or 490 or 710 => "ranked", 1700 or 1710 or 1740 or 1750 => "arena",
        3260 or 3262 or 4310 or 4320 => "classic", 2450 or 3280 => "aram-mayhem-classic",
        900 or 1900 or 740 or 741 => "urf", _ => null
    };
    // Lane tokens stay canonical for lookups; only the display is translated.
    public static string LaneLabel(string lane) => Lane(lane) switch
    {
        "top" => Lang.T("Play.Top"), "jungle" => Lang.T("Play.Jungle"), "mid" => Lang.T("Play.Mid"),
        "adc" => Lang.T("Play.Bot"), "support" => Lang.T("Play.Support"), _ => lane
    };

    public static string Lane(string? position) => position?.ToLowerInvariant() switch
    {
        "top" => "top", "middle" or "mid" => "mid", "jungle" => "jungle", "bottom" or "adc" => "adc",
        "utility" or "support" => "support", _ => ""
    };
}
