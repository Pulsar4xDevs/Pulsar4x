using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// A vehicle's hull made from the inside out: the parts are arranged (<see cref="GroundHullLayout"/>), the player's own places come first, and the
/// armour is wrapped round where they are (<see cref="GroundHullWrap"/>). What comes out is a component of kind Hull like those of the game data,
/// so scenes, duel tables, battles and prices need to know nothing else about it.
/// </summary>
internal static class GroundCustomHull
{
    /// <summary>The id of every such hull component. It is in no list of the game data.</summary>
    public const string HullId = "custom-hull";

    /// <summary>Places are kept to the millimetre, so two parts that stand against each other may be this far into one another.</summary>
    public const double SlackM = 0.0015;

    /// <summary>The room that a part takes.</summary>
    public readonly record struct Box(Vec3d Low, Vec3d High)
    {
        public static Box At(Vec3d centre, GroundComponentBlueprint part)
        {
            var half = new Vec3d(part.SizeM[0], part.SizeM[1], part.SizeM[2]) * 0.5;
            return new Box(centre - half, centre + half);
        }

        public bool Overlaps(Box o) => Math.Min(High.X, o.High.X) - Math.Max(Low.X, o.Low.X) > SlackM && Math.Min(High.Y, o.High.Y) - Math.Max(Low.Y, o.Low.Y) > SlackM
            && Math.Min(High.Z, o.High.Z) - Math.Max(Low.Z, o.Low.Z) > SlackM;
    }

    /// <summary>What goes inside the hull, in the design's order; the rest is fixed to the outside or is for soldiers.</summary>
    static List<GroundComponentBlueprint> Inside(IEnumerable<GroundComponentBlueprint> parts)
        => parts.Where(p => p.Kind != GroundComponentKind.Hull && !p.Outside && p.SizeM.All(m => m > 0)).ToList();

    /// <summary>Which of its kind each part is, from 1.</summary>
    internal static List<int> Numbers(IReadOnlyList<GroundComponentBlueprint> parts)
    {
        var count = new Dictionary<string, int>();
        return parts.Select(p => count[p.UniqueID] = count.GetValueOrDefault(p.UniqueID) + 1).ToList();
    }

