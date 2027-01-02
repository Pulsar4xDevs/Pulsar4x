using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>One line of a clash's log.</summary>
/// <param name="Event">The event it tells, by its place in <see cref="ClashReport.Events"/>.</param>
/// <param name="GroupId">The group it is about, or -1 for an army's and a strike's.</param>
/// <param name="Hits">The <see cref="MemberHit"/> events it sums up, by their places.</param>
public sealed record ClashLine(int Beat, int Event, int GroupId, string Text, IReadOnlyList<int> Hits);

/// <summary>A clash's report as text to read: what each group did, beat by beat, and what was left at the end.</summary>
public static class ClashLog
{
    public static string Write(ClashReport report, ModDataStore data)
    {
        var culture = CultureInfo.InvariantCulture;
        var names = Names(report, data);
        string Round(string id) => data.GroundRounds[id].Name;

        var text = new StringBuilder();
        text.Append(culture, $"Clash {report.ClashIndex + 1}: {report.Sides[0].Name} against {report.Sides[1].Name}\n");
        if (report.Coarse)
            text.Append("Coarse results: the damage engine in use has no ground targets.\n");
        foreach (var beat in Lines(report, data).GroupBy(l => l.Beat))
        {
            var time = TimeSpan.FromMinutes(beat.Key * report.BeatMinutes);
            text.Append(culture, $"\n{(int)time.TotalHours}:{time.Minutes:00} (beat {beat.Key + 1})\n");
            foreach (var line in beat)
                text.Append("  ").Append(line.Text).Append('\n');
        }

        text.Append("\nAt the end\n");
        foreach (var side in report.Sides)
        {
            text.Append(culture, $"  {side.Name}: {side.End.Count(g => g.Withdrawn)} of {side.End.Count} groups withdrawn, surrendered or lost.\n");
            foreach (var g in side.End)
                text.Append(culture, $"    {names[g.Id]}: {Condition(g, data)}; {g.Mood.ToString().ToLowerInvariant()}, morale {g.Morale:0}, suppression {g.Suppression:0}, {string.Join(", ", g.Ammo.Select(a => a.Key == ClashRunner.Supplies ? $"{a.Value} supply points" : a.Key == ClashRunner.Fuel ? $"{a.Value} kg fuel" : a.Key == ClashRunner.CargoFuel ? $"{a.Value} kg fuel for others" : a.Key == ClashRunner.Rations ? $"{a.Value} kg rations" : $"{a.Value} x {Round(a.Key)}"))}{(g.Surrendered ? "; surrendered" : g.Withdrawn ? "; withdrawn" : "")}\n");
            foreach (var a in report.Air.Where(a => report.Sides[a.Side] == side))
                text.Append(culture, $"    {side.Name} {a.Name}: {a.Sorties} sorties; {a.Lost} of {a.Start.Members.Sum(m => m.Count)} aircraft lost\n");
        }
        return text.ToString();
    }

    /// <summary>What the log calls each group, by its id.</summary>
    internal static Dictionary<int, string> Names(ClashReport report, ModDataStore data)
        => report.Sides.SelectMany(s => s.Start.Select(g => (g.Id, Name: $"{s.Name} {SupportTrucks.NameOf(g, data.GroundGroups[g.GroupDesignId].Name)}"))).ToDictionary(g => g.Id, g => g.Name);

