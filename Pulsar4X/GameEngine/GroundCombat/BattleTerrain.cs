using System;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The ground a battle is fought on: a grid of square cells, +X along its length (east), +Y across it (north), the origin at its south
/// west corner. The body's surface at the site gives the kind of ground, the broad height and the depth of the regolith; the battle's seed adds
/// a ridge across the middle, small folds, and patches of cover with open ground on both sides of the ridge.
/// <para>The cells themselves are the data, not the seed: a battle under way keeps its ground when the generator changes.</para>
/// </summary>
public sealed class BattleTerrain
{
    public double CellM { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    /// <summary>Per cell, by row from the south, west to east.</summary>
    public float[] HeightM { get; init; } = Array.Empty<float>();
    public SurfaceKind[] Ground { get; init; } = Array.Empty<SurfaceKind>();
    public float[] RegolithM { get; init; } = Array.Empty<float>();
    /// <summary>Share of a target that rocks, scrub or ruins hide, 0..1.</summary>
    public float[] Cover { get; init; } = Array.Empty<float>();
    /// <summary>What stands in the way of a view over the cell, above its ground.</summary>
    public float[] ObstacleM { get; init; } = Array.Empty<float>();
    /// <summary>The deepest dug-in level that anybody has dug in the cell, 0..3. It stays when they leave, and speeds up whoever digs there next.</summary>
    public float[] Trench { get; init; } = Array.Empty<float>();
    /// <summary>Burnt-out vehicles, and craters of strikes. Both also add to <see cref="Cover"/>.</summary>
    public int[] Wrecks { get; init; } = Array.Empty<int>();
    public int[] Craters { get; init; } = Array.Empty<int>();
    /// <summary>The top of the ridge.</summary>
    public Vec2d CrestM { get; init; }

    public double LengthM => Columns * CellM;
    public double WidthM => Rows * CellM;

    /// <summary>The ground at a site, the same for the same surface, site and seed.</summary>
    public static BattleTerrain Generate(BodySurface surface, double latitudeDeg, double longitudeDeg, ulong battleSeed, BattleTerrainRulesBlueprint rules)
    {
        int columns = (int)Math.Round(rules.LengthM / rules.CellM), rows = (int)Math.Round(rules.WidthM / rules.CellM), cells = columns * rows;
        double length = columns * rules.CellM, width = rows * rules.CellM;
        var random = new Pcg32Random(SeedTree.Derive(battleSeed, "terrain", 0));
        double Between(double[] range) => range[0] + (range[1] - range[0]) * random.NextDouble();

        double ridgeHeight = Between(rules.RidgeHeightM), ridgeHalfWidth = Between(rules.RidgeHalfWidthM), ridgeHalfLength = Between(rules.RidgeHalfLengthM);
        var crest = new Vec2d(length * (0.45 + 0.1 * random.NextDouble()), width / 2);
        double bend = 100 * (2 * random.NextDouble() - 1), bendPhase = 2 * Math.PI * random.NextDouble();
        double CrestX(double y) => crest.X + bend * (Math.Sin(y / 500 + bendPhase) - Math.Sin(crest.Y / 500 + bendPhase));

        var folds = new (double X, double Y, double Phase)[4];
        for (int i = 0; i < folds.Length; i++)
        {
            double wave = 2 * Math.PI / (300 + 600 * random.NextDouble()), towards = 2 * Math.PI * random.NextDouble();
            folds[i] = (wave * Math.Cos(towards), wave * Math.Sin(towards), 2 * Math.PI * random.NextDouble());
        }

        var patches = new (Vec2d At, double Radius, double Share)[rules.CoverPatches];
        for (int i = 0; i < patches.Length; i++)
            patches[i] = (new Vec2d(length * random.NextDouble(), width * random.NextDouble()), Between(rules.CoverRadiusM), Between(rules.CoverShare));

        var terrain = new BattleTerrain
        {
            CellM = rules.CellM, Columns = columns, Rows = rows, HeightM = new float[cells], Ground = new SurfaceKind[cells],
            RegolithM = new float[cells], Cover = new float[cells], ObstacleM = new float[cells], CrestM = crest,
            Trench = new float[cells], Wrecks = new int[cells], Craters = new int[cells],
        };
        double degreesPerMetre = 180 / Math.PI / surface.Params.RadiusM;
        double eastDegreesPerMetre = degreesPerMetre / Math.Max(0.01, Math.Cos(latitudeDeg * Math.PI / 180));
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                int cell = row * columns + column;
                double x = (column + 0.5) * rules.CellM, y = (row + 0.5) * rules.CellM;
                var sample = surface.Sample(latitudeDeg + (y - width / 2) * degreesPerMetre, longitudeDeg + (x - length / 2) * eastDegreesPerMetre);

                double fromCrest = x - CrestX(y), along = (y - crest.Y) / ridgeHalfLength;
                double height = sample.HeightM + ridgeHeight * Math.Exp(-fromCrest * fromCrest / (2 * ridgeHalfWidth * ridgeHalfWidth)) * Math.Exp(-along * along * along * along);
                foreach (var fold in folds)
                    height += rules.FoldM / folds.Length * Math.Sin(fold.X * x + fold.Y * y + fold.Phase);

                double cover = 0;
                if (sample.Kind is not (SurfaceKind.Ocean or SurfaceKind.SeaIce) && !(Math.Abs(fromCrest) < rules.OpenGroundM && Math.Abs(along) < 1))
                    foreach (var patch in patches)
                    {
                        double share = (new Vec2d(x, y) - patch.At).Length / patch.Radius;
                        if (share < 1)
                            cover = Math.Max(cover, patch.Share * (1 - share * share));
                    }

                terrain.HeightM[cell] = (float)height;
                terrain.Ground[cell] = sample.Kind;
                terrain.RegolithM[cell] = (float)sample.RegolithDepthM;
                terrain.Cover[cell] = (float)cover;
                terrain.ObstacleM[cell] = cover >= rules.BlockingCoverShare ? (float)rules.CoverHeightM : 0;
            }
        return terrain;
    }

