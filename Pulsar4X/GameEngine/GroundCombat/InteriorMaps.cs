using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Weapons;

namespace Pulsar4X.GroundCombat;

/// <summary>Makes the map of rooms that is fought over (<see cref="InteriorClash"/>), from a building's plan or from a live ship.</summary>
public static class InteriorMaps
{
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
        var pairs = (from a in Enumerable.Range(0, modules.Count) from b in Enumerable.Range(a + 1, modules.Count - a - 1)
                     let gap = Gap(At(a), At(b)) orderby gap, (At(a).Center - At(b).Center).Length, a, b select (A: a, B: b, Gap: gap)).ToList();
        var joined = Enumerable.Range(0, modules.Count).ToArray();
        foreach (var (a, b, gap) in pairs)
        {
            var between = (Nearest(At(a), At(b).Center) + Nearest(At(b), At(a).Center)) * 0.5;
            double weaker = Math.Min(Health(a), Health(b));
            if (joined[a] != joined[b])
            {
                Join(a, b, PassageKind.Door, rules.ShipDoorM2, rules.ShipDoorHitPoints * weaker, between);
                int old = joined[b];
                for (int i = 0; i < joined.Length; i++)
                    if (joined[i] == old)
                        joined[i] = joined[a];
            }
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

    static InteriorMap Checked(InteriorMap map, string of) => map.Problem() is { } problem ? throw new ArgumentException($"nobody can fight in '{of}': {problem}") : map;

    /// <summary>The empty space between two rectangles; 0 when they touch.</summary>
    static double Gap(Rect2d a, Rect2d b)
        => new Vec2d(Math.Max(0, Math.Max(a.X - b.MaxX, b.X - a.MaxX)), Math.Max(0, Math.Max(a.Y - b.MaxY, b.Y - a.MaxY))).Length;

    static Vec2d Nearest(Rect2d r, Vec2d p) => new(Math.Clamp(p.X, r.X, r.MaxX), Math.Clamp(p.Y, r.Y, r.MaxY));

    /// <summary>How far a rectangle is from the hull, and its point there: of its corners and the middles of its sides, the nearest.</summary>
    static (double GapM, Vec2d AtM) ToOutline(Rect2d r, IReadOnlyList<Vec2d> outline)
    {
        var points = from x in new[] { r.X, r.Center.X, r.MaxX } from y in new[] { r.Y, r.Center.Y, r.MaxY } where x != r.Center.X || y != r.Center.Y select new Vec2d(x, y);
        return points.Select(p => (Gap: Enumerable.Range(0, outline.Count).Min(i => ToLine(p, outline[i], outline[(i + 1) % outline.Count])), p)).MinBy(p => p.Gap);

        static double ToLine(Vec2d p, Vec2d a, Vec2d b)
        {
            var (along, to) = (b - a, p - a);
            double length2 = along.X * along.X + along.Y * along.Y;
            double t = length2 > 0 ? Math.Clamp((to.X * along.X + to.Y * along.Y) / length2, 0, 1) : 0;
            return (p - (a + along * t)).Length;
        }
    }
}
