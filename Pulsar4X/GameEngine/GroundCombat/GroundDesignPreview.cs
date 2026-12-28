using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.GroundCombat;

/// <summary>What a triangle of a <see cref="GroundDesignPreview"/>'s model is, for the player.</summary>
/// <param name="Place">Where on the unit it is: "Torso, front", "Sides".</param>
/// <param name="Layers">Every layer from this one in, outermost first: "10 mm hard steel".</param>
/// <param name="SteelMm">What those layers are worth together, square on, as rolled armour steel.</param>
/// <param name="Open">Of a block that is open to the eye (<see cref="GroundBlockBlueprint.Open"/>): not to be drawn from outside.</param>
public sealed record GroundPlateInfo(string Place, IReadOnlyList<string> Layers, double SteelMm, bool Open);

/// <summary>A ground design as something to look at: the very model that the damage engine shoots at in the duel tables.</summary>
/// <param name="Model">In the frame of <see cref="GroundTarget.Scene"/>, where a person lies along X.</param>
/// <param name="Plates">For each of the model's plates.</param>
/// <param name="Gear">Weapons outside the hull, and a soldier's ammunition, for the looks only: the damage engine is not told of them.</param>
/// <param name="Exact">The damage engine's own model. False: just the shape, because the engine in use fights on a flat plan.</param>
/// <param name="Missing">What could not be put in, and why; empty when all of the design is there.</param>
public sealed record GroundDesignPreview(GroundTarget Target, ReplayModel3D Model, IReadOnlyList<GroundPlateInfo> Plates, IReadOnlyList<ReplayModule3D> Gear, bool Exact, string Missing)
{
    /// <summary>
    /// The preview of a design, or null, with the reason, when there is nothing to show yet. A design with something wrong with it is shown
    /// without the components that do not go in.
    /// </summary>
    internal static GroundDesignPreview? Of(GroundDesignBlueprint design, ModDataStore data, DuelTableSampler sampler, out string problem)
    {
        problem = "";
        GroundTarget? target = null;
        try
        {
            target = GroundSceneBuilder.Build(design, data);
        }
        catch (ArgumentException e)
        {
            problem = e.InnerException?.Message ?? e.Message;
        }
        if (target == null)
        {
            // Each component that goes in with those before it.
            var parts = new List<string>();
            foreach (string id in design.Components)
            {
                parts.Add(id);
                try
                {
                    target = GroundSceneBuilder.Build(new GroundDesignBlueprint { UniqueID = design.UniqueID, Species = design.Species, Components = parts, Fittings = design.Fittings, CustomHull = design.CustomHull }, data);
                }
                catch (ArgumentException)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            if (target == null)
                return null;
            design = new GroundDesignBlueprint { UniqueID = design.UniqueID, Species = design.Species, Components = parts, Fittings = design.Fittings, CustomHull = design.CustomHull };
        }
        var exact = sampler.ModelOf(target);
        var model = exact ?? DesignModel3D.From(target.Scene);
        return new GroundDesignPreview(target, model, PlatesOf(model, target, design, data, exact != null), GearOf(design, target, data), exact != null, problem)
        {
            Weapon = target.IsPerson ? design.GearIn(data).FirstOrDefault(p => p.Kind == GroundComponentKind.Gun)?.UniqueID ?? "" : "",
        };
    }

    /// <summary>The weapon that a soldier holds, by its id; empty for none, and for a vehicle, whose weapons are among the parts of its scene.</summary>
    public string Weapon { get; private init; } = "";

    /// <summary>What each plate is. The layers behind an outer plate are those that a line straight in from its middle goes through.</summary>
    static List<GroundPlateInfo> PlatesOf(ReplayModel3D model, GroundTarget target, GroundDesignBlueprint design, ModDataStore data, bool exact)
    {
        var body = target.IsPerson ? GroundSceneBuilder.BodyPlanOf(design.Species, data) : null;
        var corners = model.Plates.Select(p => (A: model.Vertices[p.A], B: model.Vertices[p.B], C: model.Vertices[p.C])).ToList();
        // An engine's name for a plate has that of its face in it.
        var open = design.PartsIn(data).Select(c => c.Hull).OfType<GroundHullBlueprint>().SelectMany(h => h.Blocks).Where(b => b.Open).Select(b => b.Name + " ").ToList();
        // No armour is this thick, and the other side of a body is further away.
        double deep = 0.45 * Math.Min(target.Scene.Hull!.Stations.Max(s => s.HalfWidthM), target.Scene.Hull.Stations.Max(s => s.HalfHeightM));
        return model.Plates.Select((plate, i) =>
        {
            var middle = (corners[i].A + corners[i].B + corners[i].C) * (1.0 / 3);
            string place = PlaceOf(plate.Zone, middle.X, body);
            bool isOpen = open.Any(plate.Name.Contains);
            if (!exact || plate.Bulkhead)
                return new GroundPlateInfo(place, Array.Empty<string>(), 0, isOpen);
            var through = model.Plates.Select((p, k) => (Plate: p, Depth: k == i ? 0 : p.Bulkhead || p.Layer <= plate.Layer || p.Normal.Dot(plate.Normal) < 0.95 ? -1 : DepthAt(corners[k], p.Normal, middle, plate.Normal)))
                .Where(p => p.Depth >= 0 && p.Depth <= deep).GroupBy(p => p.Plate.Layer).Select(g => g.MinBy(p => p.Depth)).OrderBy(p => p.Plate.Layer).Select(p => p.Plate).ToList();
            return new GroundPlateInfo(place, through.Select(p => $"{p.ThicknessMm:0.#} mm {MaterialName(p.MaterialKey)}").ToList(), through.Sum(p => p.RhaMm), isOpen);
        }).ToList();
    }

    /// <summary>How far in along -<paramref name="normal"/> from <paramref name="from"/> a triangle is, or -1 where the line misses it.</summary>
    static double DepthAt((Vec3d A, Vec3d B, Vec3d C) t, Vec3d facing, Vec3d from, Vec3d normal)
    {
        double depth = (from - t.A).Dot(facing) / normal.Dot(facing);
        var at = from - normal * depth;
        // A hair outside still counts: the layers of one facet have their corners a little nearer together.
        bool Inside(Vec3d a, Vec3d b) => Cross(b - a, at - a).Dot(facing) >= -1e-6;
        return depth >= 0 && Inside(t.A, t.B) && Inside(t.B, t.C) && Inside(t.C, t.A) || depth >= 0 && Inside(t.B, t.A) && Inside(t.C, t.B) && Inside(t.A, t.C) ? depth : -1;
    }

    static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    static string PlaceOf(string zoneName, double x, BodyPlanBlueprint? body)
    {
        if (!Enum.TryParse(zoneName, out HullZone zone))
            return zoneName;
        if (body == null)
            return zone switch { HullZone.Bow => "Front", HullZone.Stern => "Rear", HullZone.Dorsal => "Roof", HullZone.Ventral => "Belly", _ => "Side" };
        // Armour stands off the body a little, over the head too.
        x = Math.Clamp(x, body.Stations[0].XM, body.Stations[^1].XM);
        string side = zone switch { HullZone.Dorsal => "front", HullZone.Ventral => "back", HullZone.Broadside => "side", _ => "" };
        string? place = body.Areas.SelectMany(a => a.Stretches).FirstOrDefault(s => x >= s.FromM && x <= s.ToM && s.Zones.Contains(zone))?.Name;
        return place == null ? side : side == "" ? place : $"{place}, {side}";
    }

    public static string MaterialName(string key) => MaterialKeys.Parse(key).Id.Replace('-', ' ');

    /// <summary>
    /// The barrels of a vehicle's guns, forward from where each gun was placed, its wheels and tracks where they show, and what a soldier holds: the weapon at the right shoulder and
    /// the ammunition at the belt, and equipment on the chest or the back. Their sizes are guesses from calibre and weight.
    /// </summary>
    static List<ReplayModule3D> GearOf(GroundDesignBlueprint design, GroundTarget target, ModDataStore data)
    {
        var parts = design.GearIn(data).ToList();
        var gear = new List<ReplayModule3D>();
        void Add(string id, string name, string category, params ZoneSolid3D[] solids)
        {
            // Every solid here lies along X, Y or Z.
            Vec3d Half(ZoneSolid3D s) => s.AxisM.X != 0 ? new Vec3d(s.LengthM, s.WidthM, s.HeightM) * 0.5 : s.AxisM.Y != 0 ? new Vec3d(s.WidthM, s.LengthM, s.HeightM) * 0.5 : new Vec3d(Math.Max(s.WidthM, s.HeightM), Math.Max(s.WidthM, s.HeightM), s.LengthM) * 0.5;
            var (low, high) = (solids.Select(s => s.CenterM - Half(s)).ToList(), solids.Select(s => s.CenterM + Half(s)).ToList());
            gear.Add(new ReplayModule3D("gear." + id, name, category, new Vec3d(low.Min(p => p.X), low.Min(p => p.Y), low.Min(p => p.Z)), new Vec3d(high.Max(p => p.X), high.Max(p => p.Y), high.Max(p => p.Z)), 1)
            {
                Solids = solids.Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList(),
            });
        }
        static ZoneSolid3D Solid(SolidForm form, Vec3d centre, Vec3d axis, double length, double width, double height) => new(form, centre, axis, length, width, height, length * width * height);

        if (!target.IsPerson)
        {
            Vec3d forward = new(1, 0, 0), across = new(0, 1, 0);
            double floor = target.Scene.Hull!.Faces is { } faces ? faces.SelectMany(f => f.CornersM).Min(c => c.Z) : -target.Scene.Hull.Stations.Max(s => s.HalfHeightM);
            foreach (var slot in target.Scene.Modules!)
            {
                var part = parts.First(p => p.UniqueID == slot.DesignId);
                var volume = target.Scene.Geometry3D!.Modules.First(m => m.SlotId == slot.SlotId);
                if (part.Kind == GroundComponentKind.RunningGear)
                {
                    // Wheels a little out of the sides, down to the ground: a row under a long track with its belt round them, two on an axle.
                    var (at, half) = (volume.CenterM, volume.HalfExtentsM);
                    if (part.Wheels > 0)
                    {
                        Wheels(slot.SlotId, part, at, half);
                        continue;
                    }
                    double ground = floor - 0.15, radius = Math.Min(half.X, (at.Z + half.Z - ground) / 2), axle = ground + radius;
                    bool axleOnly = Math.Abs(at.Y) < 1e-6;
                    double side = axleOnly ? target.Scene.Hull.Stations.Max(s => s.HalfWidthM) : Math.Abs(at.Y) + half.Y, outside = axleOnly ? side : target.Scene.Hull.Stations.Max(s => s.HalfWidthM) + 0.05;
                    foreach (int left in axleOnly ? new[] { 1, -1 } : new[] { Math.Sign(at.Y) })
                    {
                        var solids = new List<ZoneSolid3D>();
                        double from = at.X - half.X + radius, to = at.X + half.X - radius, wide = axleOnly ? 0.3 : outside - Math.Abs(at.Y) + half.Y, y = left * (outside - wide / 2);
                        int wheels = 1 + (int)((to - from) / (2 * radius));
                        for (int i = 0; i < wheels; i++)
                            solids.Add(Solid(SolidForm.Cylinder, new Vec3d(wheels == 1 ? at.X : from + (to - from) * i / (wheels - 1), y, axle), across, wide, 2 * radius, 2 * radius));
                        if (wheels > 1)
                            foreach (double z in new[] { ground, ground + 2 * radius })
                                solids.Add(Solid(SolidForm.Column, new Vec3d(at.X, y, z), forward, to - from, wide, 0.06));
                        Add($"{slot.SlotId}.{left}", part.Name, "Other", solids.ToArray());
                    }
                    continue;
                }
                if (part is not { Kind: GroundComponentKind.Gun } gun || !data.GroundRounds.TryGetValue(gun.Round, out var round))
                    continue;
                // Bombs and missiles hang under an aircraft: there is no barrel.
                if ((gun.Indirect || gun.Profiles.Count > 0 || gun.AirHitChance > 0) && parts.Any(p => p.Kind == GroundComponentKind.Lift))
                    continue;
                // Forty calibres long, a gun that lobs its shells shorter, and always some way out of the hull.
                double calibre = round.CalibreMm / 1000, breech = volume.CenterM.X + volume.HalfExtentsM.X;
                double length = Math.Max((gun.Indirect ? 25 : 40) * calibre, target.Scene.Hull!.Stations[^1].XM + 15 * calibre - breech);
                Add(slot.SlotId, gun.Name + ", barrel", "Other",Solid(SolidForm.Cylinder, new Vec3d(breech + length / 2, volume.CenterM.Y, volume.CenterM.Z), forward, length, 1.7 * calibre, 1.7 * calibre));
            }
            return gear;

            // As many as the part says. A track has them on the ground, a sprocket in front and an idler behind them higher up, and its belt over and under them.
            void Wheels(string slot, GroundComponentBlueprint part, Vec3d at, Vec3d half)
            {
                double ground = floor - 0.15, body = target.Scene.Hull!.Stations.Max(s => s.HalfWidthM), radius = part.WheelM / 2;
                bool axle = GroundHullLayout.IsAxle(part), track = part.Wheels > 1;
                double wide = axle ? part.WheelWideM : 2 * half.Y;
                foreach (int left in axle ? new[] { 1, -1 } : new[] { Math.Sign(at.Y) })
                {
                    // Out of the side far enough to be seen.
                    double y = left * (Math.Max(body, axle ? 0 : Math.Abs(at.Y) + half.Y) + (track ? 0.05 : 0.6 * wide) - wide / 2);
                    if (!track)
                    {
                        Add($"{slot}.{left}", part.Name, "Other", Solid(SolidForm.Cylinder, new Vec3d(at.X, y, ground + radius), across, wide, 2 * radius, 2 * radius));
                        continue;
                    }
                    double end = 0.8 * radius, top = Math.Max(at.Z + half.Z, ground + 2 * radius + 0.1), reach = half.X - 2 * end - 0.05;
                    var solids = Enumerable.Range(0, part.Wheels).Select(i => Solid(SolidForm.Cylinder, new Vec3d(at.X + reach * (1 - 2.0 * i / (part.Wheels - 1)), y, ground + radius), across, wide, 2 * radius, 2 * radius)).ToList();
                    foreach (double x in new[] { half.X - end, end - half.X })
                        solids.Add(Solid(SolidForm.Cylinder, new Vec3d(at.X + x, y, top - end), across, wide, 2 * end, 2 * end));
                    solids.Add(Solid(SolidForm.Column, new Vec3d(at.X, y, ground), forward, 2 * reach, wide, 0.06));
                    solids.Add(Solid(SolidForm.Column, new Vec3d(at.X, y, top), forward, 2 * (half.X - end), wide, 0.06));
                    Add($"{slot}.{left}", $"{part.Name}: {part.Wheels} road wheels", "Other", solids.ToArray());
                }
            }
        }

        var ahead = new Vec3d(0, 0, 1);
        double tall = target.Scene.Hull!.LengthM;
        // Heavy equipment stacked down the back can reach past the hull's stations: then take the nearest station, not none.
        double Out(double x, Func<HullStation, double> half)
        {
            var stations = target.Scene.Hull.Stations;
            var near = stations.Where(s => Math.Abs(s.XM - x) < 0.15 * tall).ToList();
            return near.Count > 0 ? near.Max(half) : stations.MinBy(s => Math.Abs(s.XM - x)) is { } nearest ? half(nearest) : 0;
        }
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Gun) is { } weapon)
        {
            double length = 0.6 * Math.Cbrt(weapon.MassKg), thick = 0.045 * Math.Cbrt(weapon.MassKg);
            double x = 0.76 * tall, side = -0.5 * Out(x, s => s.HalfWidthM), front = Out(x, s => s.HalfHeightM);
            Add("weapon", weapon.Name, "Other",Solid(SolidForm.Column, new Vec3d(x, side, front + length * 0.3), ahead, length * 0.6, thick, thick * 1.8),
                Solid(SolidForm.Cylinder, new Vec3d(x + thick * 0.4, side, front + length * 0.8), ahead, length * 0.4, thick * 0.5, thick * 0.5));
        }
        double carried = parts.Where(p => p.Kind == GroundComponentKind.Ammunition).Sum(p => p.MassKg);
        if (carried > 0)
        {
            double size = 0.1 * Math.Cbrt(carried), x = 0.53 * tall;
            Add("ammunition", "Ammunition", "Cargo",Solid(SolidForm.Column, new Vec3d(x, 0, Out(x, s => s.HalfHeightM) + size * 0.25), new Vec3d(1, 0, 0), size, 2 * size, size * 0.5));
        }
        // What is light hangs on the chest, the rest is a pack on the back, one over the other.
        double top = 0.8 * tall;
        foreach (var (item, i) in parts.Where(GroundDesigner.IsEquipment).Select((item, i) => (item, i)))
        {
            double size = 0.13 * Math.Cbrt(item.MassKg), x = item.MassKg < 3 ? 0.7 * tall : top - size;
            double z = item.MassKg < 3 ? Out(x, s => s.HalfHeightM) + size * 0.25 : -Out(x, s => s.HalfHeightM) - size * 0.4;
            Add($"equipment.{i}", item.Name, "Cargo", Solid(SolidForm.Column, new Vec3d(x, 0, z), new Vec3d(1, 0, 0), 1.4 * size, 1.2 * size, item.MassKg < 3 ? size * 0.5 : size * 0.8));
            if (item.MassKg >= 3)
                top -= 1.45 * size;
        }
        return gear;
    }
}

/// <summary>One shot of the unit designer's test fire, to look at.</summary>
/// <param name="Results">What every shot from that side did, in the order of their numbers.</param>
/// <param name="Words">What this one did.</param>
public sealed record GroundTestShot(GroundDesignPreview Target, DuelReplay Shot, int Number, IReadOnlyList<GroundCondition> Results, string Words, bool Coarse);
