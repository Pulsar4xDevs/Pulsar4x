using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Engine.Api;

/// <summary>Assaults on colonies as the client sees them, with their ruins and occupations, and the boarding of ships. It copies what it reads, and changes nothing.</summary>
internal sealed class GroundInteriorProjector
{
    readonly Game _game;

    public GroundInteriorProjector(Game game) => _game = game;

    bool SeesAll(int factionId) => factionId == _game.GameMasterFaction.Id;

    string FactionName(int id) => _game.Factions.TryGetValue(id, out var faction) && faction.TryGetDataBlob<NameDB>(out var name) ? name.DefaultName : "a faction that is no more";

    static int? SideOf(InteriorFightDB db, int factionId) => Array.IndexOf(db.Factions, factionId) is >= 0 and var side ? side : null;

    string StateOf(InteriorFightDB db) => db.Fight?.Outcome switch
    {
        InteriorOutcome.Captured => $"{FactionName(db.Factions[0])} took it",
        InteriorOutcome.Held => $"{FactionName(db.Factions[1])} held it",
        InteriorOutcome.Destroyed => "It was destroyed",
        _ => $"Being fought, for {TimeSpan.FromSeconds(db.Fight!.Beat * _game.GroundCombat.Rules.Interior!.BeatSeconds):m\\:ss} minutes now",
    };

    /// <summary>The boarding of a ship, or null when this faction knows of none.</summary>
    GroundSiegeView? Boarding(Entity ship, ShipInfoDB info, int factionId)
    {
        bool yours = ship.FactionOwnerID == factionId;
        if (!ship.TryGetDataBlob<InteriorFightDB>(out var db) || db.Fight == null || !(yours || SeesAll(factionId) || SideOf(db, factionId) != null))
            return null;
        var near = ship.TryGetDataBlob<PositionDB>(out var position) ? position.Parent : null;
        return new GroundSiegeView(ship.Id, ship.GetName(factionId), near?.Id ?? -1, near?.GetName(factionId) ?? "", info.Design.Name, db.Factions.Select(FactionName).ToArray(), SideOf(db, factionId), db.Over,
            StateOf(db), db.Started, yours) { IsShip = true };
    }

    /// <summary>A colony's assault, ruins and occupation, or a ship's boarding; null when it has none that this faction knows of.</summary>
    public GroundSiegeView? Siege(Entity colony, int factionId)
    {
        if (colony.TryGetDataBlob<ShipInfoDB>(out var ship))
            return Boarding(colony, ship, factionId);
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            return null;
        bool yours = colony.FactionOwnerID == factionId, sees = yours || SeesAll(factionId);
        var fight = colony.TryGetDataBlob<InteriorFightDB>(out var db) && db.Fight != null && (sees || SideOf(db, factionId) != null) ? db : null;
        var ruins = sees && colony.TryGetDataBlob<ColonyRuinsDB>(out var left) ? left : null;
        var occupied = colony.TryGetDataBlob<ColonyOccupationDB>(out var held) && (sees || held.FormerOwnerId == factionId) ? held : null;
        if (fight == null && ruins == null && occupied == null)
            return null;
        return new GroundSiegeView(colony.Id, colony.GetName(factionId), info.PlanetEntity.Id, info.PlanetEntity.GetName(factionId), ColonyAssaults.NameOf(_game, fight?.StructureId ?? ruins?.StructureId ?? ""),
            fight?.Factions.Select(FactionName).ToArray() ?? Array.Empty<string>(), fight == null ? null : SideOf(fight, factionId), fight?.Over ?? true, fight == null ? "" : StateOf(fight), fight?.Started, yours)
        {
            Ruins = ruins == null ? Array.Empty<string>() : Broken(ruins.Map),
            Occupation = occupied == null ? null : Occupation(colony, occupied),
        };
    }

    GroundOccupationView Occupation(Entity colony, ColonyOccupationDB db)
    {
        double change = ColonyOccupations.ChangePerDay(colony, colony.StarSysDateTime);
        string status = change > 0 ? $"Settling down: {Days((100 - db.Control) / change)} until it is quiet" : change < 0 ? $"Slipping away: {Days(db.Control / -change)} until it rises" : "Neither settling nor slipping";
        return new GroundOccupationView(FactionName(db.FormerOwnerId), db.Since, db.Control, change, ColonyOccupations.Garrison(colony, colony.StarSysDateTime), ColonyOccupations.Needed(colony),
            ColonyOccupations.OutputShare(colony), status);
    }

    static string Days(double days) => Math.Ceiling(days) is var n && n == 1 ? "1 day" : $"{n:0} days";

