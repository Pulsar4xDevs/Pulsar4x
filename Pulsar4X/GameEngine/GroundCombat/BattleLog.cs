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
        text.Append(culture, $"{battle.SideNames[0]} against {battle.SideNames[1]}: {BattleTypes.Of(battle.Type).Name}\n");

        var clashes = battle.Reports.Select((r, i) => (At: battle.Opened(i, battleRules), Text: Summary(r, data)));
        // Notes of the same moment were made before the window opened.
        foreach (var (at, _, line) in battle.Notes.Select(n => (n.At, Order: 0, n.Text)).Concat(clashes.Select(c => (c.At, Order: 1, c.Text))).OrderBy(l => l.At).ThenBy(l => l.Order))
            text.Append(culture, $"{at:yyyy-MM-dd HH:mm}  {line}\n");
        return text.ToString();
    }

    /// <summary>What came of a clash: a heading, and a line for each side.</summary>
    internal static string Summary(ClashReport report, ModDataStore data)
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
            var shelled = report.Events.OfType<GroupShelled>().Where(f => ids.Contains(f.GroupId)).ToList();
            var rounds = report.Events.OfType<GroupFired>().Where(f => ids.Contains(f.GroupId)).Select(f => (f.RoundId, f.Rounds))
                .Concat(report.Events.OfType<AirFired>().Where(f => ids.Contains(f.GroupId)).Select(f => (f.RoundId, f.Rounds))).Concat(shelled.Select(f => (f.RoundId, f.Rounds)))
                .Concat(report.Events.OfType<GroupSmoked>().Where(f => ids.Contains(f.GroupId)).Select(f => (f.RoundId, f.Rounds)))
                .GroupBy(f => f.RoundId).OrderBy(r => r.Key, StringComparer.Ordinal)
                .Select(r => $"{r.Sum(f => f.Rounds)} x {data.GroundRounds[r.Key].Name}").ToList();
            text.Append(culture, $"\n    {side.Name}: {side.Start.Count} groups, lost {Out(side.End, true) - Out(side.Start, true)} people and {Out(side.End, false) - Out(side.Start, false)} vehicles and guns, ")
                .Append(culture, $"{side.End.Count(g => g.Withdrawn && g.Mood != GroupMood.Broken && !g.Surrendered)} groups gave way and {side.End.Count(g => g.Mood == GroupMood.Broken && !g.Surrendered)} broke; fired {(rounds.Count == 0 ? "nothing" : string.Join(", ", rounds))}.");
            if (side.End.Where(g => g.Surrendered).ToList() is { Count: > 0 } gave)
                text.Append(culture, $" {gave.Count} groups with {GroundArmyUpkeep.SoldiersIn(gave, data)} people surrendered.");
            if (shelled.Count > 0)
                text.Append(culture, $" Of these its artillery lobbed {shelled.Sum(f => f.Rounds)}, {shelled.Where(f => f.ObserverId != null).Sum(f => f.Rounds)} directed by forward observers.");
            if (report.Events.OfType<GroupMounted>().Count(e => ids.Contains(e.GroupId)) is > 0 and var rode)
                text.Append(culture, $" {rode} groups rode in transports, and {report.Events.OfType<GroupBailedOut>().Count(e => ids.Contains(e.GroupId))} bailed out of knocked-out ones.");
            if (side.ObjectiveBeat is { } taken)
                text.Append(culture, $" Took the objective at {When(taken)}.");
            if (side.WithdrewBeat is { } left)
                text.Append(culture, $" Broke off at {When(left)}.");
            if (AirSuperiority.BeatsHeld(report, i, data.GroundCombatRules[Api.CoreIds.GroundCombatRules].Clash!.Beats) is > 0 and var held)
                text.Append(culture, $" Had air superiority for {When(held)}.");
        }
        foreach (var entered in report.Events.OfType<GroupEntered>().GroupBy(e => e.Beat))
            text.Append(culture, $"\n    {entered.Count()} groups came onto the map at {When(entered.Key)}.");
        var strikes = report.Events.OfType<StrikeLanded>().ToList();
        if (strikes.Count > 0)
            foreach (var by in strikes.GroupBy(s => s.Landing.BySide))
                text.Append(culture, $"\n    {by.Count()} strikes from orbit for {report.Sides[by.Key].Name}{(by.Count(s => s.Landing.ObserverId != null) is > 0 and var directed ? $", {directed} directed by forward observers" : "")}: {report.Events.OfType<MemberHit>().Count(h => h.ByGroupId == -1 - by.Key && (h.After & ~h.Before & GroundCondition.Out) != 0)} out.");
        foreach (var a in report.Air.Where(a => a.Sorties > 0))
            text.Append(culture, $"\n    {a.Name} of {report.Sides[a.Side].Name}: {a.Sorties} sorties, {report.Events.Count(e => e is SortieDrivenOff off && off.AirId == a.Id)} driven off, {a.Lost} of {a.Start.Members.Sum(m => m.Count)} aircraft lost: {report.Events.OfType<MemberHit>().Count(h => h.ByGroupId == -a.Id && (h.After & ~h.Before & GroundCondition.Out) != 0)} out")
                .Append(report.Events.Count(e => e is SortieShotDown down && down.ByGroupId == -a.Id) is > 0 and var downed ? $", {downed} aircraft shot down" : "")
                .Append(report.Events.Count(e => e is GroupSpotted spotted && spotted.ByAirId == a.Id) is > 0 and var found ? $", found the enemy {found} times" : "").Append('.');
        return text.ToString();
    }
}
