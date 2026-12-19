using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies.Impact;

/// <summary>
/// A grid engine's scene of a rock hitting a colony: a vertical section through the impact point, west to east, cut out of the
/// colony's <see cref="ColonyLayout"/> (every cell the line crosses stands at its real place, with only the zones the line
/// crosses), on ground deep enough for the crater, built by <see cref="ColonySceneBuilder"/> (so the engine sees the
/// installations' blocks and the regolith and bedrock as one scene) and then scaled down by <see cref="Scale"/>.
/// <para>Why scaled: SandSim resolves a hit over a window of about 20 ms. A crater from a 10 m rock takes seconds to open, so at full
/// scale the engine sees only the first metres of it. Scaled down with the rock keeping its density and speed, the crater opens
/// in the same window (the doom asteroid's Earth slice, 1:500, does the same, <see cref="DoomAsteroid.EarthImpactSlice"/>). The
/// engine works in the strength regime, so for a big rock the scaled crater is smaller than a real, gravity-regime one.</para>
/// <para>Frame (model metres, before scaling: real metres): X east from the impact point, Y up, Y = 0 the ground.</para>
/// </summary>
public sealed record ColonyImpactSection(ColonySideCut Cut, ShipScene Scene, double Scale, double ImpactNorthM, double ImpactEastM, double HalfLengthM, double GroundDepthM)
{
    /// <summary>The rock's diameter in the scaled scene, metres (the doom asteroid's Earth slice has 2 m).</summary>
    public const double ScaledRockM = 2;
    /// <summary>The section reaches this many expected crater radii either side of the impact point.</summary>
    public const double HalfLengthCraterRadii = 3;
    /// <summary>The ground goes down this many expected crater depths.</summary>
    public const double DepthCraterDepths = 3;
    /// <summary>
    /// Scene sizing only (not a result): an expected final crater diameter of this many rock diameters, and a depth a fifth of it.
    /// From the planet model's 200 m rock (about 4.5 km across); a rule of thumb, verify.
    /// </summary>
    public const double CraterDiametersPerRock = 22, CraterDepthShare = 0.2;

    public const string SceneIdPrefix = "colony-impact:";

    /// <summary>
    /// The section of <paramref name="layout"/> through (<paramref name="eastM"/>, <paramref name="northM"/>) for a rock
    /// <paramref name="rockDiameterM"/> across, on <paramref name="regolithM"/> of regolith (<see cref="ColonySceneBuilder.RegolithAt"/>).
    /// </summary>
    public static ColonyImpactSection Build(ColonyLayout layout, ModDataStore data, CargoStorageDB? cargo, double eastM, double northM, double rockDiameterM,
        string sceneId, SceneEnvironment? environment, double regolithM = ColonySceneBuilder.RegolithM)
    {
        double craterR = CraterDiametersPerRock * rockDiameterM / 2, craterDepth = CraterDepthShare * 2 * craterR;
        double half = Math.Max(HalfLengthCraterRadii * craterR, 60);
        var lots = new List<ColonySideLot>();
        double top = 0, bottom = 0;
        foreach (var lot in layout.Lots)
        {
            var cells = lot.Cells.Where(c => c.RectM.MinY <= northM && c.RectM.MaxY >= northM
                                             && c.RectM.MaxX >= eastM - half && c.RectM.MinX <= eastM + half).ToList();
            if (cells.Count == 0)
                continue;
            // The zones the line crosses, measured from the cell's middle (every cell of a lot has the same footprint).
            double across = northM - cells[0].RectM.Centre.Y;
            var keep = new List<int>();
            for (int i = 0; i < lot.Shape.Zones.Count; i++)
            {
                var r = ColonySceneBuilder.ZoneRect(lot.Footprint, lot.Shape.Zones[i]);
                if (r.Y <= across && r.MaxY >= across)
                    keep.Add(i);
            }
            if (keep.Count == 0)
                continue;
            var elevation = SectionElevation(lot, keep);
            top = Math.Max(top, elevation.TopM);
            bottom = Math.Min(bottom, elevation.BottomM);
            var columns = cells.Select(c => new ColonySideCell(c.RectM.Centre.X - eastM, c.SlotIds)).ToList();
            lots.Add(new ColonySideLot(lot, elevation, lot.RectM.MinX - eastM, columns));
        }
        double groundDepth = Math.Max(DepthCraterDepths * craterDepth, -bottom + ColonySceneBuilder.RockUnderDigM);
        groundDepth = Math.Max(groundDepth, regolithM + ColonySceneBuilder.RockM);
        var cut = new ColonySideCut(2 * half - 2 * ColonySceneBuilder.MarginM, Math.Max(top, 1), -(groundDepth - ColonySceneBuilder.RockUnderDigM), lots);
        var full = ColonySceneBuilder.Build(cut, data, cargo, sceneId, null, environment, regolithM);
        double scale = Math.Min(1, ScaledRockM / Math.Max(rockDiameterM, 1e-6));
        return new ColonyImpactSection(cut, ScaleScene(full, scale), scale, northM, eastM, half, groundDepth);
    }