    /// <summary>Arranges the parts and wraps the hull round them. Null when there is nothing to go inside.</summary>
    /// <param name="components">Those of the design, in its order.</param>
    public static GroundCustomHullBlueprint? Make(GroundCustomHullSpec wanted, IEnumerable<GroundComponentBlueprint> components, ModDataStore data)
    {
        var parts = Inside(components);
        if (parts.Count == 0)
            return null;
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull;
        var spec = Within(wanted, rules, data);
        var numbers = Numbers(parts);
        var put = new Dictionary<(string, int), Vec3d>();
        foreach (var place in spec.Places)
            put[(place.Component, place.Number)] = new Vec3d(place.XM, place.YM, place.ZM);
        var mount = GroundGunMounts.Of(spec, parts, rules);
        bool casemate = mount != null && GroundGunMounts.IsCasemate(mount, rules);
        var onMount = mount == null ? null : GroundGunMounts.PartsOn(mount, parts);
        var wantedAt = parts.Select((p, i) => put.TryGetValue((p.UniqueID, numbers[i]), out var at) ? at : (Vec3d?)null).ToList();
        var centres = GroundHullLayout.Arrange(parts, spec, casemate ? null : onMount, wantedAt);
        if (mount is { Crew: null } && GroundGunMounts.AnotherDrives(parts, centres, wantedAt, onMount!))
            centres = GroundHullLayout.Arrange(parts, spec, casemate ? null : onMount, wantedAt);

        int head = GroundHullLayout.HeadOf(parts);
        var blocks = GroundHullWrap.Round(parts, centres, spec, onMount, casemate, head);
        var armoured = blocks.ToList();
        if (head >= 0)
        {
            (centres[head], var ahead) = GroundHullWrap.Head(parts, head, wantedAt[head], blocks);
            blocks.Add(ahead);
        }
        var levels = blocks.SelectMany(b => b.Levels).ToList();
        double Middle(double low, double high) => Math.Round((low + high) / 2, 3);
        double[] middle =
        {
            Middle(levels.Min(l => l.RearM), levels.Max(l => l.FrontM)), Middle(blocks.Min(b => b.CentreYM - b.Levels.Max(l => l.HalfWidthM)), blocks.Max(b => b.CentreYM + b.Levels.Max(l => l.HalfWidthM))),
            Middle(levels.Min(l => l.ZM), levels.Max(l => l.ZM)),
        };
        foreach (var block in blocks)
        {
            block.CentreYM = Math.Round(block.CentreYM - middle[1], 4);
            foreach (var level in block.Levels)
                (level.ZM, level.RearM, level.FrontM) = (Math.Round(level.ZM - middle[2], 4), Math.Round(level.RearM - middle[0], 4), Math.Round(level.FrontM - middle[0], 4));
        }

        // The sheet round the head of a harvester counts in its own weight.
        var faces = GroundHullShape.Faces(armoured);
        double density = data.ParticleMaterials[spec.Material].Density;
        double surface = faces.Sum(AreaM2), plates = faces.Sum(f => AreaM2(f) * PlateMm(spec, f.Zone) / 1000 * density);
        bool flies = parts.Any(p => p.Lift != GroundLiftKind.None);
        double frame = surface * (flies ? rules.AircraftFrameKgPerM2 : rules.FrameKgPerM2);
        double mountKg = mount == null ? 0 : GroundGunMounts.WeightKg(mount, parts, rules);
        return new GroundCustomHullBlueprint
        {
            Asked = spec, Spec = spec with { Places = parts.Select((p, i) => new GroundPartPlace(p.UniqueID, numbers[i], centres[i].X, centres[i].Y, centres[i].Z)).ToList(),
                Mounts = mount == null ? spec.Mounts : new[] { mount with { Crew = onMount!.Order().Where(i => parts[i].Kind == GroundComponentKind.Crew).Select(i => new GroundMountCrew(parts[i].UniqueID, numbers[i])).ToList() } } },
            MiddleM = middle, PlatesKg = plates, MountKg = mountKg, SurfaceM2 = surface,
            InsideM3 = armoured.Sum(VolumeM3) - plates / density,
            Hull = new GroundComponentBlueprint
            {
                UniqueID = HullId, Name = "Hull", Kind = GroundComponentKind.Hull, MassKg = Math.Round(plates + frame + mountKg),
                // Engines with a limit of their own bring it along.
                HaulsKg = parts.Where(p => p.Kind == GroundComponentKind.Engine && p.HaulsKg <= 0).Sum(PowerKw) * rules.HaulsKgPerKw,
                Hull = new GroundHullBlueprint
                {
                    Blocks = blocks,
                    Layers = Enum.GetValues<HullZone>().Select(z => new GroundLayerBlueprint { Zones = { z }, Material = spec.Material, ThicknessMm = PlateMm(spec, z) }).ToList(),
                },
            },
        };
    }

    /// <summary>
    /// Wraps the hulls of the vehicles in the game data, which say only what their hulls are to be like. Again after each mod, since any may
    /// have changed a part. A design with a chassis among its components keeps that.
    /// </summary>
    internal static void MakeStock(ModDataStore data)
    {
        if (!data.GroundCombatRules.ContainsKey(CoreIds.GroundCombatRules))
            return;
        GroundFittings.Forget();
        foreach (var design in data.GroundDesigns.Values.Where(d => d.OwnerFactionId == null))
        {
            if (design.Components.Any(c => data.GroundComponents.GetValueOrDefault(c)?.Kind == GroundComponentKind.Hull))
                continue;
            if (design.Fittings == null)
                (design.Fittings, design.Components) = (new(), GroundFittings.Renewed(design.Components, data));
            if (design.Species != "")
                continue;
            // As the designer has them, so that a copy there is the same.
            design.Components = GroundDesigner.Ordered("", design.Components, data);
            design.CustomHull = Make(design.CustomHull?.Asked ?? design.CustomHull?.Spec ?? new(), design.GearIn(data), data);
        }
    }

    /// <summary>What an engine delivers, by the template it was made from; 0 when the data do not say.</summary>
    public static double PowerKw(GroundComponentBlueprint engine) => engine.TemplateValues.GetValueOrDefault("PowerKw");

    static double PlateMm(GroundCustomHullSpec spec, HullZone zone) => zone switch
    {
        HullZone.Bow => spec.FrontMm, HullZone.Broadside => spec.SidesMm, HullZone.Stern => spec.RearMm, HullZone.Dorsal => spec.RoofMm, _ => spec.BellyMm,
    };

