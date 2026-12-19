using System.Windows;
using System.Windows.Media;

namespace RiftLive;

public record Recap(Match Last, PointCollection Chart)
{
    public double Start { get; init; }
    public double End { get; init; }
    public double Peak { get; init; }
    public double LastPace { get; init; }
    // Computed, so the caption follows the language setting after a switch.
    public string Summary => Chart.Count <= 1 ? Lang.T("Post.NoChartData") :
        Lang.T("Post.ChartCaption", Clock(Start), Clock(End), Peak, LastPace.ToString("0.0"));
    static string Clock(double minutes) => $"{(int)minutes:00}:{(int)(minutes * 60 + 0.000001) % 60:00}";
    public GuideEntry[] Items => Totals.Inventory(Last.MyItems);
    public string Notice => Last.Mode == "PRACTICETOOL"
        ? Lang.T("Post.PracticeNotice")
        : Lang.T("Post.LastSampleNotice");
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
        var recap = new Recap(match, chart);
        if (samples.Count > 1 && samples[^1].Minute > samples[0].Minute)
        {
            var start = samples[0].Minute;
            var end = samples[^1].Minute;
            var peak = Math.Max(1, Math.Ceiling(samples.Max(p => p.Pace)));
            foreach (var point in samples)
                chart.Add(new Point(840 * (point.Minute - start) / (end - start), 84 - 80 * point.Pace / peak));
            recap = recap with { Start = start, End = end, Peak = peak, LastPace = samples[^1].Pace };
        }
        samples.Clear();
        return recap;
    }
}
