using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// Whether an army gets to the place that is picked for it (<see cref="IGameClient.PreviewMarch"/>), kept for each army and place. They are worked out beside the frames, one at a time, and again
/// after an order or when the clock has gone on; until then the last one stands.
/// </summary>
internal sealed class MarchForecasts
{
    /// <summary>One is good for so long while the clock runs, and while it stands.</summary>
    const long RunningMs = 5000, PausedMs = 30000;

    sealed class Entry
    {
        public GroundMarchForecast? Known;
        /// <summary>When it was asked for last, and how long that took: a way over the sea takes up to a second, and is looked for less often.</summary>
        public long AskedMs, TookMs;
        public int Changes = -1;
        public DateTime AsOf;
    }

    readonly Dictionary<(int Army, int Goal), Entry> _entries = new();
    IGameClient? _client;
    (Entry For, Task<(GroundMarchForecast March, long TookMs)> Task)? _asked;

    /// <summary>Null while there is none yet.</summary>
    public GroundMarchForecast? Get(IGameClient client, GroundArmyView army, int goal)
    {
        if (client != _client)
        {
            (_client, _asked) = (client, null);
            _entries.Clear();
        }
        if (_asked is { Task.IsCompleted: true } done)
        {
            // The game goes on while it is read. When that has gone wrong the last one stands until the next time.
            if (done.Task.IsCompletedSuccessfully)
                (done.For.Known, done.For.TookMs) = done.Task.Result;
            else
                _ = done.Task.Exception;
            _asked = null;
        }
        if (!_entries.TryGetValue((army.Id, goal), out var entry))
            _entries[(army.Id, goal)] = entry = new();
        long now = Environment.TickCount64;
        if (_asked == null && (entry.Changes != GroundForcesSource.Changes || now - entry.AskedMs > (entry.Known == null ? 1000 : army.AsOf != entry.AsOf ? Math.Max(RunningMs, 20 * entry.TookMs) : PausedMs)))
        {
            (entry.AskedMs, entry.Changes, entry.AsOf) = (now, GroundForcesSource.Changes, army.AsOf);
            int id = army.Id;
            _asked = (entry, Task.Run(() =>
            {
                var watch = Stopwatch.StartNew();
                return (client.PreviewMarch(id, goal), watch.ElapsedMilliseconds);
            }));
        }
        return entry.Known;
    }

    public static void Draw(GroundMarchForecast? march)
    {
        var (colour, line, more) = march == null ? (Kit.Faint, "Working out the march...", "") : Text(march);
        string tip = march == null ? "" : Details(march);
        Kit.Wrapped(line, colour, Kit.SmallPx);
        Kit.Tip(tip);
        if (more.Length == 0)
            return;
        Kit.Wrapped(more, Kit.Muted, Kit.SmallPx);
        Kit.Tip(tip);
    }

    /// <summary>The two lines, the second of which can be empty: whether it gets there and when, and what else there is to know.</summary>
    internal static (Vector4 Colour, string Line, string More) Text(GroundMarchForecast march)
    {
        if (march.There)
            return (Kit.Faint, $"It is at {march.Goal} already.", "");
        if (march.Refusal.Length > 0)
            return (Kit.Danger, march.Blocked.Length > 0 ? $"Can't get there: {march.Blocked}." : "Can't get there.", march.Refusal);

        string way = march.SeaKm <= 0 ? Km(march.Km) : march.Km < 1 ? $"{Km(march.SeaKm)} by sea with {march.Flotilla}" : $"{Km(march.Km)} by land and {Km(march.SeaKm)} by sea with {march.Flotilla}";
        var takes = march.Arrives - march.AsOf;
        var more = new List<string>();
        string line = $"Arrives in {About(takes)}, {way}.";
        if (march.DryAfterKm is { } dry)
        {
            string gone = dry < 1 ? $"No fuel for the {Km(march.Km)}." : $"Out of fuel after {dry:N0} of {Km(march.Km)}.";
            if (march.Delay < TimeSpan.FromHours(1))
                line = gone + $" It goes at walking pace all the same, and arrives in {About(takes)}.";
            else
            {
                bool rest = march.CrawlKm > march.Km - dry - 1;
                line = gone + $" Crawling {(rest ? dry < 1 ? "there" : "the rest" : Km(march.CrawlKm))} takes about {Span(march.Crawl)}{(rest ? "" : ", until it is refuelled on the way")}.";
                more.Add($"Arrives in {About(takes)}{(Span(takes) == Span(takes - march.Delay) ? "" : $" ({Span(takes - march.Delay)} with enough fuel)")}.");
            }
        }
        else if (march.RangeKm != null)
            more.Add("The fuel lasts.");
        if (march.FoodEnds is { } hungry)
        {
            string food = hungry - march.Leaves < TimeSpan.FromHours(1) ? "It has no food or water left." : $"Food and water run out after about {Span(hungry - march.Leaves)}.";
            // In the coloured line when that is all that is wrong.
            if (march.DryAfterKm == null)
                line += " " + food;
            else
                more.Add(food);
        }
        else
            more.Add("Food and water last.");
        if (!march.GoalIsYours)
            more.Add($"No refill at {march.Goal} (not yours).");
        return (march.DryAfterKm != null || march.FoodEnds != null ? Kit.Warning : Kit.Success, line, string.Join(" ", more));
    }