    public Vec2d OnMap(Vec2d p) => new(Math.Clamp(p.X, 0, LengthM), Math.Clamp(p.Y, 0, WidthM));

    /// <summary>Where a line from a point leaves the map, in a direction: 0 is east, 90 north.</summary>
    public Vec2d Edge(Vec2d from, double towardsDeg)
    {
        double x = Math.Cos(towardsDeg * Math.PI / 180), y = Math.Sin(towardsDeg * Math.PI / 180);
        double AlongX() => x > 0 ? (LengthM - from.X) / x : -from.X / x;
        double AlongY() => y > 0 ? (WidthM - from.Y) / y : -from.Y / y;
        double far = Math.Min(Math.Abs(x) < 1e-9 ? double.PositiveInfinity : AlongX(), Math.Abs(y) < 1e-9 ? double.PositiveInfinity : AlongY());
        return OnMap(from + new Vec2d(x, y) * far);
    }

    /// <summary>The cell a point is in, or the nearest one to a point off the map.</summary>
    public int CellAt(Vec2d p)
        => Math.Clamp((int)(p.Y / CellM), 0, Rows - 1) * Columns + Math.Clamp((int)(p.X / CellM), 0, Columns - 1);

    /// <summary>
    /// How much of the height of something at each end of a line can be seen from the other, 0..1. The one looking has their eyes at
    /// nine tenths of their height. Ground and cover between hides from below; the cells of the two ends hide nothing.
    /// </summary>
    public (double OfA, double OfB) Shown(Vec2d a, double tallA, Vec2d b, double tallB)
    {
        int cellA = CellAt(a), cellB = CellAt(b);
        var line = b - a;
        double distance = Math.Max(1, line.Length);
        double groundA = HeightM[cellA], groundB = HeightM[cellB], eyeA = groundA + 0.9 * tallA, eyeB = groundB + 0.9 * tallB;
        // The steepest line up from each eye that something between touches.
        double fromA = double.NegativeInfinity, fromB = double.NegativeInfinity;
        // As steep as this, and nothing of the other end is left to see.
        double hidesB = (groundB + tallB - eyeA) / distance, hidesA = (groundA + tallA - eyeB) / distance;
        int steps = (int)(distance / CellM) + 1;
        for (int i = 1; i < steps; i++)
        {
            double share = (double)i / steps;
            int cell = CellAt(a + line * share);
            if (cell == cellA || cell == cellB)
                continue;
            double top = HeightM[cell] + ObstacleM[cell], along = distance * share;
            fromA = Math.Max(fromA, (top - eyeA) / along);
            fromB = Math.Max(fromB, (top - eyeB) / (distance - along));
            if (fromA >= hidesB && fromB >= hidesA)
                return (0, 0);
        }
        return (Math.Clamp((groundA + tallA - eyeB - fromB * distance) / tallA, 0, 1), Math.Clamp((groundB + tallB - eyeA - fromA * distance) / tallB, 0, 1));
    }
}
