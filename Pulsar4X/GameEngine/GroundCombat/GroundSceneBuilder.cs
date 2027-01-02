using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.GroundCombat;

/// <summary>A soldier, vehicle or emplacement as something to shoot at.</summary>
/// <param name="Scene">The 3D scene, for an engine with <see cref="DamageCaps.GroundTargets"/>.</param>
/// <param name="SimpleScene">The flat scene for the Simple engine: a level cut through a standing person's torso, or a vehicle's plan.</param>
/// <param name="Roles">What each part (scene slot) does.</param>
/// <param name="IsPerson">A person lies along X in <paramref name="Scene"/>, chest up; a vehicle stands with its front at +X.</param>
public sealed record GroundTarget(string DesignId, ShipScene Scene, ShipScene SimpleScene, IReadOnlyDictionary<string, GroundPartRole> Roles, bool IsPerson);

/// <summary>
/// Builds the damage scenes of a ground design (<see cref="GroundDesignBlueprint"/>) from its selected components: a person from the
/// species' body plan with the worn armour over the skin or in power armour (<see cref="GroundPowerArmour"/>), a vehicle from its hull with the other components placed in it
/// (<see cref="GroundPlacer"/>, or <see cref="GroundCustomHull"/> for one whose hull was wrapped round them). A person's weapon and ammunition are not in the scene: an arm lost is the weapon lost.
/// </summary>
public static class GroundSceneBuilder
{
    /// <summary>Cell size suggested to a grid engine, metres.</summary>
    const double CellHintM = 0.02;

    sealed record Part(string SlotId, string DesignId, string Name, GroundPartRole Role, ModuleRole Module, BlockContents Contents, string Material,
        double MassKg, double HitPoints, SolidForm Form, Vec3d CentreM, Vec3d SizeM);