    /// <summary>What happened, in order.</summary>
    public static List<ClashLine> Lines(ClashReport report, ModDataStore data)
    {
        var culture = CultureInfo.InvariantCulture;
        var names = Names(report, data);
        var flights = report.Air.ToDictionary(a => a.Id, a => $"{report.Sides[a.Side].Name} {a.Name}");
        var roles = report.Air.ToDictionary(a => a.Id, a => a.Role);
        // A shooter or an observer, on the ground or in the air.
        string Who(int id) => ClashAir.IsAir(id) ? flights[-id] : names[id];
        string Round(string id) => data.GroundRounds[id].Name;
        static string Ordinal(int n) => n switch { 1 => "first", 2 => "second", 3 => "third", _ => $"{n}th" };
        var actions = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id, g => g.Action);
        var minds = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id, g => (g.Suppression, Level: (int)g.DugIn, g.Mood));
        var rules = data.GroundCombatRules[Api.CoreIds.GroundCombatRules].Clash!;
        string State(double suppression) => suppression >= rules.PinnedAt ? "is pinned" : suppression >= rules.SuppressedAt ? "is suppressed" : "is steady again";

        var frames = ClashPlayback.Frames(report, 0);
        var motions = ClashPlayback.Motions(frames);
        var places = frames[0].Select((g, i) => (g.State.Id, i)).ToDictionary(g => g.Id, g => g.i);
        var pursuing = new HashSet<int>();

        var lines = new List<ClashLine>();
        foreach (var beat in report.Events.Select((e, i) => (Event: e, Index: i)).GroupBy(e => e.Event.Beat))
        {
            var hits = beat.Where(e => e.Event is MemberHit { ByGroupId: >= 0 }).Select(e => (Hit: (MemberHit)e.Event, e.Index))
                .GroupBy(h => (h.Hit.ByGroupId, h.Hit.GroupId, h.Hit.RoundId)).ToDictionary(h => h.Key, h => new Queue<int>(h.Select(x => x.Index)));
            // Which way each went, for those who go forwards or back: the two sides' retreats go opposite ways.
            var ways = beat.Select(e => e.Event).OfType<GroupMoved>().GroupBy(m => m.GroupId, (id, moves) => (Id: id, Way: moves.Last().ToM - moves.First().FromM)).Where(m => m.Way != Vec2d.Zero)
                .ToDictionary(m => m.Id, m => $" to the {Api.GroundCompass.Name(m.Way.X, m.Way.Y)}");
            string Way(int group) => ways.GetValueOrDefault(group, "");
            // The line of the drill says as well that it stops, goes on or goes back.
            var drilled = beat.Select(e => e.Event).OfType<GroupDrilled>().Where(d => d.Phase != GroupDrill.None).Select(d => d.GroupId).ToHashSet();
            Vec2d At(int group) => frames[beat.Key][places[group]].State.PositionM;
            bool Pursues(int group) => motions[beat.Key][places[group]] == Api.GroundMotion.Pursuing;
            string Results(IEnumerable<int> which) => ClashLog.Results(which.Select(i => (MemberHit)report.Events[i]), data);
            foreach (var (e, index) in beat)
            {
                void Tell(string text, IReadOnlyList<int>? of = null) => lines.Add(new ClashLine(e.Beat, index, (e as WormsignSeen)?.ByGroupId ?? (e as GroupEvent)?.GroupId ?? -1, text, of ?? Array.Empty<int>()));
                List<int> its;
                switch (e)
                {
                    case GroupEntered x:
                        Tell($"{names[x.GroupId]} arrives.");
                        break;
                    case GroupDrilled { Phase: not GroupDrill.None } x:
                        Tell($"{names[x.GroupId]} " + x.Phase switch
                        {
                            GroupDrill.Firefight => $"is in contact and {x.Reason}.",
                            GroupDrill.Assault => $"goes over to the assault{Way(x.GroupId)}: {x.Reason}.",
                            GroupDrill.BreakOff => $"breaks off{Way(x.GroupId)}: {x.Reason}.",
                            _ => $"reorganises: {x.Reason}.",
                        });
                        break;
                    case GroupActed { Action: GroupAction.Hold or GroupAction.Advance or GroupAction.Withdraw } x when drilled.Contains(x.GroupId):
                        actions[x.GroupId] = x.Action;
                        pursuing.Remove(x.GroupId);
                        break;
                    case GroupActed x:
                        Tell($"{names[x.GroupId]} " + x.Action switch
                        {
                            GroupAction.Advance or GroupAction.Flank when actions[x.GroupId] is GroupAction.FetchSupplies or GroupAction.GoToSupplies => $"goes back to the fight{Way(x.GroupId)}.",
                            GroupAction.Advance => Pursues(x.GroupId) ? $"pursues the enemy{Way(x.GroupId)}." : $"advances{Way(x.GroupId)}.",
                            GroupAction.Flank => "marches round the flank.",
                            GroupAction.DigIn => "holds and digs in.",
                            GroupAction.Withdraw => $"falls back{Way(x.GroupId)}.",
                            GroupAction.Resupply => "hands out supplies.",
                            GroupAction.Rout => $"runs{Way(x.GroupId)}.",
                            GroupAction.FetchSupplies => $"is short of ammunition and falls back{Way(x.GroupId)} to resupply.",
                            GroupAction.GoToSupplies => $"is short of ammunition and goes{Way(x.GroupId)} to a truck for more.",
                            GroupAction.Refill => $"is running low and goes back{Way(x.GroupId)} to be refilled.",
                            GroupAction.SeekRock => $"runs for the rock{Way(x.GroupId)}, where no worm can follow.",
                            GroupAction.HoldBack => "holds back behind the line.",
                            GroupAction.FallBack => $"falls back{Way(x.GroupId)}, out of the enemy's reach.",
                            GroupAction.MoveUp => $"moves up{Way(x.GroupId)}, behind the line.",
                            _ => actions[x.GroupId] is GroupAction.Advance or GroupAction.Flank ? "stops." : "holds.",
                        });
                        actions[x.GroupId] = x.Action;
                        if (x.Action == GroupAction.Advance && Pursues(x.GroupId))
                            pursuing.Add(x.GroupId);
                        else
                            pursuing.Remove(x.GroupId);
                        break;
                    // Already advancing when the enemy before it gave way.
                    case GroupMoved x when Pursues(x.GroupId) && pursuing.Add(x.GroupId):
                        Tell($"{names[x.GroupId]} pursues the enemy{Way(x.GroupId)}.");
                        break;
                    case GroupSurfaced x:
                        Tell($"{names[x.GroupId]} BURSTS OUT OF THE SAND at {names[x.TargetId]}.");
                        break;
                    case GroupEngulfed x:
                        its = Enumerable.Range(index + 1, x.Swallowed + x.Crushed).ToList();
                        Tell($"{names[x.GroupId]} " + string.Join(" and ", new[] { x.Swallowed > 0 ? $"swallows {x.Swallowed}" : "", x.Crushed > 0 ? $"crushes {x.Crushed}" : "" }.Where(t => t != "")) + $" of {names[x.TargetId]}.", its);
                        break;
                    case GroupDived x when x.Beat > 0 || x.At > 0:
                        Tell($"{names[x.GroupId]} dives under the sand.");
                        break;
                    case WormsignSeen x:
                        Tell($"Wormsign! {names[x.ByGroupId]} sees dust move over the sand to the {Api.GroundCompass.Name(x.AtM.X - At(x.ByGroupId).X, x.AtM.Y - At(x.ByGroupId).Y)}.");
                        break;
                    // It was told that it came up.
                    case GroupSpotted { Seen: true } x when beat.Any(o => o.Event is GroupSurfaced up && up.GroupId == x.GroupId):
                        break;
                    case GroupSpotted { Seen: true, ByFire: true } x:
                        Tell($"{names[x.GroupId]} gives itself away by its fire, and is spotted.");
                        break;
                    case GroupSpotted { Seen: true } x:
                        Tell($"{names[x.GroupId]} is spotted{(x.ByAirId is { } scouts ? $" from the air by {flights[scouts]}" : "")}.");
                        break;
                    case GroupSpotted { BySmoke: true } x:
                        Tell($"{names[x.GroupId]} is lost from sight in the smoke.");
                        break;
                    case GroupFired x:
                        string side = x.Aspect switch { GroundAspect.Front => "from the front", GroundAspect.Side => "from the side", GroundAspect.Roof => "from above", _ => "from behind" };
                        if (x.Exposure == GroundExposure.HullDown)
                            side += ", target behind cover of the ground";
                        if (x.Profile == Api.AttackProfile.BunkerBuster)
                            side += ", into what they have dug";
                        if (x.BeamShare is { } share)
                            side += string.Create(culture, $", {100 * share:0} % of the light gets there");
                        // Two guns of a group that fire the same round at the same target have their hits one after the other.
                        its = Enumerable.Range(0, x.Hits).Select(_ => hits[(x.GroupId, x.TargetId, x.RoundId)].Dequeue()).ToList();
                        Tell(string.Create(culture, $"{names[x.GroupId]} fires {x.Rounds} x {Round(x.RoundId)} at {names[x.TargetId]}, {x.RangeM:0} m, {side}: ")
                            + (x.Hits == 0 ? "no hits." : $"{x.Hits} {(x.Hits == 1 ? "hit" : "hits")} ({Results(its)})."), its);
                        break;
                    case GroupShelled x:
                        its = Enumerable.Range(index + 1, x.Hits).ToList();
                        if (data.GroundRounds[x.RoundId].Smoke > 0)
                        {
                            Tell(x.ScreensId is { } covered ? $"{names[x.GroupId]} lays a smoke screen before {names[x.TargetId]} with {x.Rounds} x {Round(x.RoundId)}, to cover the advance of {names[covered]}."
                                : $"{names[x.GroupId]} lays smoke on the lasers of {names[x.TargetId]} with {x.Rounds} x {Round(x.RoundId)}.");
                            break;
                        }
                        Tell(string.Create(culture, $"{names[x.GroupId]} shells {names[x.TargetId]} with {x.Rounds} x {Round(x.RoundId)} from {x.RangeM:0} m, ")
                            + (x.ObserverId is { } observer ? $"directed by {Who(observer)}: " : "without an observer: ") + (x.Hits == 0 ? "no hits." : $"{x.Hits} {(x.Hits == 1 ? "hit" : "hits")} ({Results(its)})."), its);
                        break;
                    case GroupSmoked x:
                        Tell($"{names[x.GroupId]} hides itself in smoke with {x.Rounds} x {Round(x.RoundId)}: {x.Reason}.");
                        break;
                    case GroupPressed x:
                        var (suppression, level, mood) = minds[x.GroupId];
                        if (State(suppression) != State(x.Suppression))
                            Tell($"{names[x.GroupId]} {State(x.Suppression)}.");
                        if ((int)(x.DugIn + 1e-6) is var now && now > level)
                            Tell($"{names[x.GroupId]} is dug in, level {now}.");
                        if (x.Mood != mood)
                            Tell($"{names[x.GroupId]} " + x.Mood switch
                            {
                                GroupMood.Steady => "has steadied.",
                                GroupMood.Shaken => mood == GroupMood.Routing ? "rallies." : "is shaken.",
                                GroupMood.Routing => "ROUTS.",
                                _ => "is broken.",
                            });
                        minds[x.GroupId] = (x.Suppression, now, x.Mood);
                        break;
                    case GroupResupplied x:
                        Tell($"{names[x.GroupId]} gets {x.Rounds} x {Round(x.RoundId)} from {(x.FromGroupId == x.GroupId ? "its own supplies" : names[x.FromGroupId])}.");
                        break;
                    case GroupRefuelled x:
                        Tell(string.Create(culture, $"{names[x.GroupId]} gets {x.FuelKg} kg of fuel from {(x.FromGroupId == x.GroupId ? "its own tankers" : names[x.FromGroupId])}."));
                        break;
                    case GroupRefilled x:
                        Tell(string.Create(culture, $"{names[x.GroupId]} is refilled with {x.Kg} {(x.What == ClashRunner.Supplies ? "supply points" : "kg of fuel for others")} by {names[x.FromGroupId]}."));
                        break;
                    case GroupWithdrew x:
                        Tell($"{names[x.GroupId]} gives up the fight: {x.Reason}.");
                        break;
                    case GroupLaidDownArms x:
                        Tell($"{names[x.GroupId]} SURRENDERS to {names[x.ToGroupId]}: {x.Reason}.");
                        break;
                    case GroupMounted x:
                        Tell($"{names[x.GroupId]} rides in {names[x.TransportId]}.");
                        break;
                    case GroupDismounted x:
                        Tell($"{names[x.GroupId]} gets out of {names[x.TransportId]}: {x.Reason}.");
                        break;
                    case GroupBailedOut x:
                        its = Enumerable.Range(index + 1, x.Hits).ToList();
                        Tell($"{names[x.GroupId]} BAILS OUT of a knocked-out transport of {names[x.TransportId]}: {(x.Hits == 0 ? "nobody hurt" : Results(its))}.", its);
                        break;
                    case GroupHitAboard x:
                        its = Enumerable.Range(index + 1, x.Hits).ToList();
                        Tell($"{names[x.GroupId]} is aboard {names[x.TransportId]}, {(x.Sunk ? "of which a craft GOES DOWN" : "which is hit")}: {(x.Hits == 0 ? "nobody hurt" : Results(its))}.", its);
                        break;
                    case GroupLeft x:
                        Tell($"{names[x.GroupId]} leaves the field.");
                        break;
                    case ArmyWithdrew x:
                        Tell($"{report.Sides[x.Side].Name} WITHDRAWS.");
                        break;
                    case ObjectiveTaken x:
                        Tell($"{report.Sides[x.Side].Name} HAS THE OBJECTIVE ({names[x.ByGroupId]}).");
                        break;
                    case StrikeLanded x:
                        Tell(string.Create(culture, $"{x.Landing.What}{Aimed(x.Landing.Profile)} from {report.Sides[x.Landing.BySide].Name} lands at {x.Landing.AtM.X:0}, {x.Landing.AtM.Y:0}{(x.Landing.ObserverId is { } by ? ", directed by " + Who(by) : "")}."));
                        break;
                    case SortieArrived x:
                        Tell($"{flights[x.AirId]} comes in from the {Api.GroundCompass.Name(Math.Cos(x.FromDeg * Math.PI / 180), Math.Sin(x.FromDeg * Math.PI / 180))} with {x.Aircraft} aircraft, on its {Ordinal(x.Sortie)} sortie"
                            + (roles[x.AirId] == Api.GroundAirRole.Strike ? "."
                                : (roles[x.AirId] == Api.GroundAirRole.Fighter ? ", and patrols over the battlefield at " : ", and watches the battlefield from ")
                                    + beat.Select(o => o.Event).OfType<SortieMoved>().First(m => m.AirId == x.AirId).Band.ToString().ToLowerInvariant() + " altitude."));
                        break;
                    case SortieFired x:
                        Tell(string.Create(culture, $"{flights[x.AirId]} fires {x.Rounds} x {Round(x.RoundId)} at {flights[x.TargetAirId]}, {x.RangeM:0} m: {(x.Hits == 0 ? "no hits" : x.Hits == 1 ? "1 hit" : $"{x.Hits} hits")}."));
                        break;
                    case AirSuperiority x:
                        Tell(x.Contested ? "Fighters of both sides are over the battlefield." : x.Side is { } holder ? $"{report.Sides[holder].Name} HAS AIR SUPERIORITY." : "No side has fighters over the battlefield any more.");
                        break;
                    case AirFired x:
                        Tell(string.Create(culture, $"{names[x.GroupId]} fires {x.Rounds} x {Round(x.RoundId)} at {flights[x.AirId]}, {x.RangeM:0} m: {(x.Hits == 0 ? "no hits" : x.Hits == 1 ? "1 hit" : $"{x.Hits} hits")}."));
                        break;
                    case SortieShotDown x:
                        Tell($"{Who(x.ByGroupId)} SHOOTS DOWN one of {flights[x.AirId]}.");
                        break;
                    case SortieDrivenOff x:
                        Tell($"{flights[x.AirId]} is driven off by the fire of {Who(x.ByGroupId)}{(roles[x.AirId] == Api.GroundAirRole.Strike ? " and attacks nobody" : "")}.");
                        break;
                    case SortieAttacked x:
                        its = Enumerable.Range(index + 1, x.Hits).ToList();
                        Tell($"{flights[x.AirId]} attacks {names[x.TargetId]} with {x.Rounds} x {Round(x.RoundId)}{Aimed(x.Profile)}{(x.ObserverId is { } called ? ", called in by " + Who(called) : "")}: "
                            + (x.Hits == 0 ? "no hits." : $"{x.Hits} {(x.Hits == 1 ? "hit" : "hits")} ({Results(its)})."), its);
                        break;
                    case SortieWentHome { Attacked: false } x when !beat.Any(o => o.Event is SortieDrivenOff off && off.AirId == x.AirId):
                        Tell($"{flights[x.AirId]} goes home{(roles[x.AirId] == Api.GroundAirRole.Strike ? " without an attack" : "")}.");
                        break;
                }
            }
            foreach (var struck in beat.Where(e => e.Event is MemberHit { ByGroupId: < 0 and > -ClashAir.FirstId, Shot: not null }).GroupBy(e => ((MemberHit)e.Event).GroupId, e => e.Index))
                lines.Add(new ClashLine(beat.Key, struck.First(), struck.Key, $"Missiles come down from above on the roofs of {names[struck.Key]}: {Results(struck)}.", struck.ToList()));
            foreach (var struck in beat.Where(e => e.Event is MemberHit { ByGroupId: < 0 and > -ClashAir.FirstId, Shot: null }).GroupBy(e => ((MemberHit)e.Event).GroupId, e => e.Index))
                lines.Add(new ClashLine(beat.Key, struck.First(), struck.Key, $"Strikes hit {names[struck.Key]}: {Results(struck)}.", struck.ToList()));
        }
        return lines;
    }

    static string Aimed(Api.AttackProfile profile) => profile switch { Api.AttackProfile.TopAttack => " (top attack)", Api.AttackProfile.BunkerBuster => " (bunker buster)", _ => "" };

    static string Results(IEnumerable<MemberHit> hits, ModDataStore data)
        => string.Join(", ", hits.GroupBy(h => Words(h.After & ~h.Before, h.DesignId, data)).Select(h => $"{h.Count()} {h.Key}"));

    /// <summary>What a set of flags means for a design, the worst only.</summary>
    internal static string Words(GroundCondition c, string design, ModDataStore data)
        => !data.GroundDesigns[design].PartsIn(data).Any(p => p.Kind == Blueprints.GroundComponentKind.Nerve) ? Words(c, data.GroundDesigns[design].Species != "")
            : (c & GroundCondition.Out) != 0 ? "killed"
            : (c & GroundCondition.MobilityOut) != 0 ? "too badly hurt to move"
            : (c & GroundCondition.WeaponOut) != 0 ? "jaws broken"
            : (c & GroundCondition.CrewHurt) != 0 ? "wounded" : "without effect";

    /// <summary>What a set of flags means for a person or a vehicle, the worst only.</summary>
    internal static string Words(GroundCondition c, bool person)
        => (c & GroundCondition.Catastrophic) != 0 ? "blown up"
            : (c & GroundCondition.Stabilised) != 0 ? person ? "out of action but alive" : "knocked out but not lost"
            : (c & GroundCondition.Out) != 0 ? person ? "out of action" : "knocked out"
            : (c & GroundCondition.MobilityOut) != 0 ? person ? "hit in the legs" : "immobilised"
            : (c & GroundCondition.WeaponOut) != 0 ? person ? "hit in the arm" : "gun lost"
            : (c & GroundCondition.TankOut) != 0 ? "fuel tank holed"
            : (c & GroundCondition.TrackOut) != 0 ? "one track lost"
            : (c & GroundCondition.HarvesterOut) != 0 ? "harvester head wrecked"
            : (c & GroundCondition.ProcessorOut) != 0 ? "spice processor wrecked"
            : (c & GroundCondition.CrewHurt) != 0 ? person ? "wounded" : "crew hurt" : "without effect";

    static string Condition(GroupState g, ModDataStore data)
        => string.Join(", ", g.Members.GroupBy(m => m.Condition == GroundCondition.NoEffect ? "fit" : Words(m.Condition, m.DesignId, data))
            .Select(m => $"{m.Sum(x => x.Count)} {m.Key}"));
}
