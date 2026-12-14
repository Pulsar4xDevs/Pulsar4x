using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// The damage-engine scene of a doom asteroid: not the whole 1 km rock (a grid engine cannot afford that), but the
/// impact site, a <see cref="SiteSizeM"/>-square cut through the face the weapons hit. The face is the +X edge (the
/// "nose" of the scene frame) and every hit is turned to arrive on it head-on (<see cref="ToSiteFrame"/>), so the engine
/// always carves a crater into the face and the Hit Replay shows it.
/// <para>The cut is a grid of <see cref="TileM"/> tiles, one slot each, so a crater's shape lasts from one hit to the next
/// in <see cref="DoomsdayAsteroidDB.SceneHealth"/>: a regolith skin, rock, iron and ice pockets, and the alien guidance core
/// two tiles square, 12 to 20 m down. The material keys are plain resource ids SandSim already maps (rock, regolith, iron,
/// water) and a titanium/tungsten composite for the core, so the plugin needs no change.</para>
/// </summary>
public static class AsteroidSceneBuilder
{
    public const string SliceId = "site";
    public const string DesignId = "doom-asteroid-site";
    /// <summary>Bump when the layout below changes: the hash keys saved health and engine blobs.</summary>
    public const int LayoutVersion = 1;

    public const double TileM = 4;
    public const int Tiles = 8;
    public const double SiteSizeM = TileM * Tiles;
    /// <summary>Thickness of the cut along Z.</summary>
    public const double DepthM = TileM;
    /// <summary>Suggested grid cell: 128 cells across the site.</summary>
    public const double CellHintM = 0.25;
    /// <summary>How far in front of the face a hit's entry point is put.</summary>
    public const double StandoffM = 50;

    /// <summary>
    /// Most energy one hit brings to the site scene, J (about 2.4 t of TNT). A grid engine resolves a railgun slug or a
    /// missile in well under a second, but a nuclear yield (1 Mt is 4.2e15 J) runs SandSim into the 30 s watchdog. A bigger
    /// hit is scaled down to this for the crater picture; the whole rock still takes its full energy and momentum
    /// (<see cref="DoomAsteroidDamage.ApplyResult"/>).
    /// </summary>
    public const double SiteEnergyCapJ = 1e10;

    public const string AlienCoreSlot = "alien-core";

    public const string Regolith = "regolith";
    public const string Rock = "rock";
    public const string Iron = "iron";
    public const string Ice = "water";
    public const string AlienAlloy = MaterialKeys.CompositePrefix + "titanium=0.600|tungsten=0.400";

    /// <summary>Column (0 at the face) and row of each pocket. Fixed, so every doom asteroid's site has the same hash.</summary>
    static readonly (int Col, int Row)[] IronPockets = { (2, 1), (5, 6), (6, 2) };
    static readonly (int Col, int Row)[] IcePockets = { (1, 5), (4, 0), (6, 5), (7, 3) };
    static readonly (int Col, int Row)[] CoreTiles = { (3, 3), (3, 4), (4, 3), (4, 4) };

    public static readonly IReadOnlyList<MaterialProfile> Materials = new[]
    {
        // Loose dusty skin: low density and almost no strength.
        new MaterialProfile(Regolith, 1500, 800, 0.5, 1400, 1e5, 5e4, 5, Elasticity: 0.1),
        // Basalt/chondrite class silicate.
        new MaterialProfile(Rock, 2700, 790, 2.0, 1500, 1.5e8, 1e7, 150, Elasticity: 0.3),
        new MaterialProfile(Iron, 7870, 450, 80, 1811, 1.5e8, 3.5e8, 150, Reflectivity: 0.6, Elasticity: 0.6),
        // Water ice.
        new MaterialProfile(Ice, 917, 2050, 2.2, 273, 5e6, 1e6, 1, Elasticity: 0.2),
        // Not human-made: dense, very hard, mirror-bright.
        new MaterialProfile(AlienAlloy, 6400, 300, 30, 3400, 1.2e9, 1.5e9, 600, Reflectivity: 0.9, Elasticity: 0.7),
    };