    /// <summary>The body plan of a species, or null: it cannot raise infantry.</summary>
    public static BodyPlanBlueprint? BodyPlanOf(string speciesId, ModDataStore data)
        => data.BodyPlans.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value).FirstOrDefault(b => b.Species.Contains(speciesId));

    /// <summary>The body plan of a design: that of its species, in power armour with the shell for its outline. Null for a vehicle.</summary>
    public static BodyPlanBlueprint? BodyOf(GroundDesignBlueprint design, ModDataStore data)
        => BodyPlanOf(design.Species, data) is not { } body ? null : design.PartsIn(data).ToList() is var parts && GroundPowerArmour.FrameOf(parts) != null ? GroundPowerArmour.BodyIn(parts, body) : body;

    /// <summary>The round the design's first gun is made for, or null when it has no gun.</summary>
    public static GroundRoundBlueprint? RoundOf(GroundDesignBlueprint design, ModDataStore data)
    {
        var gun = Components(design, data).FirstOrDefault(c => c.Kind == GroundComponentKind.Gun);
        return gun == null ? null : Round(gun.Round, gun.UniqueID, data);
    }

    /// <param name="user">What needs it, for the error when the data does not have it.</param>
    internal static GroundRoundBlueprint Round(string id, string user, ModDataStore data) => data.GroundRounds.TryGetValue(id, out var round) ? round
        : throw new ArgumentException($"{user} uses the round '{id}', which is not in the data");

    /// <exception cref="ArgumentException">The design cannot be built; the message says why.</exception>
    public static GroundTarget Build(GroundDesignBlueprint design, ModDataStore data)
    {
        var target = Unhashed(design, data);
        return target with { Scene = target.Scene with { SceneHash = Hash(target.Scene) }, SimpleScene = target.SimpleScene with { SceneHash = Hash(target.SimpleScene) } };
    }

    /// <summary>As <see cref="Build"/>, but the scenes have no hash, which takes longer than all the rest: to see whether a design can be built, and its shape.</summary>
    /// <exception cref="ArgumentException">The design cannot be built; the message says why.</exception>
    internal static GroundTarget Unhashed(GroundDesignBlueprint design, ModDataStore data)
    {
        try
        {
            return design.Species != "" ? Person(design, data) : Vehicle(design, data);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException($"Ground design {design.UniqueID}: {e.Message}", e);
        }
    }

    static List<GroundComponentBlueprint> Components(GroundDesignBlueprint design, ModDataStore data)
        => design.Components.FirstOrDefault(id => !data.GroundComponents.ContainsKey(id)) is { } unknown
            ? throw new ArgumentException($"the data has no ground component '{unknown}'") : design.PartsIn(data).ToList();

    static GroundTarget Person(GroundDesignBlueprint design, ModDataStore data)
    {
        var body = BodyOf(design, data)
            ?? throw new ArgumentException($"species '{design.Species}' has no body plan, so it cannot raise infantry");
        var worn = new List<GroundLayerBlueprint>();
        var components = Components(design, data);
        bool powered = GroundPowerArmour.FrameOf(components) != null;
        // The shell is on the outside of the frame, in whatever order they were picked.
        foreach (var c in components.OrderBy(c => c.Kind == GroundComponentKind.PoweredFrame))
        {
            if (c.Kind == GroundComponentKind.WornArmour || powered && c.Kind is GroundComponentKind.PoweredShell or GroundComponentKind.PoweredFrame)
                worn.AddRange(c.Layers);
            else if (!(powered && GroundPowerArmour.Takes(c)) && c.Kind is not (GroundComponentKind.Gun or GroundComponentKind.Ammunition or GroundComponentKind.Sensor or GroundComponentKind.Equipment))
                throw new ArgumentException($"a person cannot carry {c.Name} ({c.Kind})");
        }
        worn.Add(new GroundLayerBlueprint { Zones = Enum.GetValues<HullZone>().ToList(), Material = body.SkinMaterial, ThicknessMm = body.SkinMm });

        var parts = body.Parts.Select(p => new Part(p.Id, body.UniqueID, p.Id, p.Role, ModuleRole.Structure, BlockContents.Crew, p.Material, p.MassKg,
            p.HitPoints, p.Form, Vec(p.CentreM), Vec(p.SizeM))).ToList();
        if (powered)
            parts.AddRange(GroundPowerArmour.Machines(components, body).Select(m => new Part(m.SlotId, m.Part.UniqueID, m.Part.Name, GroundPartRole.Power, ModuleRole.Structure, BlockContents.Machinery,
                m.Part.Material, m.Share * m.Part.MassKg, m.Part.HitPoints, m.Form, m.CentreM, m.SizeM)));

        // The Simple engine's cut: level, through the standing person. Its +X is where the chest points, its Y the body's own.
        double cut = body.SimpleCutM;
        var at = Section(body.Stations, cut);
        var blocks = parts.Where(p => Math.Abs(p.CentreM.X - cut) <= p.SizeM.X / 2)
            .Select(p => Block(p, new Vec2d(p.CentreM.Z, p.CentreM.Y), p.SizeM.Z, p.SizeM.Y)).ToList();
        return Target(design, data, body.Stations, Stretches(body, worn), cut, parts, blocks, at.HalfHeight, at.HalfWidth, body.SimpleCutThicknessM,
            HullZone.Dorsal, HullZone.Ventral, isPerson: true);
    }

    /// <summary>
    /// What is worn from <paramref name="FromM"/> to <paramref name="ToM"/>, outermost first, each layer with just the zones it covers
    /// there. No heights: everywhere that is in no other stretch.
    /// </summary>
    sealed record Stretch(double? FromM, double? ToM, List<GroundLayerBlueprint> Layers);

    /// <summary>The body cut up wherever an area begins or ends that something is worn on. With nothing on an area alone it is in one piece.</summary>
    static List<Stretch> Stretches(BodyPlanBlueprint body, List<GroundLayerBlueprint> worn)
    {
        if (worn.FirstOrDefault(l => l.Area != "" && body.Areas.All(a => a.Id != l.Area)) is { } nowhere)
            throw new ArgumentException($"the body has no area '{nowhere.Area}' to wear {nowhere.Material} on");
        var stretches = new List<Stretch> { new(null, null, worn.Where(l => l.Area == "").ToList()) };
        var cuts = body.Areas.Where(a => worn.Any(l => l.Area == a.Id)).SelectMany(a => a.Stretches).SelectMany(s => new[] { s.FromM, s.ToM }).Distinct().Order().ToList();
        for (int i = 1; i < cuts.Count; i++)
        {
            double middle = (cuts[i - 1] + cuts[i]) / 2;
            var layers = worn.Select(l => (Worn: l, Zones: Enum.GetValues<HullZone>().Where(z => Covers(body, l, middle, z)).ToList())).Where(l => l.Zones.Count > 0).ToList();
            if (layers.Any(l => l.Worn.Area != ""))
                stretches.Add(new Stretch(cuts[i - 1], cuts[i], layers.Select(l => new GroundLayerBlueprint
                {
                    Zones = l.Zones, Material = l.Worn.Material, ThicknessMm = l.Worn.ThicknessMm, GapMm = l.Worn.GapMm,
                }).ToList()));
        }
        return stretches;
    }

    /// <summary>Whether something worn covers a side of the body at a height.</summary>
    public static bool Covers(BodyPlanBlueprint body, GroundLayerBlueprint worn, double heightM, HullZone zone) => worn.Area == "" ? worn.Zones.Contains(zone)
        : (worn.Zones.Count == 0 || worn.Zones.Contains(zone))
            && body.Areas.Where(a => a.Id == worn.Area).SelectMany(a => a.Stretches).Any(s => heightM >= s.FromM && heightM <= s.ToM && s.Zones.Contains(zone));

    static GroundTarget Vehicle(GroundDesignBlueprint design, ModDataStore data)
    {
        var components = Components(design, data);
        var hulls = components.Where(c => c.Kind == GroundComponentKind.Hull).ToList();
        if (hulls.Count != 1 || hulls[0].Hull is not { } hull)
            throw new ArgumentException($"a vehicle needs one hull and has {hulls.Count}");

        var inside = components.Where(c => c.Kind != GroundComponentKind.Hull && !c.Outside).ToList();
        bool inSets = inside.Count(GroundHullLayout.IsTrack) > 2;
        var parts = (design.CustomHull is { } own ? GroundCustomHull.Placed(own, inside) : GroundPlacer.Place(hull, inside)).Select(p =>
        {
            var c = p.Component;
            var (role, module, contents) = c.Kind switch
            {
                GroundComponentKind.Engine => (GroundPartRole.Mobility, ModuleRole.Engine, BlockContents.Machinery),
                GroundComponentKind.PowerSupply => (GroundPartRole.Mobility, ModuleRole.Engine, BlockContents.Machinery),
                GroundComponentKind.FuelTank => (GroundPartRole.Fuel, ModuleRole.FuelTank, BlockContents.Fuel),
                GroundComponentKind.RunningGear when inSets && GroundHullLayout.IsTrack(c) => (GroundPartRole.Track, ModuleRole.Structure, BlockContents.Structure),
                GroundComponentKind.RunningGear or GroundComponentKind.Lift => (GroundPartRole.Mobility, ModuleRole.Structure, BlockContents.Structure),
                GroundComponentKind.Gun => (c.Secondary ? GroundPartRole.Minor : GroundPartRole.Weapon, ModuleRole.Weapon, BlockContents.Machinery),
                GroundComponentKind.Ammunition when c.Secondary => (GroundPartRole.Minor, ModuleRole.Cargo, BlockContents.Cargo),
                GroundComponentKind.Equipment when c.RationsKg > 0 => (GroundPartRole.Minor, ModuleRole.Cargo, BlockContents.Cargo),
                GroundComponentKind.Equipment when c.HarvestKgPerDay > 0 => (GroundPartRole.Harvester, ModuleRole.Structure, BlockContents.Machinery),
                GroundComponentKind.Equipment when c.ProcessKgPerDay > 0 => (GroundPartRole.Processor, ModuleRole.Structure, BlockContents.Machinery),
                GroundComponentKind.Equipment when c.SupplyPoints <= 0 => (GroundPartRole.Minor, ModuleRole.Sensor, BlockContents.Machinery),
                // Supplies are mostly ammunition, and go off like it.
                GroundComponentKind.Ammunition or GroundComponentKind.Equipment => (GroundPartRole.Ammunition, ModuleRole.Magazine, BlockContents.Explosive),
                // A beast is dead without them, as a vehicle is without its crew.
                GroundComponentKind.Nerve => (GroundPartRole.Crew, ModuleRole.Crew, BlockContents.Structure),
                GroundComponentKind.Crew => (GroundPartRole.Crew, ModuleRole.Crew, BlockContents.Crew),
                GroundComponentKind.Cargo => (GroundPartRole.Minor, ModuleRole.Cargo, BlockContents.Cargo),
                GroundComponentKind.Sensor => (GroundPartRole.Minor, ModuleRole.Sensor, BlockContents.Machinery),
                _ => throw new ArgumentException($"a vehicle cannot carry {c.Name} ({c.Kind})"),
            };
            return new Part(p.SlotId, c.UniqueID, c.Name, role, module, contents, c.Material, c.MassKg, c.HitPoints, SolidForm.Cuboid, p.CentreM, Vec(c.SizeM));
        }).ToList();

        var blocks = parts.Select(p => Block(p, new Vec2d(p.CentreM.X, p.CentreM.Y), p.SizeM.X, p.SizeM.Y)).ToList();
        var stations = hull.Blocks.Count > 0 ? GroundHullShape.Outline(hull.Blocks) : hull.Stations;
        double halfLength = stations.Max(s => Math.Abs(s.XM)), halfWidth = stations.Max(s => s.HalfWidthM);
        var stretches = new List<Stretch> { new(null, null, hull.Layers) };
        var (rear, front) = (-halfLength, halfLength);
        // Nothing else is beside the head of a harvester, so that stretch of the hull has the sheet round it and no armour.
        if (hull.Blocks.FirstOrDefault(b => b.Name == GroundHullWrap.HeadBlock) is { } head)
        {
            const double gap = GroundHullWrap.HeadGapM / 2;
            stretches.Add(new(head.Levels[0].RearM - gap, head.Levels[0].FrontM + gap, new() { new() { Zones = Enum.GetValues<HullZone>().ToList(), Material = GroundHullWrap.HeadMaterial, ThicknessMm = GroundHullWrap.HeadSheetMm } }));
            var armoured = GroundHullShape.Outline(hull.Blocks.Where(b => b != head).ToList());
            (rear, front) = (armoured[0].XM, armoured[^1].XM);
        }
        return Target(design, data, stations, stretches, (rear + front) / 2, parts, blocks, halfLength, halfWidth, 2 * stations.Max(s => s.HalfHeightM),
            HullZone.Bow, HullZone.Stern, isPerson: false, hull.Blocks.Count > 0 ? GroundHullShape.Faces(hull.Blocks) : null, (rear, front));
    }

    /// <summary>Both scenes, from the shape, the layers over it (outermost first) and the parts in it.</summary>
    /// <param name="cut">Where along X the Simple scene's layers are taken from.</param>
    /// <param name="front">The zone facing the Simple scene's +X, <paramref name="rear"/> the one facing -X; its sides are Broadside.</param>
    /// <param name="faces">The shape when it is no tube through the <paramref name="stations"/>, which are then its outline.</param>
    /// <param name="armour">From where to where along X the Simple scene has armour; null: from end to end.</param>
    static GroundTarget Target(GroundDesignBlueprint design, ModDataStore data, List<GroundStationBlueprint> stations, List<Stretch> stretches, double cut,
        List<Part> parts, List<SceneBlock> blocks, double halfX, double halfY, double depth, HullZone front, HullZone rear, bool isPerson, List<HullFace>? faces = null, (double Rear, double Front)? armour = null)
    {
        if (stations.Count < 2)
            throw new ArgumentException("its shape needs at least two stations");
        parts = parts.OrderBy(p => p.SlotId, StringComparer.Ordinal).ToList();
        var table = new MaterialTable(data);
        MaterialProfile Profile(string id) => data.ParticleMaterials.ContainsKey(id) ? DamageMaterials.FromShape(table.PartMatProfile(id))
            : throw new ArgumentException($"the data has no material (PartMat) '{id}'");
        var materials = stretches.SelectMany(s => s.Layers).Select(l => l.Material).Concat(parts.Select(p => p.Material)).Append(MaterialKeys.DefaultMaterialId)
            .Distinct().OrderBy(id => id, StringComparer.Ordinal).Select(Profile).ToDictionary(m => m.Key);

        var plates = new List<ArmorPlate3D>();
        foreach (var stretch in stretches)
        foreach (var zone in Enum.GetValues<HullZone>())
        {
            var over = stretch.Layers.Where(l => l.Zones.Contains(zone)).ToList();
            if (over.Count == 0)
                throw new ArgumentException($"its {zone} zone has no layer");
            for (int i = 0; i < over.Count; i++)
                plates.Add(new ArmorPlate3D(Array.Empty<Vec3d>(), over[i].ThicknessMm / 1000, over[i].Material)
                {
                    SlotId = ShipSceneBuilder.ArmorPrefix + zone + "." + i,
                    Zone = zone,
                    Layer = i,
                    StandoffM = i == 0 ? 0 : over[i - 1].GapMm / 1000,
                    FromXM = stretch.FromM,
                    ToXM = stretch.ToM,
                });
        }
        double? cutFrom = stretches.FirstOrDefault(s => s.FromM <= cut && s.ToM >= cut)?.FromM;

        // Simple stops a round at one plate only, by thickness times tensile strength, so a side's layers become one plate of its
        // strongest layer that is worth all of them.
        SceneBlock Side(string id, HullZone zone, Rect2d along)
        {
            var over = plates.Where(p => p.Zone == zone && p.FromXM == cutFrom).ToList();
            double Worth(ArmorPlate3D p) => p.ThicknessM * materials[p.MaterialKey].TensileStrengthPa;
            var main = over.OrderByDescending(Worth).First();
            double thickness = over.Sum(Worth) / materials[main.MaterialKey].TensileStrengthPa;
            var bounds = along.Width == 0 ? along with { X = along.X - (along.X > 0 ? 0 : thickness), Width = thickness }
                : along with { Y = along.Y - (along.Y > 0 ? 0 : thickness), Height = thickness };
            return new SceneBlock(ShipSceneBuilder.ArmorPrefix + id, BlockShape.Rectangle, bounds, main.MaterialKey, BondKind.Welded, BlockContents.Armor,
                bounds.Area * depth * materials[main.MaterialKey].DensityKgM3, thickness);
        }
        var (from, to) = armour ?? (-halfX, halfX);
        blocks.Add(Side("front", front, new Rect2d(to, -halfY, 0, 2 * halfY)));
        blocks.Add(Side("rear", rear, new Rect2d(from, -halfY, 0, 2 * halfY)));
        blocks.Add(Side("left", HullZone.Broadside, new Rect2d(from, halfY, to - from, 0)));
        blocks.Add(Side("right", HullZone.Broadside, new Rect2d(from, -halfY, to - from, 0)));
        var outline = new List<Vec2d> { new(-halfX, -halfY), new(halfX, -halfY), new(halfX, halfY), new(-halfX, halfY) };
        var slice = new SceneSlice(ShipSceneBuilder.PlanSliceId, 2 * halfX, 2 * halfY, depth, outline, blocks);

        var volumes = parts.Select(p =>
        {
            double box = p.SizeM.X * p.SizeM.Y * p.SizeM.Z;
            double volume = p.Form switch
            {
                SolidForm.Cuboid => box,
                SolidForm.Cylinder => box * Math.PI / 4,
                SolidForm.Sphere => box * Math.PI / 6,
                _ => throw new ArgumentException($"{p.SlotId} is a {p.Form}; a part is a Cuboid, Cylinder or Sphere"),
            };
            return new ModuleVolume3D(p.SlotId, p.CentreM, p.SizeM * 0.5, p.Material, p.MassKg, p.Contents)
            {
                Solid = new ZoneSolid3D(p.Form, p.CentreM, new Vec3d(1, 0, 0), p.SizeM.X, p.SizeM.Y, p.SizeM.Z, volume),
                VolumeM3 = volume,
            };
        }).ToList();
        var modules = parts.Select((p, i) => new SceneModule(p.SlotId, p.DesignId, p.Name, p.Module, p.MassKg, volumes[i].VolumeM3!.Value,
            p.Module == ModuleRole.Crew ? 1 : 0, ModuleMount.Internal, Array.Empty<ModuleRole>()) { HitPoints = p.HitPoints }).ToList();
        double beam = 2 * stations.Max(s => s.HalfWidthM), height = 2 * stations.Max(s => s.HalfHeightM);
        var shape = new HullBody3D(stations[^1].XM - stations[0].XM, beam, Math.Max(beam, height),
            stations.Select(s => new HullStation(s.XM, s.HalfWidthM, s.HalfHeightM)).ToList()) { BulkheadsXM = Array.Empty<double>(), Faces = faces };

        var scene = new ShipScene(design.UniqueID, 1, "", materials.Values.ToList(), new[] { slice }, CellHintM, new Scene3D(plates, volumes))
        {
            Kind = SceneKind.GroundUnit,
            Modules = modules,
            Hull = shape,
        };
        // Simple reads slices only; it is not told of a ground unit, which it cannot stand up in 3D.
        var simple = new ShipScene(design.UniqueID, 1, "", scene.Materials, scene.Slices, CellHintM);
        return new GroundTarget(design.UniqueID, scene, simple, parts.ToDictionary(p => p.SlotId, p => p.Role), isPerson);
    }

    static SceneBlock Block(Part p, Vec2d centre, double sizeX, double sizeY)
        => new(p.SlotId, BlockShape.Rectangle, Rect2d.FromCenter(centre, sizeX, sizeY), p.Material, BondKind.Bolted, p.Contents, p.MassKg);

    static Vec3d Vec(double[] v) => new(v[0], v[1], v[2]);

    /// <summary>Half the width and height of the shape at <paramref name="x"/>, straight between stations.</summary>
    static (double HalfWidth, double HalfHeight) Section(List<GroundStationBlueprint> stations, double x)
    {
        for (int i = 1; i < stations.Count; i++)
        {
            var (a, b) = (stations[i - 1], stations[i]);
            if (x < a.XM || x > b.XM)
                continue;
            double t = (x - a.XM) / (b.XM - a.XM);
            return (a.HalfWidthM + t * (b.HalfWidthM - a.HalfWidthM), a.HalfHeightM + t * (b.HalfHeightM - a.HalfHeightM));
        }
        throw new ArgumentException($"the cut for the Simple engine, at {x} m, is outside the body");
    }

    /// <summary>
    /// SHA-256, as hex, of everything in <paramref name="content"/>: any change of shape, part, layer or material number changes it,
    /// and a field added to the contract later is in it without a change here.
    /// </summary>
    /// <summary>
    /// DevBranch's aerobraking data gives materials a service temperature, gives armour steel more physics, and changes the
    /// emissivity of stainless steel. Ground duels are seeded from this hash, so hash the materials as ground combat had them:
    /// without the service temperature, armour steel without the added physics, and stainless steel at its earlier emissivity.
    /// The scenes themselves keep the new data.
    /// </summary>
    static void AsGroundCombatMaterials(Newtonsoft.Json.Linq.JToken token)
    {
        if (token is Newtonsoft.Json.Linq.JObject obj)
        {
            obj.Remove("ServiceTemperatureK");
            string? key = obj["Key"]?.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string?)obj["Key"] : null;
            if (key == "armour-steel")
                foreach (var field in ArmourSteelAddedFields)
                    if (obj[field] != null)
                        obj[field] = Newtonsoft.Json.Linq.JValue.CreateNull();
            if (key == "stainless-steel" && obj["Emissivity"] != null)
                obj["Emissivity"] = 0.35;
        }
        foreach (var child in token.Children())
            AsGroundCombatMaterials(child);
    }

    static readonly string[] ArmourSteelAddedFields =
    {
        "CompressiveStrengthPa", "BoilingPointK", "LatentHeatFusionJKg", "LatentHeatVaporisationJKg", "SoundSpeedMs",
        "HugoniotC0Ms", "HugoniotS", "MolarMassKgMol", "LiquidDensityKgM3", "LiquidHeatCapacityJKgK",
        "LiquidConductivityWmK", "LiquidSoundSpeedMs", "VapourHeatCapacityJKgK",
    };

    internal static string Hash(object content)
    {
        var text = new StringWriter(CultureInfo.InvariantCulture);
        JsonSerializer.Create().Serialize(text, content);
        var token = Newtonsoft.Json.Linq.JToken.Parse(text.ToString());
        AsGroundCombatMaterials(token);
        text.GetStringBuilder().Clear();
        using (var writer = new JsonTextWriter(text) { Culture = CultureInfo.InvariantCulture })
            token.WriteTo(writer);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }
}
