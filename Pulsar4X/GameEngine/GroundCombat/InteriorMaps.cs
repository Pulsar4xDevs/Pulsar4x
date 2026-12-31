using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Weapons;

namespace Pulsar4X.GroundCombat;

/// <summary>Makes the map of rooms that is fought over (<see cref="InteriorClash"/>), from a building's plan, a colony's facilities or a live ship.</summary>
public static class InteriorMaps
{
    /// <summary>Stands in <see cref="InteriorFightDB.StructureId"/> for a colony's own facilities (<see cref="OfColony"/>), which are no building of the data.</summary>
    public const string ColonyLayoutId = "colony-layout";

    /// <summary>The kinds of facility (<see cref="ColonyLot.Kind"/>) that a colony is held from.</summary>
    static readonly string[] _keyKinds = { "admin", "command", "control", "academy", "habitat" };

    /// <summary>A building as its plan says, whole and with good air.</summary>
    /// <param name="outside">The air round it (<see cref="InteriorAtmosphere.Of(Entity, Modding.ModDataStore)"/>).</param>
    public static InteriorMap Of(GroundStructureBlueprint plan, RoomAir outside, GroundInteriorRulesBlueprint rules)
    {
        var ids = plan.Rooms.Select(r => r.Id).ToList();
        int Place(string id) => id == GroundStructureBlueprint.Outside ? InteriorMap.Outside : ids.IndexOf(id) is >= 0 and var room ? room
            : throw new ArgumentException($"'{plan.UniqueID}' has a passage to '{id}', which is no room of it");
        var rooms = plan.Rooms.Select((r, i) => new InteriorRoom(i, r.Name, r.VolumeM3, r.Cover, new Vec3d(r.CentreM[0], r.CentreM[1], r.CentreM[2]), new RoomAir(rules.OxygenKPa, rules.InertKPa))
        {
            Objective = r.Objective,
        }).ToList();
        var passages = plan.Passages.Select((p, i) =>
        {
            int a = Place(p.From), b = Place(p.To);
            var ends = new[] { a, b }.Where(r => r != InteriorMap.Outside).Select(r => rooms[r].CentreM).ToList();
            return new InteriorPassage(i, a, b, p.Kind, p.Kind == PassageKind.Bulkhead && p.State != PassageState.Breached ? PassageState.Locked : p.State, p.AreaM2, p.HitPoints, p.HitPoints)
            {
                AtM = ends.Count == 0 ? Vec3d.Zero : (ends[0] + ends[^1]) * 0.5,
            };
        }).ToList();
        return Checked(new InteriorMap(rooms, passages, outside), plan.UniqueID);
    }