    /// <summary>What was asked for, within the rules: a client may ask for anything.</summary>
    static GroundCustomHullSpec Within(GroundCustomHullSpec s, GroundCustomHullRulesBlueprint rules, ModDataStore data)
    {
        double In(double value, double least, double most) => double.IsFinite(value) ? Math.Clamp(value, least, most) : least;
        double Plate(double mm) => Math.Round(In(mm, rules.LeastPlateMm, rules.MostPlateMm), 1);
        double Place(double m) => Math.Round(In(m, -rules.MostReachM, rules.MostReachM), 3);
        return s with
        {
            Material = rules.Materials.Contains(s.Material) && data.ParticleMaterials.ContainsKey(s.Material) ? s.Material : rules.Materials.First(data.ParticleMaterials.ContainsKey),
            FrontMm = Plate(s.FrontMm), SidesMm = Plate(s.SidesMm), RearMm = Plate(s.RearMm), RoofMm = Plate(s.RoofMm), BellyMm = Plate(s.BellyMm),
            FrontSlopeDeg = In(s.FrontSlopeDeg, 0, rules.MostSlopeDeg), ClearanceM = Math.Round(In(s.ClearanceM, 0, rules.MostClearanceM), 3),
            // One is all that a vehicle can have so far.
            Mounts = s.Mounts?.Take(1).Select(m => m with { ArcDeg = Math.Round(In(m.ArcDeg, rules.LeastArcDeg, 360)), Crew = m.Crew?.Distinct().ToList() }).ToList(),
            Places = s.Places.Select(p => p with { XM = Place(p.XM), YM = Place(p.YM), ZM = Place(p.ZM) }).ToList(),
        };
    }

    /// <summary>The parts of a design where they are in its scene. Some may be missing, as in the picture of an unfinished design.</summary>
    /// <exception cref="ArgumentException">One has no place in this hull.</exception>
    public static List<PlacedComponent> Placed(GroundCustomHullBlueprint hull, IReadOnlyList<GroundComponentBlueprint> inside)
    {
        var numbers = Numbers(inside);
        var middle = new Vec3d(hull.MiddleM[0], hull.MiddleM[1], hull.MiddleM[2]);
        return inside.Select((part, i) => hull.Spec.Places.FirstOrDefault(p => p.Component == part.UniqueID && p.Number == numbers[i]) is { } at
            ? new PlacedComponent($"{part.UniqueID}.{numbers[i]}", part, HullId, new Vec3d(at.XM, at.YM, at.ZM) - middle)
            : throw new ArgumentException($"{part.Name} has no place in the hull")).ToList();
    }

    /// <summary>For the designer: where the parts are, which of them the player put there, and which are in the way of another.</summary>
    public static GroundCustomHullView ViewOf(GroundCustomHullBlueprint hull, GroundCustomHullSpec asked, IEnumerable<GroundComponentBlueprint> components)
    {
        var placed = Placed(hull, Inside(components));
        var overlapping = Overlapping(placed).SelectMany(o => new[] { o.A, o.B }).ToHashSet();
        var put = asked.Places.Select(p => (p.Component, p.Number)).ToHashSet();
        var levels = hull.Hull.Hull!.Blocks.SelectMany(b => b.Levels).ToList();
        return new GroundCustomHullView(placed.Select((p, i) => new GroundPlacedPartView(p.SlotId, p.Component.Name, hull.Spec.Places[i], p.Component.SizeM, put.Contains((p.Component.UniqueID, hull.Spec.Places[i].Number)), overlapping.Contains(p))
                { IsCrew = p.Component.Kind == GroundComponentKind.Crew, Set = GroundHullLayout.IsTrack(p.Component) ? (hull.Spec.Places[i].Number + 1) / 2 : 0 }).ToList(),
            levels.Max(l => l.FrontM) - levels.Min(l => l.RearM),
            hull.Hull.Hull.Blocks.Max(b => b.CentreYM + b.Levels.Max(l => l.HalfWidthM)) - hull.Hull.Hull.Blocks.Min(b => b.CentreYM - b.Levels.Max(l => l.HalfWidthM)),
            levels.Max(l => l.ZM) - levels.Min(l => l.ZM), hull.Hull.MassKg);
    }