    /// <summary>A lot's side elevation with only the zones <paramref name="keep"/> (indices into its shape), each piece keeping its zone's index.</summary>
    static FacilityElevation SectionElevation(ColonyLot lot, IReadOnlyList<int> keep)
    {
        var shape = lot.Shape;
        if (keep.Count == shape.Zones.Count)
            return FacilityElevation.Of(shape, lot.Footprint);
        var only = new ComponentShapeSpec
        {
            Envelope = shape.Envelope, Placement = shape.Placement, Form = shape.Form, Site = shape.Site,
            Zones = keep.Select(i => shape.Zones[i]).ToList(),
        };
        var e = FacilityElevation.Of(only, lot.Footprint);
        var pieces = e.Pieces.Select(p => p with { Zone = keep[p.Zone] }).ToList();
        return new FacilityElevation(pieces, e.Cuts, e.TopM, e.BottomM);
    }

    /// <summary>
    /// <paramref name="scene"/> with every length times <paramref name="s"/> and every mass times s³ (densities kept). Its hash
    /// gains the scale. The 3D layer is dropped (a grid engine reads the slice).
    /// </summary>
    public static ShipScene ScaleScene(ShipScene scene, double s)
    {
        if (s == 1)
            return scene;
        double s3 = s * s * s;
        Rect2d R(Rect2d r) => new(r.X * s, r.Y * s, r.Width * s, r.Height * s);
        var slices = scene.Slices.Select(sl => new SceneSlice(sl.SliceId, sl.WidthM * s, sl.HeightM * s, sl.DepthM * s,
            sl.ArmorOutlineM.Select(p => new Vec2d(p.X * s, p.Y * s)).ToList(),
            sl.Blocks.Select(b => b with { BoundsM = R(b.BoundsM), MassKg = b.MassKg * s3, ThicknessM = b.ThicknessM * s, RadiusM = b.RadiusM * s }).ToList())).ToList();
        string hash = scene.SceneHash + FormattableString.Invariant($":scale{s:R}");
        return scene with { SceneHash = hash, Slices = slices, CellHintM = scene.CellHintM * s, Geometry3D = null };
    }

    /// <summary>A real-metre point of the section (X east of the impact point, Y up) in the scaled scene.</summary>
    public Vec3d ToModel(double eastOfImpactM, double upM) => new(eastOfImpactM * Scale, upM * Scale, 0);

    /// <summary>
    /// The hole the engine dug, read from its last keyframe of the section: in each column of cells, how much of the ground that the
    /// scene had below the original surface (its regolith and rock blocks) is no longer ground, in real metres (X east of the impact
    /// point, positive a hole). Null when the replay has no keyframe of the section.
    /// </summary>
    public IReadOnlyList<(double EastM, double HoleM)>? HoleProfile(DamageReplay? replay)
    {
        var b = replay?.Keyframes?.LastOrDefault(k => k.SliceId == null || k.SliceId == ColonySceneBuilder.SideSliceId);
        if (b == null || b.Columns <= 0 || b.Rows <= 0)
            return null;
        var ground = new HashSet<int>();
        for (int i = 0; i < Scene.Materials.Count; i++)
        {
            var key = Scene.Materials[i].Key;
            if (key == ColonySceneBuilder.RegolithMaterial || key == ColonySceneBuilder.RockMaterial)
                ground.Add(i);
        }
        var groundBlocks = Scene.Slices[0].Blocks.Where(x => x.SlotId is ColonySceneBuilder.RegolithSlot or ColonySceneBuilder.RockSlot).Select(x => x.BoundsM).ToList();
        double cw = b.BoundsM.Width / b.Columns, ch = b.BoundsM.Height / b.Rows;
        var profile = new List<(double, double)>(b.Columns);
        for (int c = 0; c < b.Columns; c++)
        {
            double x = b.BoundsM.X + (c + 0.5) * cw;
            int lost = 0;
            for (int r = 0; r < b.Rows; r++)
            {
                double y = b.BoundsM.Y + (r + 0.5) * ch;
                if (y > 0 || !groundBlocks.Any(g => g.Contains(new Vec2d(x, y))))
                    continue;
                int k = r * b.Columns + c;
                if (k >= b.CellMaterial.Length)
                    continue;
                if (b.CellMaterial[k] == 255 || !ground.Contains(b.CellMaterial[k]))
                    lost++;
            }
            profile.Add((x / Scale, lost * ch / Scale));
        }
        return profile;
    }

    /// <summary>The crater of a <see cref="HoleProfile"/>: its deepest hole and the half-width, real metres, of the columns at least <paramref name="minHoleM"/> deep round the impact point.</summary>
    public static (double DepthM, double RadiusM) CraterOf(IReadOnlyList<(double EastM, double HoleM)>? profile, double minHoleM)
    {
        if (profile == null || profile.Count == 0)
            return (0, 0);
        double depth = profile.Max(p => p.HoleM);
        var deep = profile.Where(p => p.HoleM >= minHoleM).ToList();
        if (deep.Count == 0)
            return (depth, 0);
        double radius = Math.Max(Math.Abs(deep.Min(p => p.EastM)), Math.Abs(deep.Max(p => p.EastM)));
        return (depth, radius);
    }
}