    /// <summary>
    /// A ship as it is now: a room for each live component inside the hull that is large enough, doors that join them all, bulkheads between
    /// others that stand close, and the hull round the outermost, with a hatch in the component nearest to it. Damaged components have weaker
    /// doors, and a room at an armour plate with a hole has no air. The bridges are the objectives.
    /// </summary>
    public static InteriorMap Of(Entity ship)
    {
        var rules = ship.Manager!.Game.StartingGameData.GroundCombatRules[CoreIds.GroundCombatRules].Interior
            ?? throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' has no {nameof(GroundCombatRulesBlueprint.Interior)}, so there are no fights inside");
        var scene = ShipSceneBuilder.Build(ship);
        var plan = scene.Slices[0];
        var health = ship.Need<ComponentInstancesDB>().BySlot;
        var bounds = plan.Blocks.GroupBy(b => b.SlotId).ToDictionary(b => b.Key, b =>
        {
            double x = b.Min(r => r.BoundsM.X), y = b.Min(r => r.BoundsM.Y);
            return new Rect2d(x, y, b.Max(r => r.BoundsM.MaxX) - x, b.Max(r => r.BoundsM.MaxY) - y);
        });
        var modules = (scene.Modules ?? Array.Empty<SceneModule>()).Where(m => m.Mount is ModuleMount.Internal or ModuleMount.Straddle
            && m.VolumeM3 * rules.ShipOpenShare >= rules.ShipLeastRoomM3 && bounds.ContainsKey(m.SlotId)).ToList();
        if (modules.Count == 0)
            throw new ArgumentException($"'{scene.DesignId}' has no component that people can go into");

        // Without a bridge it is won by who has most of the crew's places.
        bool IsBridge(SceneModule m) => m.Role == ModuleRole.Bridge || m.AlsoRoles.Contains(ModuleRole.Bridge);
        var seat = modules.OrderByDescending(m => m.Crew).ThenByDescending(m => m.VolumeM3).First();
        bool Objective(SceneModule m) => modules.Any(IsBridge) ? IsBridge(m) : m == seat;
        Rect2d At(int room) => bounds[modules[room].SlotId];
        double Health(int room) => health[modules[room].SlotId].HealthPercent;

        var leaks = new double[modules.Count];
        foreach (var plate in plan.Blocks.Where(b => b.Contents == BlockContents.Armor && ShipArmor.GetArmorPlateHealth(ship, b.SlotId) <= 0))
            leaks[Enumerable.Range(0, modules.Count).MinBy(r => Gap(At(r), plate.BoundsM))] += rules.ShipLeakM2;

        var passages = new List<InteriorPassage>();
        void Join(int a, int b, PassageKind kind, double areaM2, double hitPoints, Vec2d at)
        {
            bool whole = hitPoints > 0;
            // Everybody aboard has the keys of the bridge and of the way out.
            var state = !whole ? PassageState.Breached : kind == PassageKind.Bulkhead || b == InteriorMap.Outside || Objective(modules[a]) || Objective(modules[b]) ? PassageState.Locked : PassageState.Closed;
            passages.Add(new InteriorPassage(passages.Count, a, b, kind, state, areaM2, hitPoints, hitPoints) { AtM = new Vec3d(at.X, at.Y, 0) });
        }

        // Doors: the shortest set that joins every room to every other. Bulkheads: the other close pairs.
        foreach (var (a, b, gap, between, joins) in Pairs(Enumerable.Range(0, modules.Count).Select(At).ToList()))
        {
            double weaker = Math.Min(Health(a), Health(b));
            if (joins)
                Join(a, b, PassageKind.Door, rules.ShipDoorM2, rules.ShipDoorHitPoints * weaker, between);
            else if (gap <= rules.ShipBulkheadGapM)
                Join(a, b, PassageKind.Bulkhead, rules.ShipBulkheadM2, rules.ShipBulkheadHitPoints * weaker, between);
        }
        var hull = Enumerable.Range(0, modules.Count).Select(r => (Room: r, Wall: ToOutline(At(r), plan.ArmorOutlineM))).OrderBy(r => r.Wall.GapM).ThenBy(r => r.Room).ToList();
        Join(hull[0].Room, InteriorMap.Outside, PassageKind.Door, rules.ShipDoorM2, rules.ShipDoorHitPoints * Health(hull[0].Room), hull[0].Wall.AtM);
        foreach (var (room, wall) in hull.Where(r => r.Wall.GapM <= rules.ShipHullGapM))
            Join(room, InteriorMap.Outside, PassageKind.Bulkhead, rules.ShipBulkheadM2, rules.ShipHullHitPoints, wall.AtM);

        var rooms = modules.Select((m, i) => new InteriorRoom(i, m.Name, m.VolumeM3 * rules.ShipOpenShare, rules.ShipCover, new Vec3d(At(i).Center.X, At(i).Center.Y, 0),
            leaks[i] > 0 ? default : new RoomAir(rules.OxygenKPa, rules.InertKPa)) { Objective = Objective(m), SlotId = m.SlotId, LeakM2 = leaks[i] }).ToList();
        return Checked(new InteriorMap(rooms, passages, default), scene.DesignId);
    }

    /// <summary>Whether a colony has facilities to be fought over in.</summary>
    internal static bool HasLayout(Entity colony) => colony.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.AllComponents.Count > 0;

    /// <summary>One or more lots of a colony that are one room, named after the largest.</summary>
    sealed record Site(Rect2d AtM, ColonyLot Lot, int Lots, double VolumeM3, bool Key);