    static string RoomName(InteriorMap map, int room) => room == InteriorMap.Outside ? "outside" : "the " + map.Rooms[room].Name;

    /// <summary>A door or wall in words: "the outer wall of the dome", "the door between the dome and the quarters".</summary>
    static string PassageName(InteriorMap map, InteriorPassage p)
    {
        string kind = p.Kind == PassageKind.Door ? "door" : "wall";
        return p.LeadsOutside ? $"the outer {kind} of {RoomName(map, p.Beyond(InteriorMap.Outside))}" : $"the {kind} between {RoomName(map, p.RoomA)} and {RoomName(map, p.RoomB)}";
    }

    static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    static IReadOnlyList<string> Broken(InteriorMap map)
    {
        var lines = new List<string>();
        foreach (var p in map.Passages.Where(p => p.State == PassageState.Breached))
            lines.Add($"{Capital(PassageName(map, p))} is blown in, {p.HitPoints / p.MostHitPoints:P0} rebuilt.");
        foreach (var p in map.Passages.Where(p => p.State != PassageState.Breached && p.HitPoints < p.MostHitPoints))
            lines.Add($"{Capital(PassageName(map, p))} is damaged, {p.HitPoints / p.MostHitPoints:P0} of its strength is left.");
        foreach (var r in map.Rooms)
        {
            var what = new[] { r.Damage >= 100 ? "is destroyed" : r.Damage > 0 ? $"is {Math.Max(1, r.Damage):0}% wrecked" : "", r.Fire > 0 ? "burns" : "", r.LeakM2 > 0 ? "leaks" : "", r.Air.PressureKPa < 1 ? "has no air" : "" }.Where(w => w != "").ToList();
            if (what.Count > 0)
                lines.Add($"{Capital(RoomName(map, r.Id))} {string.Join(", ", what)}.");
        }
        return lines;
    }

    InteriorAir AirOf(RoomAir air)
    {
        var rules = _game.GroundCombat.Rules.Interior!;
        return air.PressureKPa < rules.VacuumBelowKPa ? InteriorAir.Vacuum : air.PressureKPa > rules.MostPressureKPa ? InteriorAir.Crushing
            : air.PoisonKPa > rules.MostPoisonKPa ? InteriorAir.Poisonous : air.OxygenKPa < rules.LeastOxygenKPa ? InteriorAir.Thin : InteriorAir.Good;
    }

    InteriorFrame Frame(InteriorMap map, IEnumerable<InteriorGroup> groups)
    {
        RoomAir At(int room) => room == InteriorMap.Outside ? map.OutsideAir : map.Rooms[room].Air;
        return new InteriorFrame(
            map.Rooms.Select(r => new InteriorRoomFrame(AirOf(r.Air), r.Air.PressureKPa, r.Air.OxygenKPa, r.Air.Smoke, r.Fire, r.Damage, r.LeakM2, r.HeldBy) { LaserShare = GroundBeams.Through(r.Air.Smoke, _game.GroundCombat.Rules.Clash!.Smoke) }).ToList(),
            map.Passages.Select(p => new InteriorPassageFrame((InteriorDoor)p.State, p.MostHitPoints > 0 ? p.HitPoints / p.MostHitPoints : 0, p.IsOpen ? At(p.RoomA).PressureKPa - At(p.RoomB).PressureKPa : 0)).ToList(),
            groups.Select(g => new InteriorGroupFrame(g.Room, g.State.Members.Sum(m => m.Count) - g.State.CountWithAny(GroundCondition.Out), g.State.Suppression, g.State.Morale, g.State.Mood.ToString().ToLowerInvariant(),
                g.Charges, g.SetsAt, g.InFight, g.Surrendered ? "surrendered" : g.State.Withdrawn ? "gave up and left" : g.InFight ? "" : "nobody is left")).ToList());
    }

