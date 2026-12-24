using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>A battle over its days as text to read: arrivals, nights, and what came of each clash. <see cref="ClashLog"/> tells one clash beat by beat.</summary>
public static class BattleLog
{
    public static string Write(GroundBattle battle, ModDataStore data)
    {
        var culture = CultureInfo.InvariantCulture;
        var battleRules = data.GroundCombatRules[Api.CoreIds.GroundCombatRules].Battle!;
        var text = new StringBuilder();
        text.Append(culture, $"{battle.SideNames[0]} against {battle.SideNames[1]}\n");

        // Clash n was fought so many days before the one that comes next.
        var clashes = battle.Reports.Select((r, i) => (At: battle.WindowOpens.AddHours(-(battle.Reports.Count - i) * battleRules.HoursBetweenClashes), Text: Summary(r, data)));
        // Notes of the same moment were made before the window opened.
        foreach (var (at, _, line) in battle.Notes.Select(n => (n.At, Order: 0, n.Text)).Concat(clashes.Select(c => (c.At, Order: 1, c.Text))).OrderBy(l => l.At).ThenBy(l => l.Order))
            text.Append(culture, $"{at:yyyy-MM-dd HH:mm}  {line}\n");
        return text.ToString();
    }

    static string Summary(ClashReport report, ModDataStore data)
    {
        var culture = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(culture, $"Clash {report.ClashIndex + 1}{(report.Coarse ? " (coarse results: the damage engine in use has no ground targets)" : "")}");
        string When(int beat) => TimeSpan.FromMinutes(beat * report.BeatMinutes).ToString(@"h\:mm", culture);
        for (int i = 0; i < report.Sides.Count; i++)
        {
            var side = report.Sides[i];
            int Out(System.Collections.Generic.IReadOnlyList<GroupState> groups, bool people)
                => groups.Sum(g => g.Members.Where(m => (data.GroundDesigns[m.DesignId].Species != "") == people && (m.Condition & GroundCondition.Out) != 0).Sum(m => m.Count));
            var ids = side.Start.Select(g => g.Id).ToHashSet();
            var rounds = report.Events.OfType<GroupFired>().Where(f => ids.Contains(f.GroupId)).GroupBy(f => f.RoundId).OrderBy(r => r.Key, StringComparer.Ordinal)
                .Select(r => $"{r.Sum(f => f.Rounds)} x {data.GroundRounds[r.Key].Name}").ToList();
            text.Append(culture, $"\n    {side.Name}: {side.Start.Count} groups, lost {Out(side.End, true) - Out(side.Start, true)} people and {Out(side.End, false) - Out(side.Start, false)} vehicles and guns, ")
                .Append(culture, $"{side.End.Count(g => g.Withdrawn && g.Mood != GroupMood.Broken)} groups gave way and {side.End.Count(g => g.Mood == GroupMood.Broken)} broke; fired {(rounds.Count == 0 ? "nothing" : string.Join(", ", rounds))}.");
            if (side.ObjectiveBeat is { } taken)
                text.Append(culture, $" Took the objective at {When(taken)}.");
            if (side.WithdrewBeat is { } gave)
                text.Append(culture, $" Broke off at {When(gave)}.");
        }
        foreach (var entered in report.Events.OfType<GroupEntered>().GroupBy(e => e.Beat))
            text.Append(culture, $"\n    {entered.Count()} groups came onto the map at {When(entered.Key)}.");
        var strikes = report.Events.OfType<StrikeLanded>().ToList();
        if (strikes.Count > 0)
            foreach (var by in strikes.GroupBy(s => s.Landing.BySide))
                text.Append(culture, $"\n    {by.Count()} strikes from orbit for {report.Sides[by.Key].Name}: {report.Events.OfType<MemberHit>().Count(h => h.ByGroupId == -1 - by.Key && (h.After & ~h.Before & GroundCondition.Out) != 0)} out.");
        return text.ToString();
    }
}
