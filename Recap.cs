using System.Windows;
using System.Windows.Media;

namespace RiftLive;

public record Recap(Match Last, string Summary, PointCollection Chart)
{
    public GuideEntry[] Items => Totals.Inventory(Last.MyItems);
    public string Notice => Last.Mode == "PRACTICETOOL"
        ? "Practice Tool · Last live sample only. League may not publish an official result."
        : "Last live sample only. Tracking can stop if the connection drops.";
}

public class MatchTracker
{
    Match? last;
    int misses;
    readonly List<(double Minute, double Pace)> samples = [];

    public Recap? Observe(Match? match)
    {
        if (match == null)
        {
            if (last == null || ++misses < 3) return null;
            var report = Finish(last);
            last = null;
            return report;
        }
        misses = 0;
        Recap? previous = null;
        if (last != null)
        {
            bool changed = last.GameId > 0 && match.GameId > 0 && last.GameId != match.GameId;
            if (changed || last.Me is Player before && match.Me is Player now &&
                (before.Minutes > now.Minutes + 0.25 || before.Champion != now.Champion || before.Name != now.Name))
                previous = Finish(last);
        }

        last = match;
        if (match.Me is { Minutes: > 0 } me)
        {
            var sample = (me.Minutes, me.Stats.CreepScore / me.Minutes);
            if (samples.Count > 1 && (int)(samples[^1].Minute * 2) == (int)(me.Minutes * 2)) samples[^1] = sample;
            else if (samples.Count == 0 || me.Minutes > samples[^1].Minute) samples.Add(sample);
        }
        return previous;
    }

    Recap Finish(Match match)
    {
        var chart = new PointCollection();
        var caption = "Not enough personal data for a CS/min chart.";
        if (samples.Count > 1 && samples[^1].Minute > samples[0].Minute)
        {
            var start = samples[0].Minute;
            var end = samples[^1].Minute;
            var peak = Math.Max(1, Math.Ceiling(samples.Max(p => p.Pace)));
            foreach (var point in samples)
                chart.Add(new Point(840 * (point.Minute - start) / (end - start), 84 - 80 * point.Pace / peak));
            static string Clock(double minutes) => $"{(int)minutes:00}:{(int)(minutes * 60 + 0.000001) % 60:00}";
            caption = $"CS/min  ·  {Clock(start)} – {Clock(end)}  ·  Scale 0–{peak}  ·  Last {samples[^1].Pace:0.0}";
        }
        samples.Clear();
        return new Recap(match, caption, chart);
    }
}