    internal static string Details(GroundMarchForecast march)
    {
        if (march.There || march.Refusal.Length > 0)
            return "";
        var lines = new List<string>
        {
            march.Leaves > march.AsOf.AddMinutes(1) ? FormattableString.Invariant($"Sets out when it is ready on {march.Leaves:yyyy-MM-dd HH:mm}, there on {march.Arrives:yyyy-MM-dd HH:mm}.")
                : FormattableString.Invariant($"There on {march.Arrives:yyyy-MM-dd HH:mm}, by the ground and the climbs on the way."),
        };
        if (march.Flotilla.Length > 0)
            lines.Add("The time is with that for going aboard and ashore, and for waiting for the flotilla.");
        if (march.RangeKm is { } range)
        {
            if (march.RefilledAt.Length > 0)
                lines.Add(march.TankShare > 0.99 ? $"It is filled up at {march.RefilledAt} before it sets out." : $"{march.RefilledAt} has too little fuel: it sets out with its tanks {100 * march.TankShare:0}% full.");
            else
                lines.Add($"It is not filled up before it sets out: its tanks are {100 * march.TankShare:0}% full.");
            lines.Add($"Its fuel is good for {Km(range)}" + (march.TankerKg > 0 ? $", with the {GroundForcesWindow.Weight(march.TankerKg)} in its tankers." : "."));
            // Beyond what it set out with, but for the fuel that is counted in whole kilograms.
            if ((march.DryAfterKm ?? march.Km + march.RangeLeftKm) > range + 2)
                lines.Add("A colony of yours that it is still near, or passes, fills it up once more on the way.");
            if (march.DryAfterKm == null && march.RangeLeftKm is { } left)
                lines.Add($"When it is there it has fuel for {Km(left)} more.");
        }
        else
            lines.Add("Nothing in it needs fuel on the march.");
        if (march.RationsKg > 0)
            lines.Add($"It sets out with {GroundForcesWindow.Weight(march.RationsKg)} of rations.");
        if (march.SuppliesEnd is { } empty)
            lines.Add((empty - march.Leaves < TimeSpan.FromHours(1) ? "It has no rations or supplies for food and water, and lives on what everybody has in the pockets" : FormattableString.Invariant($"Its rations and supplies of food and water last until {empty:yyyy-MM-dd HH:mm}, then it lives on what everybody has in the pockets"))
                + (march.FoodEnds is { } hungry ? FormattableString.Invariant($" until {hungry:yyyy-MM-dd HH:mm}. After that its morale falls day by day.") : "."));
        lines.Add(march.GoalIsYours ? $"At {march.Goal} it is filled up again from the stock there." : $"{march.Goal} is not yours, so it gets no fuel, food or supplies there.");
        lines.Add("Enemies that it may meet on the way are not counted.");
        return string.Join("\n", lines);
    }

    static string Km(double km) => $"{km:N0} km";
    static string About(TimeSpan time) => time < TimeSpan.FromHours(1) ? "less than an hour" : "about " + Span(time);
    static string Span(TimeSpan time)
    {
        if (time.TotalHours < 47.5)
            return Math.Max(1, Math.Round(time.TotalHours)) is var hours && hours == 1 ? "an hour" : $"{hours:0} hours";
        return $"{time.TotalDays:N0} days";
    }
}
