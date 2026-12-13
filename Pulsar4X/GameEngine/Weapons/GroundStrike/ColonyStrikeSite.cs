using System;
using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Weapons;

/// <summary>
/// The damage-engine scene for a strike on one colony installation: a cross-section of the ground with the installation
/// standing on it, small enough for SandSim to resolve in about a second (see docs/plans/space-to-ground-combat.md).
/// <para>Frame (as the doom-asteroid Earth slice): X is up, the roof of the building is the highest point and a strike
/// comes in with a negative X; Y runs along the ground. Layers from the bottom: <see cref="RockM"/> of rock, then
/// <see cref="RegolithM"/> of regolith, then the building. The building is one solid block of the installation's mass in
/// its own blended material (<see cref="DamageMaterials.ForComponent"/>), its slot the installation's slot, so the engine's
/// health for that slot is the installation's health. Its size comes from the installation's volume, held to
/// <see cref="MinSideM"/>..<see cref="MaxWidthM"/> across and <see cref="MinSideM"/>..<see cref="MaxHeightM"/> tall,
/// so a 10 kt mine and a 5 t sensor mast both make a scene of at most about 24 x 18 m.</para>
/// <para>The ground blocks ("ground.regolith", "ground.rock") are not installations: their health is not kept.</para>
/// </summary>
public sealed class ColonyStrikeSite
{
    public const string SliceId = "colony-site";
    public const string RegolithSlot = "ground.regolith";
    public const string RockSlot = "ground.rock";
    public const int LayoutVersion = 1;

    public const double RockM = 6;
    public const double RegolithM = 2;
    /// <summary>Open ground either side of the building, metres.</summary>
    public const double MarginM = 4;
    public const double MinSideM = 3;
    public const double MaxWidthM = 16;
    public const double MaxHeightM = 10;
    /// <summary>How far up the incoming line the entry point sits above the roof, metres.</summary>
    public const double StandoffM = 20;
    public const double CellHintM = 0.25;

    /// <summary>The ground materials, as the doom-asteroid Earth slice has them (SandSim knows both keys).</summary>
    public static readonly MaterialProfile Regolith = new("regolith", 1800, 800, 1.0, 1400, 5e5, 1e5, 5, Elasticity: 0.1);
    public static readonly MaterialProfile Rock = new("rock", 2900, 840, 2.5, 1500, 2e8, 1.5e7, 200, Elasticity: 0.3);

    public string SlotId { get; }
    public ComponentDesign Design { get; }
    /// <summary>Building width along Y (and the slice depth), metres.</summary>
    public double WidthM { get; }
    public double HeightM { get; }
    public ShipScene Scene { get; }
    /// <summary>X of the roof, scene frame.</summary>
    public double RoofX { get; }

    ColonyStrikeSite(string slotId, ComponentDesign design, double widthM, double heightM, ShipScene scene, double roofX)
    {
        SlotId = slotId;
        Design = design;
        WidthM = widthM;
        HeightM = heightM;
        Scene = scene;
        RoofX = roofX;
    }

    /// <summary>
    /// Building size from <paramref name="volumeM3"/>: height the cube root (held to <see cref="MinSideM"/>..<see cref="MaxHeightM"/>),
    /// width the square footprint that holds the volume at that height (held to <see cref="MinSideM"/>..<see cref="MaxWidthM"/>).
    /// </summary>
    public static (double WidthM, double HeightM) BuildingSize(double volumeM3)
    {
        double v = volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 : MinSideM * MinSideM * MinSideM;
        double h = Math.Clamp(Math.Cbrt(v), MinSideM, MaxHeightM);
        double w = Math.Clamp(Math.Sqrt(v / h), MinSideM, MaxWidthM);
        return (w, h);
    }

    /// <summary>The site of <paramref name="installation"/> (which must have a slot id).</summary>
    public static ColonyStrikeSite Build(ComponentInstance installation)
    {
        var design = installation.Design;
        string slot = installation.SlotId ?? throw new ArgumentException("The installation has no slot id.", nameof(installation));
        var (w, h) = BuildingSize(design.VolumePerUnit);
        double sceneW = w + 2 * MarginM;
        double total = RockM + RegolithM + h;
        double bottom = -total / 2;
        double regolithBottom = bottom + RockM;
        double groundTop = regolithBottom + RegolithM;
        double roof = groundTop + h;
        double depth = w;

        var building = DamageMaterials.ForComponent(design);
        var blocks = new List<SceneBlock>
        {
            new(RockSlot, BlockShape.Rectangle, new Rect2d(bottom, -sceneW / 2, RockM, sceneW), Rock.Key, BondKind.Welded, BlockContents.Solid,
                RockM * sceneW * depth * Rock.DensityKgM3),
            new(RegolithSlot, BlockShape.Rectangle, new Rect2d(regolithBottom, -sceneW / 2, RegolithM, sceneW), Regolith.Key, BondKind.Loose, BlockContents.Solid,
                RegolithM * sceneW * depth * Regolith.DensityKgM3),
            new(slot, BlockShape.Rectangle, new Rect2d(groundTop, -w / 2, h, w), building.Key, BondKind.Welded, BlockContents.Machinery,
                Math.Max(1, design.MassPerUnit)),
        };
        var outline = new[]
        {
            new Vec2d(bottom, -sceneW / 2), new Vec2d(roof, -sceneW / 2), new Vec2d(roof, sceneW / 2), new Vec2d(bottom, sceneW / 2),
        };
        var slice = new SceneSlice(SliceId, total, sceneW, depth, outline, blocks);
        var inv = CultureInfo.InvariantCulture;
        string hash = string.Create(inv, $"colony-site:v{LayoutVersion}:{design.UniqueID}:{slot}:{w:R}:{h:R}");
        var scene = new ShipScene("colony-site:" + design.UniqueID, LayoutVersion, hash, new[] { Rock, Regolith, building }, new[] { slice }, CellHintM);
        return new ColonyStrikeSite(slot, design, w, h, scene, roof);
    }

    /// <summary>
    /// <paramref name="hit"/> aimed at the roof <paramref name="lateralM"/> along the ground from the building's middle (held on
    /// the roof), coming in along its own <see cref="ImpactGeometry.Direction"/> from <see cref="StandoffM"/> up the line.
    /// A blast enters at its burst point, its <see cref="BlastHit.StandoffM"/> up the line.
    /// </summary>
    public DamageEvent Aim(DamageEvent hit, double lateralM)
    {
        var dir = hit.Impact.Direction;
        if (dir == Vec3d.Zero)
            dir = new Vec3d(-1, 0, 0);
        double y = Math.Clamp(lateralM, -WidthM / 2, WidthM / 2);
        // A blast's entry point is its burst point (as for a ship), at least half a metre off the roof.
        double up = hit is BlastHit blast ? Math.Max(0.5, blast.StandoffM) : StandoffM;
        var entry = new Vec3d(RoofX - dir.X * up, y - dir.Y * up, 0);
        return hit with { Impact = new ImpactGeometry(SliceId, entry, dir) };
    }

    /// <summary>A slot's name in the replay's slot table.</summary>
    public string SlotName(string slot) => slot switch
    {
        RegolithSlot => "Regolith",
        RockSlot => "Bedrock",
        _ when slot == SlotId => Design.Name,
        _ => slot,
    };
}