    /// <summary>
    /// A colony as it is laid out now (<see cref="ColonyLayoutBuilder"/>): a room for each lot, where it stands. Doors join all of them by the
    /// shortest ways, and those that can be reached from outside the colony have doors there. Where people can breathe outside, these are
    /// open or shut like any door, and neighbours have ways between them. Where they cannot, all doors are shut, the outer ones are locked
    /// airlocks, and between other neighbours are walls. The seats of its administration and its habitats are the objectives, behind locked
    /// doors; without any it is the largest lot. A colony without facilities is the building that the rules give it (<see cref="ColonyAssaults.StructureOf"/>).
    /// </summary>
    /// <param name="outside">The air round it.</param>
    public static InteriorMap OfColony(Entity colony, RoomAir outside)
    {
        var game = colony.Manager!.Game;
        var rules = game.GroundCombat.Rules.Interior!;
        if (!HasLayout(colony))
            return Of(ColonyAssaults.StructureOf(colony), outside, rules);
        if (colony.TryGetDataBlob<ColonyLayoutDB>(out var saved) && saved.Plots.Any(p => p.Status == PlotStatus.Built && p.Footprint != null))
            return OfSaved(colony, saved, outside, rules);

        var layout = ColonyLayoutBuilder.Build(colony.Need<ComponentInstancesDB>(), game.StartingGameData);
        var sites = layout.Lots.Select(l => new Site(new Rect2d(l.RectM.MinX, l.RectM.MinY, l.RectM.Length, l.RectM.Width), l, 1,
            l.Cells.Count * l.Footprint.AreaM2 * l.Footprint.HeightM * rules.ColonyOpenShare, _keyKinds.Contains(l.Kind))).ToList();
        while (sites.Count > Math.Max(1, rules.ColonyMostRooms) && Merged(sites))
        {
        }
        var largest = sites.MaxBy(s => s.AtM.Area);
        bool Objective(int room) => sites.Any(s => s.Key) ? sites[room].Key : sites[room] == largest;
        bool breathable = InteriorAtmosphere.Danger(outside, rules) < rules.BadAirOutChance;

        var passages = new List<InteriorPassage>();
        void Join(int a, int b, PassageKind kind, PassageState state, Vec2d at)
        {
            double hitPoints = kind == PassageKind.Door ? rules.ColonyDoorHitPoints : rules.ColonyWallHitPoints;
            passages.Add(new InteriorPassage(passages.Count, a, b, kind, state, kind == PassageKind.Door ? rules.ColonyDoorM2 : rules.ColonyWallM2, hitPoints, hitPoints) { AtM = new Vec3d(at.X, at.Y, 0) });
        }
        foreach (var (a, b, gap, between, joins) in Pairs(sites.Select(s => s.AtM).ToList()))
            // Neighbours have no more than a road between them.
            if (joins || gap <= 1.01 * layout.RoadM)
            {
                var kind = joins || breathable ? PassageKind.Door : PassageKind.Bulkhead;
                Join(a, b, kind, kind == PassageKind.Bulkhead || Objective(a) || Objective(b) ? PassageState.Locked : breathable ? PassageState.Open : PassageState.Closed, between);
            }

        var outer = Enumerable.Range(0, sites.Count).Select(r => (Room: r, Way: WayOut(sites, r))).Where(r => r.Way != null).ToList();
        // What they come for has a door of its own to the outside only when nothing else has one.
        bool others = outer.Any(r => !Objective(r.Room));
        foreach (var (room, way) in outer)
            if (Objective(room) && others)
                Join(room, InteriorMap.Outside, PassageKind.Bulkhead, PassageState.Locked, way!.Value);
            else
                Join(room, InteriorMap.Outside, PassageKind.Door, breathable && !Objective(room) ? PassageState.Closed : PassageState.Locked, way!.Value);

        var rooms = sites.Select((s, i) => new InteriorRoom(i, s.Lots == 1 ? s.Lot.Design.Name : $"{s.Lot.Design.Name} and {s.Lots - 1} more", Math.Clamp(s.VolumeM3, rules.ColonyLeastRoomM3, rules.ColonyMostRoomM3),
            CoverOf(s.Lot.Kind), new Vec3d(s.AtM.Center.X, s.AtM.Center.Y, 0), new RoomAir(rules.OxygenKPa, rules.InertKPa))
        {
            Objective = Objective(i), SlotId = s.Lot.Cells[0].SlotIds[0], LengthM = s.AtM.Width, WidthM = s.AtM.Height,
        }).ToList();
        // The colony's roads and bridges go with the rooms, from the same layout. Rivers are the saved terrain's now (slice 6), not a synthetic band.
        var roads = layout.RoadsOrEmpty.Select(r => new InteriorRoad(r.RectM.MinX, r.RectM.MinY, r.RectM.MaxX, r.RectM.MaxY, r.Bridge)).ToList();
        return Checked(new InteriorMap(rooms, passages, outside) { Roads = roads }, ColonyLayoutId);
    }

