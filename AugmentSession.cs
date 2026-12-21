using System.Windows;

namespace RiftLive;

// The decisions behind the Mayhem augment overlay: which offer is shown, which augment the player
// confirmed, and the tip lines that follow. No WPF window, no OCR and no network, so the rules can be
// tested on their own while Overlay keeps the interop, the drawing and the timers.
public sealed class AugmentSession
{
    readonly MayhemAdvice.ElixirClock elixir = new();
    AugmentReading[] readings = [];
    Augment? chosen;

    public AugmentReading[] Readings => readings;
    public Augment? Chosen => chosen;
    public int ChosenId => chosen?.Id ?? 0;

    // A new offer drops a choice made on the previous one.
    public void Offer(AugmentReading[] offer)
    {
        readings = offer;
        if (offer.All(reading => reading.Augment.Id != ChosenId)) chosen = null;
    }

    // The offer expires before its confirmed choice stops affecting build advice.
    public void CloseOffer() => readings = [];

    public void Clear()
    {
        CloseOffer();
        chosen = null;
    }

    // Leaving Mayhem (or the match) clears everything; a live Mayhem match changes nothing.
    public void Update(Match? match)
    {
        if (match?.Mode != "ARAM Mayhem") Clear();
    }

    // Clicking the chosen badge again clears it; anything else selects it.
    public void Choose(int id)
    {
        var (next, chosenNow) = Toggle(ChosenId, id);
        chosen = chosenNow ? readings.FirstOrDefault(reading => reading.Augment.Id == next)?.Augment : null;
    }

    public AugmentView View(Match? match, MayhemAugment[] stats)
    {
        var traits = match?.Me is { } player ? LiveTips.Traits(player.ChampionId) : default;
        var picks = MayhemAdvice.Pick(readings.Select(reading => reading.Augment).ToArray(), stats, traits.Magic, traits.Physical);
        var best = picks.FirstOrDefault()?.Augment.Id;
        var badges = readings.Select(reading =>
        {
            var stat = stats.FirstOrDefault(entry => entry.Id == reading.Augment.Id);
            return new AugmentBadge(reading, stat?.Grade(stats) ?? "?", stat,
                reading.Augment.Id == ChosenId, reading.Augment.Id == best);
        }).ToArray();
        return new AugmentView(badges, string.Join("\n", picks.Select(pick => pick.Line)), Hints(match));
    }

    // Mayhem-only hints: each is a heuristic and says why, so the player can judge it.
    // This updates the elixir clock (a gold-drop inference), the only state behind the text.
    string Hints(Match? match)
    {
        if (match is not { Mode: "ARAM Mayhem", Me: { } me }) return "";
        var lines = new List<string>();
        if (ChosenLine(chosen) is { Length: > 0 } chosenLine) lines.Add(chosenLine);
        if (MayhemAdvice.Anvil(me.ChampionId, match, chosen) is { } anvil)
            lines.Add(Lang.T("Mayhem.Anvil", anvil.Shard, anvil.Reason));
        if (MayhemAdvice.Elixir(me.ChampionId, match, elixir.DrunkAt, chosen) is { } elixirAdvice)
        {
            elixir.Update(match.Seconds, match.MyGold, elixirAdvice.State);
            lines.Add(Lang.T("Mayhem.Elixir", elixirAdvice.Elixir, Lang.T("Mayhem.State." + elixirAdvice.State.Replace(" ", "")), elixirAdvice.Reason));
        }
        if (MayhemAdvice.Boots(match) is { Sell: true } boots)
            lines.Add(Lang.T("Mayhem.Boots", boots.Reason));
        return string.Join("\n", lines);
    }

    public static string ChosenLine(Augment? chosen) => chosen == null ? "" : Lang.T("Mayhem.Chosen", chosen.Label);

    // Clicking the chosen badge again clears it; anything else selects it.
    public static (int Id, bool Chosen) Toggle(int chosenId, int clickedId) => chosenId == clickedId ? (0, false) : (clickedId, true);
}

public record AugmentBadge(AugmentReading Reading, string Grade, MayhemAugment? Stat, bool Chosen, bool Priority);
public record AugmentView(AugmentBadge[] Badges, string Picks, string Hints);