    /// <summary>The impact-site scene. The same for every doom asteroid; its health comes from <see cref="DoomsdayAsteroidDB.SceneHealth"/>.</summary>
    public static ShipScene Build()
    {
        var byKey = Materials.ToDictionary(m => m.Key);
        var blocks = new List<SceneBlock>();
        for (int col = 0; col < Tiles; col++)
        {
            for (int row = 0; row < Tiles; row++)
            {
                string key = MaterialAt(col, row);
                string slot = key == AlienAlloy ? AlienCoreSlot : $"{Kind(key)}.{col}.{row}";
                var contents = key == AlienAlloy ? BlockContents.Electronics : BlockContents.Solid;
                var bond = key == Regolith ? BondKind.Loose : BondKind.Welded;
                double mass = TileM * TileM * DepthM * byKey[key].DensityKgM3;
                blocks.Add(new SceneBlock(slot, BlockShape.Rectangle, TileBounds(col, row), key, bond, contents, mass));
            }
        }

        double h = SiteSizeM / 2;
        var outline = new[] { new Vec2d(-h, -h), new Vec2d(h, -h), new Vec2d(h, h), new Vec2d(-h, h) };
        var slice = new SceneSlice(SliceId, SiteSizeM, SiteSizeM, DepthM, outline, blocks);
        return new ShipScene(DesignId, LayoutVersion, $"{DesignId}:v{LayoutVersion}", Materials, new[] { slice }, CellHintM);
    }

    /// <summary>The material of the tile <paramref name="col"/> deep (0 at the face) and <paramref name="row"/> across.</summary>
    public static string MaterialAt(int col, int row)
    {
        if (CoreTiles.Contains((col, row)))
            return AlienAlloy;
        if (col == 0)
            return Regolith;
        if (IronPockets.Contains((col, row)))
            return Iron;
        if (IcePockets.Contains((col, row)))
            return Ice;
        return Rock;
    }

    /// <summary>The tile's rectangle: column 0 is the strip along the +X face.</summary>
    public static Rect2d TileBounds(int col, int row)
    {
        double h = SiteSizeM / 2;
        return new Rect2d(h - (col + 1) * TileM, -h + row * TileM, TileM, TileM);
    }

    /// <summary>A readable name for a slot of the scene, for the replay's slot table.</summary>
    public static string SlotName(string slotId)
    {
        if (slotId == AlienCoreSlot)
            return "Alien guidance core";
        var parts = slotId.Split('.');
        string kind = parts[0] switch
        {
            "regolith" => "Regolith",
            "rock" => "Rock",
            "iron" => "Iron pocket",
            "ice" => "Ice pocket",
            _ => parts[0],
        };
        return parts.Length == 3 ? $"{kind} ({parts[1]} deep, {parts[2]} across)" : kind;
    }

    /// <summary>
    /// <paramref name="hit"/> turned to land head-on on the site's face: it keeps its energy, mass and speed, and its offset
    /// across its own line of travel (clamped into the face) becomes the offset along the face. A hit above
    /// <see cref="SiteEnergyCapJ"/> is scaled down to it (a slug loses mass, not speed).
    /// </summary>
    public static DamageEvent ToSiteFrame(DamageEvent hit)
    {
        var dir = hit.Impact.Direction.Normalized();
        if (dir == Vec3d.Zero)
            dir = -Vec3d.Fore;
        // Signed distance of the entry line from the target's centre, across the line.
        var entry = hit.Impact.EntryM;
        double across = entry.Y * dir.X - entry.X * dir.Y;
        double limit = SiteSizeM / 2 - TileM / 2;
        across = Math.Clamp(across, -limit, limit);

        var face = new Vec3d(-1, 0, 0);
        var impact = new ImpactGeometry(SliceId, new Vec3d(SiteSizeM / 2 + StandoffM, across, 0), face);
        double scale = hit.IncomingEnergyJ > SiteEnergyCapJ ? SiteEnergyCapJ / hit.IncomingEnergyJ : 1;
        return hit switch
        {
            KineticHit k => k with
            {
                Impact = impact, RelativeVelocityMs = face * k.RelativeVelocityMs.Length, MassKg = k.MassKg * scale,
                ProjectileRadiusM = k.ProjectileRadiusM * Math.Cbrt(scale),
                InternalBurst = k.InternalBurst is { } b ? b with { YieldJ = b.YieldJ * scale } : null,
            },
            BlastHit b => b with { Impact = impact, YieldJ = b.YieldJ * scale, StandoffM = Math.Min(b.StandoffM, SiteSizeM) },
            BeamHit beam => beam with { Impact = impact, EnergyJ = beam.EnergyJ * scale },
            _ => hit with { Impact = impact },
        };
    }

    static string Kind(string key) => key switch
    {
        Regolith => "regolith",
        Iron => "iron",
        Ice => "ice",
        _ => "rock",
    };
}