    /// <summary>
    /// A colony from its saved layout: a room for each built plot only, its footprint as saved (turned, inside its plot); reserved, queued and
    /// freed ground has no room, door or objective. Each room's entrance is the middle of the side of its footprint nearest to a road, so
    /// every room is reached by the road network, which is the outside. Where people can breathe outside these are doors, shut, and where
    /// they cannot, locked airlocks; the objectives' are locked either way. With more built plots than <see cref="GroundInteriorRulesBlueprint.ColonyMostRooms"/>,
    /// the key facilities and then the largest are the rooms.
    /// </summary>
    static InteriorMap OfSaved(Entity colony, ColonyLayoutDB saved, RoomAir outside, GroundInteriorRulesBlueprint rules)
    {
        var data = colony.Manager!.Game.StartingGameData;
        var parts = colony.Need<ComponentInstancesDB>().AllComponents;
        var built = saved.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null && p.InstallationId != null && parts.ContainsKey(p.InstallationId))
            .Select(p =>
            {
                var part = parts[p.InstallationId!];
                var kind = FacilityFootprints.KindOf(part.Design, FacilityFootprints.ShapeOf(part.Design, data));
                return (Plot: p, Part: part, Kind: kind, At: p.Footprint!.Value, Key: _keyKinds.Contains(kind));
            })
            .OrderByDescending(s => s.Key).ThenByDescending(s => s.At.Area).ThenBy(s => s.Plot.Id, StringComparer.Ordinal)
            .Take(Math.Max(1, rules.ColonyMostRooms))
            .OrderBy(s => s.Plot.Id, StringComparer.Ordinal).ToList();
        if (built.Count == 0)
            return Of(ColonyAssaults.StructureOf(colony), outside, rules);

        var largest = built.MaxBy(s => s.At.Area);
        bool Objective(int room) => built.Any(s => s.Key) ? built[room].Key : built[room] == largest;
        bool breathable = InteriorAtmosphere.Danger(outside, rules) < rules.BadAirOutChance;

        var ways = saved.Roads.Select(r => new InteriorWay(r.Id, r.Points.Select(p => new Vec2d(p.X, p.Y)).ToList(), r.WidthM,
            r.Bridges.Select(b => new InteriorBridge(new Vec2d(b.FromM.X, b.FromM.Y), new Vec2d(b.ToM.X, b.ToM.Y))).ToList())).ToList();
        double ToRoad(Vec2d p) => ways.Count == 0 ? -(p.X * p.X + p.Y * p.Y)
            : ways.Min(w => Enumerable.Range(0, Math.Max(0, w.PointsM.Count - 1)).Select(i => ToSegment(p, w.PointsM[i], w.PointsM[i + 1])).DefaultIfEmpty(double.MaxValue).Min());

        var passages = new List<InteriorPassage>();
        for (int i = 0; i < built.Count; i++)
        {
            var at = built[i].At;
            var sides = new[] { at.Along * (at.Length / 2), at.Along * (-at.Length / 2), at.Across * (at.Width / 2), at.Across * (-at.Width / 2) }
                .Select(o => new Vec2d(at.Centre.X + o.X, at.Centre.Y + o.Y));
            // Without roads, the side farthest from the middle of the colony.
            var door = sides.MinBy(ToRoad);
            var state = Objective(i) || !breathable ? PassageState.Locked : PassageState.Closed;
            passages.Add(new InteriorPassage(passages.Count, i, InteriorMap.Outside, PassageKind.Door, state, rules.ColonyDoorM2, rules.ColonyDoorHitPoints, rules.ColonyDoorHitPoints)
            {
                AtM = new Vec3d(door.X, door.Y, 0),
            });
        }