    /// <summary>The gun mount as it was built, or null when there is none.</summary>
    public static GroundMountView? MountOf(GroundCustomHullBlueprint hull, IEnumerable<GroundComponentBlueprint> components, GroundCustomHullRulesBlueprint rules)
    {
        var parts = Inside(components);
        if (GroundGunMounts.Of(hull.Spec, parts, rules) is not { } mount)
            return null;
        var numbers = Numbers(parts);
        string SlotOf(int i) => $"{parts[i].UniqueID}.{numbers[i]}";
        int gun = Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == GroundComponentKind.Gun).OrderBy(i => parts[i].Secondary).First();
        return new(mount.ArcDeg, GroundGunMounts.IsCasemate(mount, rules), SlotOf(gun), GroundGunMounts.PartsOn(mount, parts).Order().Select(SlotOf).ToList(), hull.MountKg, rules.CasemateArcDeg, rules.LeastArcDeg);
    }

    static IEnumerable<(PlacedComponent A, PlacedComponent B)> Overlapping(IReadOnlyList<PlacedComponent> placed)
    {
        var boxes = placed.Select(p => Box.At(p.CentreM, p.Component)).ToList();
        for (int i = 0; i < boxes.Count; i++)
            for (int k = i + 1; k < boxes.Count; k++)
                if (boxes[i].Overlaps(boxes[k]))
                    yield return (placed[i], placed[k]);
    }

    /// <summary>Why the hull cannot be built as its parts are, or null.</summary>
    public static string? Problem(GroundCustomHullBlueprint hull, IEnumerable<GroundComponentBlueprint> components)
    {
        var placed = Placed(hull, Inside(components));
        if (Overlapping(placed).ToList() is { Count: > 0 } pairs)
            return $"{NameOf(pairs[0].A)} and {NameOf(pairs[0].B)} are in the same place" + (pairs.Count > 1 ? $", and {pairs.Count - 1} more pairs of parts" : "") + ". Move one of them.";
        return placed.FirstOrDefault(p => !Holds(hull.Hull.Hull!.Blocks, Box.At(p.CentreM, p.Component))) is { } outside ? $"{NameOf(outside)} sticks out of the armour." : null;

        string NameOf(PlacedComponent p)
        {
            int count = placed.Count(o => o.Component.UniqueID == p.Component.UniqueID), number = int.Parse(p.SlotId[(p.SlotId.LastIndexOf('.') + 1)..]);
            return GroundHullLayout.IsTrack(p.Component) ? p.Component.Name + (count > 2 ? $", set {(number + 1) / 2}" : "") : count > 1 ? $"{p.Component.Name} {number}" : p.Component.Name;
        }
    }

    /// <summary>Whether a box is inside the blocks: all eight corners are, each in any of them.</summary>
    static bool Holds(List<GroundBlockBlueprint> blocks, Box box)
        => new[] { box.Low.X, box.High.X }.All(x => new[] { box.Low.Y, box.High.Y }.All(y => new[] { box.Low.Z, box.High.Z }.All(z => blocks.Any(b => Holds(b, x, y, z)))));

    static bool Holds(GroundBlockBlueprint block, double x, double y, double z)
    {
        for (int i = 1; i < block.Levels.Count; i++)
        {
            var (a, b) = (block.Levels[i - 1], block.Levels[i]);
            double t = (z - a.ZM) / (b.ZM - a.ZM);
            if (t is > -1e-6 and < 1 + 1e-6 && x > a.RearM + t * (b.RearM - a.RearM) - 1e-6 && x < a.FrontM + t * (b.FrontM - a.FrontM) + 1e-6
                && Math.Abs(y - block.CentreYM) < a.HalfWidthM + t * (b.HalfWidthM - a.HalfWidthM) + 1e-6)
                return true;
        }
        return false;
    }

    /// <summary>Of a flat face.</summary>
    public static double AreaM2(HullFace face)
    {
        var sum = Vec3d.Zero;
        for (int i = 2; i < face.CornersM.Count; i++)
        {
            Vec3d u = face.CornersM[i - 1] - face.CornersM[0], v = face.CornersM[i] - face.CornersM[0];
            sum += new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        }
        return Math.Sqrt(sum.Dot(sum)) / 2;
    }

    static double VolumeM3(GroundBlockBlueprint block) => Enumerable.Range(1, block.Levels.Count - 1).Sum(i =>
    {
        var (a, b) = (block.Levels[i - 1], block.Levels[i]);
        double la = a.FrontM - a.RearM, lb = b.FrontM - b.RearM, wa = 2 * a.HalfWidthM, wb = 2 * b.HalfWidthM;
        return (b.ZM - a.ZM) * (la * wa + (la + lb) * (wa + wb) + lb * wb) / 6;
    });

    internal static IEnumerable<GroundComponentBlueprint> WithHullOf(this IEnumerable<GroundComponentBlueprint> parts, GroundDesignBlueprint design)
        => design.CustomHull is { } own ? parts.Append(own.Hull) : parts;
}
