using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// The doom asteroid hitting the ground, as a damage-engine scene small enough to resolve in a few seconds (about 3 s in SandSim, 177 x 347 cells). The real event
/// (a 1 km rock at ~17 km/s, ~2e20 J) is scaled down by <see cref="LengthScale"/> in every length: the slice stands for
/// a 60 km wide, 30 km deep cut of ocean floor, and the impactor keeps its density and speed, so its mass drops by the
/// scale cubed. Crater size scales with length in the strength regime, so the crater the engine carves, times 1/scale, is
/// a fair guess at the real one. Gravity and the atmosphere are left out. See docs/plans/doom-asteroid-sandsim.md.
/// <para>Frame: the ground surface is the +X edge; the rock comes in along -X. Layers from the surface: ocean, sediment,
/// crust, each cut into <see cref="Strips"/> strips across so the crater's shape shows in the slot health. The ocean is as deep
/// as the target's generated surface has it at the impact point (<see cref="OceanAt"/>); on land there is none.</para>
/// </summary>
public static class EarthImpactSlice
{
    public const string SliceId = "earth-impact";
    public const string DesignId = "earth-impact-slice";
    /// <summary>2: the materials are PartMats (they were hand-made profiles).</summary>
    public const int LayoutVersion = 2;

    /// <summary>Model metres per real metre.</summary>
    public const double LengthScale = 1.0 / 500;

    public const double OceanRealM = 4000;
    public const double SedimentRealM = 1000;
    public const double CrustRealM = 25000;
    public const double WidthRealM = 60000;

    public const int Strips = 8;
    /// <summary>Suggested grid cell. SandSim sizes its own grid from the impactor, so this is advisory.</summary>
    public const double CellHintM = 0.3;
    public const double StandoffM = 20;

    /// <summary>The layers' materials: PartMat ids (sea water as water, sea-floor sediment as regolith, basaltic crust as rock).</summary>
    public const string Ocean = "water";
    public const string Sediment = "regolith";
    public const string Crust = "rock";

    /// <summary>The slice's depth with <paramref name="oceanRealM"/> of ocean, model metres.</summary>
    public static double DepthModelM(double oceanRealM = OceanRealM) => (oceanRealM + SedimentRealM + CrustRealM) * LengthScale;
    public static double WidthModelM => WidthRealM * LengthScale;

    /// <summary>
    /// Real metres of sea over the impact point <paramref name="up"/> (a unit direction from the target's centre, the frame the
    /// impact cinematic uses) on the target's generated surface; 0 on land; <see cref="OceanRealM"/> when the target has no surface.
    /// </summary>
    public static double OceanAt(Pulsar4X.Api.Surfaces.BodySurface? surface, Vec3d up)
        => surface == null ? OceanRealM : surface.SampleAt(up.X, up.Y, up.Z).WaterDepthM;

    /// <summary>
    /// The slice: <see cref="DepthModelM"/> along X (into the ground) by <see cref="WidthModelM"/> across, under
    /// <paramref name="oceanRealM"/> of sea (none: no ocean layer), its materials and <see cref="ShipScene.MaterialLibrary"/> from
    /// <paramref name="data"/>'s PartMats.
    /// </summary>
    public static ShipScene Build(ModDataStore data, double oceanRealM = OceanRealM)
    {
        double depth = DepthModelM(oceanRealM), width = WidthModelM;
        double strip = width / Strips;
        var table = new MaterialTable(data);
        var materials = new[] { Ocean, Sediment, Crust }.Select(id => DamageMaterials.FromShape(table.PartMatProfile(id))).ToList();
        var byKey = materials.ToDictionary(m => m.Key);
        var blocks = new List<SceneBlock>();
        double top = depth / 2;
        foreach (var (name, key, realM) in new[] { ("ocean", Ocean, oceanRealM), ("sediment", Sediment, SedimentRealM), ("crust", Crust, CrustRealM) })
        {
            double thick = realM * LengthScale;
            if (thick <= 0)
                continue;
            for (int i = 0; i < Strips; i++)
            {
                var bounds = new Rect2d(top - thick, -width / 2 + i * strip, thick, strip);
                var bond = key == Crust ? BondKind.Welded : BondKind.Loose;
                double mass = thick * strip * strip * byKey[key].DensityKgM3;
                blocks.Add(new SceneBlock($"{name}.{i}", BlockShape.Rectangle, bounds, key, bond, BlockContents.Solid, mass));
            }
            top -= thick;
        }
        var outline = new[] { new Vec2d(-depth / 2, -width / 2), new Vec2d(depth / 2, -width / 2), new Vec2d(depth / 2, width / 2), new Vec2d(-depth / 2, width / 2) };
        var slice = new SceneSlice(SliceId, depth, width, strip, outline, blocks);
        // The default ocean keeps the hash it always had.
        string hash = oceanRealM == OceanRealM ? $"{DesignId}:v{LayoutVersion}" : $"{DesignId}:v{LayoutVersion}:ocean{oceanRealM:F0}m";
        return new ShipScene(DesignId, LayoutVersion, hash, materials, new[] { slice }, CellHintM)
        {
            MaterialLibrary = DamageMaterials.Library(data),
        };
    }

    /// <summary>The scaled impactor: the rock's density and impact speed, radius and mass scaled down.</summary>
    public static KineticHit Impactor(DoomsdayAsteroidDB doom, double oceanRealM = OceanRealM)
    {
        double radius = doom.RadiusM * LengthScale;
        double mass = doom.MassKg * Math.Pow(LengthScale, 3);
        double speed = doom.ImpactSpeedMs > 0 ? doom.ImpactSpeedMs : 17000;
        var impact = new ImpactGeometry(SliceId, new Vec3d(DepthModelM(oceanRealM) / 2 + StandoffM, 0, 0), new Vec3d(-1, 0, 0));
        return new KineticHit(impact, mass, new Vec3d(-speed, 0, 0), Crust, radius, "doom-asteroid");
    }

    /// <summary>
    /// Resolves the impact through <see cref="DamageService.ResolveBody"/> (the settings engine, DamageSim3D, or <paramref name="engineId"/>)
    /// and, with <paramref name="capture"/>, puts the Hit Replay in the store, carrying <paramref name="cinematic"/> (the strike's
    /// planet-scale cinematic) when given. The slice has <paramref name="oceanRealM"/> of sea (<see cref="OceanAt"/>).
    /// </summary>
    public static BodyDamageOutcome Resolve(DamageService damage, ModDataStore data, DoomsdayAsteroidDB doom, int targetId, string targetName, DateTime at,
        bool capture, ulong seed, string? engineId = null, Pulsar4X.Colonies.Impact.ImpactCinematic? cinematic = null, double oceanRealM = OceanRealM)
    {
        return damage.ResolveBody(new BodyDamageRequest(Build(data, oceanRealM), new Dictionary<string, float>(), null, new DamageEvent[] { Impactor(doom, oceanRealM) },
            seed, at, targetId, targetName, -1, capture, $"Impact of the doom asteroid on {targetName} (1:{1 / LengthScale:N0} scale)",
            SlotName, engineId)
        {
            DecorateReplay = cinematic == null ? null : record => record with { Cinematic = cinematic },
        });
    }

    static string SlotName(string slot)
    {
        var parts = slot.Split('.');
        string layer = parts[0] switch { "ocean" => "Ocean", "sediment" => "Sediment", "crust" => "Crust", _ => parts[0] };
        return parts.Length == 2 ? $"{layer} strip {parts[1]}" : layer;
    }
}