        var rooms = built.Select((s, i) =>
        {
            var height = FacilityFootprints.Of(s.Part.Design, data).HeightM;
            double volume = s.At.Area * (height > 0 ? height : 1) * rules.ColonyOpenShare;
            return new InteriorRoom(i, s.Part.Design.Name, Math.Clamp(volume, rules.ColonyLeastRoomM3, rules.ColonyMostRoomM3), CoverOf(s.Kind),
                new Vec3d(s.At.Centre.X, s.At.Centre.Y, 0), new RoomAir(rules.OxygenKPa, rules.InertKPa))
            {
                Objective = Objective(i), SlotId = s.Part.SlotId ?? s.Part.UniqueID, LengthM = s.At.Length, WidthM = s.At.Width, HeadingRad = s.At.HeadingRad, PlotId = s.Plot.Id,
            };
        }).ToList();
        return Checked(new InteriorMap(rooms, passages, outside) { Ways = ways }, ColonyLayoutId);
    }

    static double ToSegment(Vec2d p, Vec2d a, Vec2d b)
    {
        var (along, to) = (b - a, p - a);
        double length2 = along.X * along.X + along.Y * along.Y;
        double t = length2 > 0 ? Math.Clamp((to.X * along.X + to.Y * along.Y) / length2, 0, 1) : 0;
        return (p - (a + along * t)).Length;
    }

    /// <summary>Between machines and stores there is much to hide behind, on fields and landing pads little.</summary>
    static double CoverOf(string kind) => kind switch
    {
        "storage" or "cargo" or "fuel" or "industry" or "refinery" or "shipyard" or "power" or "mine" => 0.6,
        "admin" or "command" or "control" or "academy" or "habitat" or "research" => 0.5,
        "farm" or "spaceport" or "airfield" or "survey" => 0.2,
        _ => 0.4,
    };

    /// <summary>
    /// Makes one of the two sites that together take up the least ground with nothing else on it; an objective stays by itself as long as
    /// others are left. False when no two can be one.
    /// </summary>
    static bool Merged(List<Site> sites)
    {
        var pairs = (from a in Enumerable.Range(0, sites.Count) from b in Enumerable.Range(a + 1, sites.Count - a - 1)
                     let all = Around(sites[a].AtM, sites[b].AtM) where !sites.Where((s, i) => i != a && i != b && Gap(s.AtM, all) <= 0).Any()
                     orderby sites[a].Key || sites[b].Key, all.Area, a, b select (A: a, B: b, All: all)).ToList();
        if (pairs.Count == 0)
            return false;
        var (first, second, ground) = pairs[0];
        Site one = sites[first], other = sites[second];
        sites[first] = new Site(ground, (one.AtM.Area >= other.AtM.Area ? one : other).Lot, one.Lots + other.Lots, one.VolumeM3 + other.VolumeM3, one.Key || other.Key);
        sites.RemoveAt(second);
        return true;
    }

    /// <summary>The least rectangle round two others.</summary>
    static Rect2d Around(Rect2d a, Rect2d b)
    {
        double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Rect2d(x, y, Math.Max(a.MaxX, b.MaxX) - x, Math.Max(a.MaxY, b.MaxY) - y);
    }

    /// <summary>The middle of a side of a site that nothing stands before, of several the one nearest to the edge of the colony; null when it is built in.</summary>
    static Vec2d? WayOut(List<Site> sites, int room)
    {
        var at = sites[room].AtM;
        var colony = sites.Select(s => s.AtM).Aggregate(Around);
        var others = sites.Where((_, i) => i != room).Select(s => s.AtM).ToList();
        var abreast = others.Where(o => o.Y < at.MaxY && o.MaxY > at.Y).ToList();
        var inLine = others.Where(o => o.X < at.MaxX && o.MaxX > at.X).ToList();
        var sides = new (bool Free, double ToEdgeM, Vec2d AtM)[]
        {
            (!abreast.Any(o => o.X < at.X), at.X - colony.X, new Vec2d(at.X, at.Center.Y)),
            (!abreast.Any(o => o.X > at.X), colony.MaxX - at.MaxX, new Vec2d(at.MaxX, at.Center.Y)),
            (!inLine.Any(o => o.Y < at.Y), at.Y - colony.Y, new Vec2d(at.Center.X, at.Y)),
            (!inLine.Any(o => o.Y > at.Y), colony.MaxY - at.MaxY, new Vec2d(at.Center.X, at.MaxY)),
        };
        return sides.Where(s => s.Free).OrderBy(s => s.ToEdgeM).Select(s => (Vec2d?)s.AtM).FirstOrDefault();
    }

    /// <summary>
    /// Lets charges go off in the live ship itself, as any other hit on it: its components, hull and saved damage are what they were left as,
    /// and are changed for good. A damage engine without <see cref="DamageCaps.Interiors"/> gives way to Simple.
    /// </summary>
    public static InteriorBlasts BlastsOn(Entity ship, Entity? attacker) => blast =>
    {
        var before = ship.Need<ComponentInstancesDB>().BySlot.Keys.ToHashSet();
        var charge = new InsideDetonation(new ImpactGeometry(null, blast.AtM, blast.Direction), blast.TntKg * GroundStrike.TntJPerKg, "breaching-charge")
        {
            JetDepthM = blast.JetDepthMm / 1000, JetDiameterM = blast.JetDiameterMm / 1000,
        };
        var applied = ship.Manager!.Game.Damage.ResolveAndApply(ship, new DamageEvent[] { charge }, attacker, "Breaching charge");
        if (!applied.ShipDestroyed)
            before.ExceptWith(ship.Need<ComponentInstancesDB>().BySlot.Keys);
        return new InteriorBlastDamage(applied.Result.Breaches, before, applied.ShipDestroyed);
    };

    /// <summary>The live health of the components that are a ship's rooms, 0 for one that is gone, and of the armour plates with a hole.</summary>
    internal static Dictionary<string, float> HealthOf(Entity ship, InteriorMap map)
    {
        var parts = ship.Need<ComponentInstancesDB>().BySlot;
        var health = map.Rooms.ToDictionary(r => r.SlotId, r => parts.TryGetValue(r.SlotId, out var part) ? part.HealthPercent : 0);
        foreach (var (plate, left) in ShipArmor.DamagedPlates(ship))
            if (left <= 0 && ShipArmor.IsArmorSlot(plate))
                health[plate] = left;
        return health;
    }

    /// <summary>
    /// A fight in a ship, with what has happened to the live ship since the last beat: new holes let the air out, a component that is gone
    /// takes everybody in it along, and one that is damaged has weaker doors, and burns when a fire in the ship did it.
    /// </summary>
    /// <param name="known">The health that the fight knows of (<see cref="HealthOf"/>).</param>
    internal static InteriorFight Refreshed(InteriorFight fight, Entity ship, IReadOnlyDictionary<string, float> known)
    {
        var rules = ship.Manager!.Game.GroundCombat.Rules.Interior!;
        var health = HealthOf(ship, fight.Map);
        var rooms = fight.Map.Rooms.ToArray();
        var passages = fight.Map.Passages.ToArray();
        var groups = fight.Groups.ToArray();
        var events = fight.Events.ToList();

        var holed = health.Keys.Where(slot => ShipArmor.IsArmorSlot(slot) && !known.ContainsKey(slot)).ToHashSet();
        if (holed.Count > 0)
            foreach (var plate in ShipSceneBuilder.Build(ship).Slices[0].Blocks.Where(b => holed.Contains(b.SlotId)))
            {
                var room = rooms.MinBy(r => (new Vec2d(r.CentreM.X, r.CentreM.Y) - plate.BoundsM.Center).Length)!;
                if (room.LeakM2 <= 0)
                    events.Add(new RoomHoled(fight.Beat, room.Id));
                rooms[room.Id] = room with { LeakM2 = room.LeakM2 + rules.ShipLeakM2 };
            }

        bool burning = ship.TryGetDataBlob<ShipDamageStateDB>(out var state) && state.ChangesOverTime;
        foreach (var room in rooms.ToList())
        {
            float now = health[room.SlotId], before = known.GetValueOrDefault(room.SlotId, 1);
            if (now >= before)
                continue;
            rooms[room.Id] = room with { Damage = Math.Max(room.Damage, 100 * (1 - now)), Fire = burning && now > 0 ? Math.Max(room.Fire, rules.ChargeFire) : room.Fire };
            foreach (var p in passages.Where(p => (p.RoomA == room.Id || p.RoomB == room.Id) && p.State != PassageState.Breached).ToList())
            {
                if (now <= 0 && p.Kind == PassageKind.Door)
                    passages[p.Id] = p with { State = PassageState.Breached, HitPoints = 0 };
                // The hull is as strong as before.
                else if (!p.LeadsOutside)
                    passages[p.Id] = p with { HitPoints = Math.Min(p.HitPoints, Math.Max(1, now * (p.Kind == PassageKind.Door ? rules.ShipDoorHitPoints : rules.ShipBulkheadHitPoints))) };
            }
            if (now > 0)
                continue;
            int lost = 0;
            for (int i = 0; i < groups.Length; i++)
                if (groups[i].Room == room.Id && !groups[i].State.Withdrawn)
                {
                    var group = groups[i].State;
                    lost += ColonyAssaults.Living(new[] { group });
                    groups[i] = groups[i] with { State = group with { Members = group.Members.Select(m => m with { Condition = m.Condition & ~GroundCondition.Stabilised | GroundCondition.Out }).ToList() } };
                }
            events.Add(new RoomDestroyed(fight.Beat, room.Id, lost));
        }
        return fight with { Map = fight.Map with { Rooms = rooms, Passages = passages }, Groups = groups, Events = events };
    }

    static InteriorMap Checked(InteriorMap map, string of) => map.Problem() is { } problem ? throw new ArgumentException($"nobody can fight in '{of}': {problem}") : map;

    /// <summary>
    /// Every two rooms, the nearest to each other first, with the place half way between them. Those that join (<c>Joins</c>) are the shortest
    /// set of ways from every room to every other.
    /// </summary>
    static IEnumerable<(int A, int B, double GapM, Vec2d Between, bool Joins)> Pairs(IReadOnlyList<Rect2d> at)
    {
        var pairs = (from a in Enumerable.Range(0, at.Count) from b in Enumerable.Range(a + 1, at.Count - a - 1)
                     let gap = Gap(at[a], at[b]) orderby gap, (at[a].Center - at[b].Center).Length, a, b select (A: a, B: b, Gap: gap)).ToList();
        var joined = Enumerable.Range(0, at.Count).ToArray();
        foreach (var (a, b, gap) in pairs)
        {
            int one = joined[a], other = joined[b];
            for (int i = 0; i < joined.Length; i++)
                if (joined[i] == other)
                    joined[i] = one;
            yield return (a, b, gap, (Nearest(at[a], at[b].Center) + Nearest(at[b], at[a].Center)) * 0.5, one != other);
        }
    }

    /// <summary>The empty space between two rectangles; 0 when they touch.</summary>
    static double Gap(Rect2d a, Rect2d b)
        => new Vec2d(Math.Max(0, Math.Max(a.X - b.MaxX, b.X - a.MaxX)), Math.Max(0, Math.Max(a.Y - b.MaxY, b.Y - a.MaxY))).Length;

    static Vec2d Nearest(Rect2d r, Vec2d p) => new(Math.Clamp(p.X, r.X, r.MaxX), Math.Clamp(p.Y, r.Y, r.MaxY));

    /// <summary>How far a rectangle is from the hull, and its point there: of its corners and the middles of its sides, the nearest.</summary>
    static (double GapM, Vec2d AtM) ToOutline(Rect2d r, IReadOnlyList<Vec2d> outline)
    {
        var points = from x in new[] { r.X, r.Center.X, r.MaxX } from y in new[] { r.Y, r.Center.Y, r.MaxY } where x != r.Center.X || y != r.Center.Y select new Vec2d(x, y);
        return points.Select(p => (Gap: Enumerable.Range(0, outline.Count).Min(i => ToSegment(p, outline[i], outline[(i + 1) % outline.Count])), p)).MinBy(p => p.Gap);
    }
}