    public GroundInteriorView Interior(int factionId, int colonyId)
    {
        if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony) || Siege(colony, factionId) is not { } siege)
            return GroundInteriorView.None(colonyId, "No fight in there is known.");
        bool sees = siege.Yours || SeesAll(factionId);
        var db = siege.SideNames.Count > 0 && colony.TryGetDataBlob<InteriorFightDB>(out var fought) ? fought : null;
        var ruins = sees && colony.TryGetDataBlob<ColonyRuinsDB>(out var left) ? left : null;
        if ((db?.Fight?.Map ?? ruins?.Map) is not { } map)
            return GroundInteriorView.None(colonyId, "Its building is whole, and no fight in it is known.");
        // Whole again when no ruins are left: as the plan has it. What a ship is like now its own windows show.
        var now = db is { Over: false } || !sees || siege.IsShip ? null : ruins?.Map ?? ColonyRuins.Whole(colony, db!.StructureId, map.OutsideAir);
        // It is shown in the rooms of the fight, so not any more once the colony has built or lost some.
        static IEnumerable<object> Plan(InteriorMap of) => of.Rooms.Select(r => (object)r.SlotId).Concat(of.Passages.Select(p => (object)(p.RoomA, p.RoomB, p.Kind)));
        if (now != null && !Plan(now).SequenceEqual(Plan(map)))
            now = null;
        // Who has the colony has all of it.
        int holder = db != null && colony.FactionOwnerID == db.Factions[0] ? 0 : 1;
        now = now == null ? null : now with { Rooms = now.Rooms.Select(r => r with { HeldBy = holder }).ToList() };
        var fight = db?.Fight;
        var groups = fight == null ? new List<InteriorGroupView>() : GroupsOf(db!);
        var places = groups.Select((g, i) => (g.Id, i)).ToDictionary(g => g.Id, g => g.i);
        var design = colony.TryGetDataBlob<ShipInfoDB>(out var ship) ? DesignOf(map, ship.Design.Layout) : null;
        return new GroundInteriorView(colonyId, siege.ColonyName, siege.Building, siege.SideNames, siege.YourSide, db?.Started ?? ruins!.Since, _game.GroundCombat.Rules.Interior!.BeatSeconds, siege.Over, siege.State,
            AirOf(map.OutsideAir), map.OutsideAir.PressureKPa, (design?.Rooms ?? map.Rooms.Select(r => new InteriorRoomView(r.Id, r.Name, r.VolumeM3, r.CentreM.X, r.CentreM.Y, r.Objective) { LengthM = r.LengthM, WidthM = r.WidthM, HeadingRad = r.HeadingRad, PlotId = r.PlotId }).ToList())
                .Zip(KindsOf(colony, map), (r, kind) => r with { Kind = kind, Cover = map.Rooms[r.Id].Cover }).ToList(),
            map.Passages.Select(p => new InteriorPassageView(p.Id, p.RoomA, p.RoomB, p.Kind == PassageKind.Door)).ToList(), groups,
            db?.Frames.ToArray().Select(f => Frame(f.Map, f.Groups)).ToList() ?? new(),
            fight?.Events.OfType<GroupFired>().Select(f => new InteriorShotView(f.Beat, places[f.GroupId], places[f.TargetId], f.Rounds, f.Hits) { BeamShare = f.BeamShare }).ToList() ?? new(),
            fight?.Events.OfType<ChargesWentOff>().Select(c => new InteriorChargeView(c.Beat, places[c.GroupId], c.PassageId, c.RoomId, c.TntKg, c.Breached)).ToList() ?? new(),
            fight == null ? new List<InteriorLogLine>() : Log(db!, groups, places), "")
        {
            Now = now == null ? null : Frame(now, Array.Empty<InteriorGroup>()), IsShip = siege.IsShip, Hull = design?.Hull,
            Roads = map.Roads.Select(r => new ColonyRoadView(r.MinX, r.MinY, r.MaxX, r.MaxY, r.Bridge)).ToList(),
            River = map.River is { } river ? new ColonyRoadView(river.MinX, river.MinY, river.MaxX, river.MaxY, false) : null,
            Ways = map.Ways.Select(w => new ColonyWayView(w.Id, "", w.WidthM, w.PointsM.Select(p => new ColonyPointView(p.X, p.Y)).ToList(),
                w.Bridges.Select(b => new ColonyBridgeView(new ColonyPointView(b.FromM.X, b.FromM.Y), new ColonyPointView(b.ToM.X, b.ToM.Y))).ToList(), null, null)).ToList(),
            Rivers = map.Ways.Count > 0 && colony.TryGetDataBlob<ColonyLayoutDB>(out var saved)
                ? saved.Terrain.Rivers.Select(r => new ColonyWaterLineView(r.Kind.ToString(), r.HalfWidthM, r.CentreM.Select(p => new ColonyPointView(p.X, p.Y)).ToList())).ToList()
                : Array.Empty<ColonyWaterLineView>(),
            Report = fight == null ? Array.Empty<GroundSideReport>() : AfterActionReport.OfInterior(db!, siege.SideNames, groups.ToDictionary(g => g.Id), _game.StartingGameData),
        };
    }

    /// <summary>
    /// The rooms and hull of a ship as its design lays them out. Null when a room is not in the design: it was built in later, or the
    /// design has changed since.
    /// </summary>
    internal static (List<InteriorRoomView> Rooms, InteriorHullView Hull)? DesignOf(InteriorMap map, ShipLayout? layout)
    {
        if (layout == null || map.Rooms.Any(r => layout.Find(r.SlotId) == null))
            return null;
        var rooms = map.Rooms.Select(r =>
        {
            var slot = layout.Find(r.SlotId)!;
            return new InteriorRoomView(r.Id, r.Name, r.VolumeM3, slot.RectM.Centre.X, slot.RectM.Centre.Y, r.Objective)
            {
                LengthM = slot.RectM.Length, WidthM = slot.RectM.Width, ZM = slot.ZM, Straddles = slot.Side != SlotSide.Inside,
            };
        }).ToList();
        var fittings = layout.Slots.Where(s => s.Side != SlotSide.Inside && map.Rooms.All(r => r.SlotId != s.SlotId))
            .Select(s => new InteriorFittingView(s.RectM.Centre.X, s.RectM.Centre.Y, s.RectM.Length, s.RectM.Width)).ToList();
        return (rooms, new InteriorHullView(layout.ArmorOutlineM.Vertices.Select(v => new InteriorPoint(v.X, v.Y)).ToList(), fittings));
    }

    /// <summary>
    /// What each room is for (<see cref="InteriorRoomView.Kind"/>), read from the ship or colony as it is now, so that it need not be saved with
    /// the fight; for a ship's component that the fight destroyed, from the ship's design. Empty for a facility that is gone, and for a building of the data.
    /// </summary>
    IEnumerable<string> KindsOf(Entity place, InteriorMap map)
    {
        if (!place.TryGetDataBlob<ComponentInstancesDB>(out var parts))
            return map.Rooms.Select(_ => "");
        if (!place.TryGetDataBlob<ShipInfoDB>(out var ship))
        {
            var layout = ColonyLayoutBuilder.Build(parts, _game.StartingGameData);
            return map.Rooms.Select(r => layout.LotOf(r.SlotId)?.Kind ?? "");
        }
        return map.Rooms.Select(r =>
        {
            var design = parts.BySlot.TryGetValue(r.SlotId, out var part) ? part.Design : ship.Design.Components.Select(c => c.design).FirstOrDefault(d => r.SlotId.EndsWith(":" + d.UniqueID, StringComparison.Ordinal));
            if (design == null)
                return "";
            return (DamageRoles.All(design).Contains(ModuleRole.Bridge) ? ModuleRole.Bridge : DamageRoles.Of(design)).ToString().ToLowerInvariant();
        });
    }

    List<InteriorGroupView> GroupsOf(InteriorFightDB db)
    {
        var data = _game.StartingGameData;
        var numbers = new Dictionary<(int, string), int>();
        return db.Frames[0].Groups.Select(g =>
        {
            string design = data.GroundGroups.TryGetValue(g.State.GroupDesignId, out var known) ? known.Name : g.State.GroupDesignId;
            int number = numbers[(g.Side, design)] = numbers.GetValueOrDefault((g.Side, design)) + 1;
            return new InteriorGroupView(g.State.Id, $"{Capital(design)} {number}", db.Parties.First(p => p.Number == g.State.Id / 1000).Name, g.Side, g.State.Members.Sum(m => m.Count));
        }).ToList();
    }

    /// <summary>The fight in words. Shots tell only what they hit, and who fell in a beat is counted up for each group.</summary>
    List<InteriorLogLine> Log(InteriorFightDB db, List<InteriorGroupView> groups, Dictionary<int, int> places)
    {
        var map = db.Fight!.Map;
        var frames = db.Frames;
        var lines = new List<InteriorLogLine>();
        string Name(int id) => $"{groups[places[id]].Name} ({groups[places[id]].Party})";
        string Side(int side) => side == 0 ? "The attackers" : "The defenders";
        foreach (var beat in db.Fight.Events.GroupBy(e => e.Beat).OrderBy(b => b.Key))
        {
            void Tell(int id, int room, string text, bool important = false) => lines.Add(new InteriorLogLine(beat.Key, id < 0 ? -1 : places[id], room, text, important));
            foreach (var e in beat)
                switch (e)
                {
                    case ChargesSet set:
                        Tell(set.GroupId, -1, $"{Name(set.GroupId)} sets {(set.Charges == 1 ? "a charge" : $"{set.Charges} charges")} at {PassageName(map, map.Passages[set.PassageId])}.");
                        break;
                    case ChargesWentOff { PassageId: < 0 } thrown:
                        Tell(thrown.GroupId, thrown.RoomId, $"{Name(thrown.GroupId)} throws a charge {(thrown.RoomId < 0 ? "" : "into ")}{RoomName(map, thrown.RoomId)}.", true);
                        break;
                    case ChargesWentOff off:
                        Tell(off.GroupId, off.RoomId, $"{off.TntKg:0.#} kg of charges {(off.Breached ? "blow in" : "do not break")} {PassageName(map, map.Passages[off.PassageId])}.", true);
                        break;
                    case GroupEnteredRoom went:
                        Tell(went.GroupId, went.RoomId, went.RoomId < 0 ? $"{Name(went.GroupId)} gets out of the {(db.IsShip ? "ship" : db.StructureId == InteriorMaps.ColonyLayoutId ? "colony" : "building")}." : $"{Name(went.GroupId)} goes into {RoomName(map, went.RoomId)}.");
                        break;
                    case GroupFired { Hits: > 0 } shot:
                        Tell(shot.GroupId, -1, $"{Name(shot.GroupId)} fires on {Name(shot.TargetId)}: {shot.Rounds} rounds, {shot.Hits} hit{(shot.BeamShare is < 0.995 and var share ? $", {share:P0} of the light gets through the smoke" : "")}.");
                        break;
                    case GroupSurrendered gave:
                        Tell(gave.GroupId, gave.RoomId, $"{Name(gave.GroupId)} surrenders in {RoomName(map, gave.RoomId)}.", true);
                        break;
                    case GroupWithdrew left:
                        Tell(left.GroupId, -1, $"{Name(left.GroupId)} gives up: {left.Reason}.", true);
                        break;
                    case RoomTaken taken:
                        Tell(taken.GroupId, taken.RoomId, $"{Side(taken.Side)} have {(taken.Side == 0 ? "taken" : "taken back")} {RoomName(map, taken.RoomId)}{(map.Rooms[taken.RoomId].Objective ? ", which they fight for" : "")}.", true);
                        break;
                    case RoomDestroyed gone:
                        Tell(-1, gone.RoomId, $"{Capital(RoomName(map, gone.RoomId))} is destroyed{(gone.Lost > 0 ? $" with {gone.Lost} people in it" : "")}.", true);
                        break;
                    case RoomHoled holed:
                        Tell(-1, holed.RoomId, $"The hull is holed at {RoomName(map, holed.RoomId)}.", true);
                        break;
                }
            static bool Falls(GroundCondition before, GroundCondition after) => (after & ~before & GroundCondition.Out) != 0;
            foreach (var hurt in beat.OfType<MemberHit>().GroupBy(h => h.GroupId))
                if (hurt.Count(h => Falls(h.Before, h.After)) is var down && hurt.Count(h => !Falls(h.Before, h.After) && h.After != h.Before) is var wounded && down + wounded > 0)
                    Tell(hurt.Key, -1, $"{Name(hurt.Key)} has {(down > 0 ? $"{down} dead or down" : "")}{(down > 0 && wounded > 0 ? " and " : "")}{(wounded > 0 ? $"{wounded} wounded" : "")}.");
            foreach (var hurt in beat.OfType<MemberStricken>().GroupBy(h => (h.GroupId, h.RoomId, h.ByFire)))
                Tell(hurt.Key.GroupId, hurt.Key.RoomId, $"{(hurt.Key.ByFire ? "The fire" : "The air")} {(hurt.Key.RoomId < 0 ? "outside" : "in " + RoomName(map, hurt.Key.RoomId))} strikes down {hurt.Count()} of {Name(hurt.Key.GroupId)}.", !hurt.Key.ByFire);
        }
        for (int n = 1; n < frames.Count; n++)
            foreach (var (before, after) in frames[n - 1].Map.Rooms.Zip(frames[n].Map.Rooms))
            {
                if (AirOf(after.Air) != AirOf(before.Air) || before.Air.PressureKPa >= 50 && after.Air.PressureKPa < 50)
                    lines.Add(new InteriorLogLine(n - 1, -1, after.Id, $"The air of {RoomName(map, after.Id)} goes from {before.Air.PressureKPa:0} to {after.Air.PressureKPa:0} kPa: {Words(AirOf(after.Air))}.", true));
                if (before.Fire <= 0 && after.Fire > 0)
                    lines.Add(new InteriorLogLine(n - 1, -1, after.Id, $"A fire breaks out in {RoomName(map, after.Id)}.", true));
            }
        return lines.OrderBy(l => l.Beat).ToList();
    }

    static string Words(InteriorAir air) => air switch
    {
        InteriorAir.Good => "people can breathe there",
        InteriorAir.Thin => "too thin to breathe",
        InteriorAir.Vacuum => "a vacuum",
        InteriorAir.Poisonous => "poisonous",
        _ => "a crushing pressure",
    };
}
