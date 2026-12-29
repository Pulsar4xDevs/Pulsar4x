using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// The fixed test battle: the plan's test forces on a dry lowland site of an Earthlike world, over the ridge that each seed's battlefield
/// has. A side is 6 rifle sections, 3 tank squads, 2 anti-tank guns and a column of 4 trucks: 12 groups, 75 people and vehicles.
/// </summary>
sealed class ClashTestField
{
    public const int GroupsPerForce = 12, MembersPerForce = 75;
    /// <summary>Sea level at 15 °C.</summary>
    const double AirDensityKgM3 = 1.225;

    static readonly BodySurface Surface = BodySurfaces.SurfaceFor(new BodySurfaceParams(42, SurfaceStyle.Rocky, 6.371e6, 0.306, 15, 1, 71, 0.66, 0, 0.05));
    static readonly (double Latitude, double Longitude) Site = Enumerable.Range(0, 1000).Select(i => BodySurface.FibonacciPoint(i, 1000))
        .Select(p => (Latitude: Math.Asin(p.z) * 180 / Math.PI, Longitude: Math.Atan2(p.y, p.x) * 180 / Math.PI))
        .First(p => Surface.Sample(p.Latitude, p.Longitude).Kind == SurfaceKind.Lowland);

    public ModDataStore Data { get; } = new();
    public GroundClashRulesBlueprint Rules { get; }
    public string EngineId { get; }
    public ClashRunner Runner { get; private set; }

    readonly DamageEngineRegistry _registry = new();
    static readonly DuelTables Tables = new();

    /// <param name="coarse">Use the Simple engine's tables, also when DamageSim3D takes ground targets.</param>
    public ClashTestField(bool coarse = false)
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", Data);
        RetiredRoster.AddTo(Data);
        Rules = Data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        DamageEnginePluginLoader.Shared.RegisterInto(_registry);
        bool full = !coarse && _registry.TryGet(DamageEngineRegistry.DamageSim3DEngineId, out var factory) && factory.Info.Has(DamageCaps.GroundTargets);
        EngineId = full ? DamageEngineRegistry.DamageSim3DEngineId : SimpleDamageEngine.EngineId;
        Runner = NewRunner();
    }

    public ClashRunner NewRunner(bool backwards = false)
        => new(Data, Tables, new DuelTableSampler(Data, _registry, EngineId, DamageEngineContext.Default)) { Backwards = backwards };

    /// <summary>For after a change of the rules.</summary>
    public void Renew() => Runner = NewRunner();

    /// <summary>It fights whole beats, never in steps: for tests of what is ruled for a beat, or that go by where groups are at the end of each (ClashStepTests has the steps).</summary>
    public ClashTestField InWholeBeats()
    {
        Rules.Steps = new();
        return this;
    }

    /// <summary>
    /// A field that is the same everywhere but for the seed's ridge across the middle, small folds, and patches of cover with open ground on both sides
    /// of the ridge. What the tests measure hangs on it, so it is not the ground that battles in the game get (<see cref="BattleTerrain.Generate"/>).
    /// </summary>
    public BattleTerrain Terrain(int seed)
    {
        var (surface, rules, latitudeDeg, longitudeDeg) = (Surface, Rules.Terrain, Site.Latitude, Site.Longitude);
        int columns = (int)Math.Round(rules.LengthM / rules.CellM), rows = (int)Math.Round(rules.WidthM / rules.CellM), cells = columns * rows;
        double length = columns * rules.CellM, width = rows * rules.CellM;
        var random = new Pcg32Random(SeedTree.Derive(SeedTree.Root(seed), "terrain", 0));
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

    /// <summary>The test force in a line across the map, facing +X or -X.</summary>
    /// <param name="line">Where its middle stands. Tanks stand 100 m behind the infantry and guns, trucks 600 m.</param>
    public List<GroupState> Force(int firstId, Vec2d line, bool facingEast, double dugIn)
    {
        var groups = new List<GroupState>();
        double back = facingEast ? -1 : 1;
        void Add(string group, double behind, double aside)
            => groups.Add(GroupState.Fresh(firstId + groups.Count, Data.GroundGroups[group], 1, line + new Vec2d(back * behind, aside), facingEast ? 0 : 180, dugIn, Runner));
        foreach (double aside in new[] { -400, -240, -80, 80, 240, 400 })
            Add("rifle-section", 0, aside);
        foreach (double aside in new[] { -300, 0, 300 })
            Add("tank-squad", 100, aside);
        foreach (double aside in new[] { -160, 160 })
            Add("anti-tank-gun-team", 0, aside);
        Add("supply-column", 600, 0);
        return groups;
    }

    /// <summary>Red from the west against Blue, who holds the ridge on its forward slope, dug in at <paramref name="dugIn"/>.</summary>
    public ClashSetup Attack(int seed, ClashPlan plan, double dugIn = 2)
    {
        var terrain = Terrain(seed);
        var crest = terrain.CrestM;
        return new ClashSetup(SeedTree.Root(seed), 0, terrain, AirDensityKgM3, crest, new[]
        {
            new ClashSide("Red", plan, new Vec2d(0, crest.Y), Force(1, crest + new Vec2d(-2300, 0), true, 0)),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), Force(101, crest + new Vec2d(-150, 0), false, dugIn)),
        });
    }

    /// <summary>Two equal forces that both march on the ridge.</summary>
    public ClashSetup Meeting(int seed)
    {
        var terrain = Terrain(seed);
        var crest = terrain.CrestM;
        return new ClashSetup(SeedTree.Root(seed), 0, terrain, AirDensityKgM3, crest, new[]
        {
            new ClashSide("Red", ClashPlan.Frontal, new Vec2d(0, crest.Y), Force(1, crest + new Vec2d(-2000, 0), true, 0)),
            new ClashSide("Blue", ClashPlan.Frontal, new Vec2d(terrain.LengthM, crest.Y), Force(101, crest + new Vec2d(2000, 0), false, 0)),
        });
    }

    public static readonly DateTime Contact = new(2100, 3, 1, 6, 0, 0);

    /// <summary>Two equal armies that meet at the ridge, one from the west and one from the east, both with orders to attack.</summary>
    public GroundBattle Battle(int seed, int side0Groups = GroupsPerForce)
    {
        var terrain = Terrain(seed);
        var battle = new GroundBattle
        {
            Seed = SeedTree.Root(seed), AirDensityKgM3 = AirDensityKgM3, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = Contact,
        };
        battle.Join(Runner, 0, "Red army", Force(1, terrain.CrestM, true, 0).Take(side0Groups).ToList(), ArmyPosture.Attack, 180, Contact, 250);
        battle.Join(Runner, 1, "Blue army", Force(1, terrain.CrestM, false, 0), ArmyPosture.Attack, 0, Contact, 250);
        return battle;
    }

    /// <summary>Fights on until somebody has the field, or for <paramref name="most"/> clashes. Each day begins with <paramref name="before"/>.</summary>
    public GroundBattle Fight(GroundBattle battle, Action<GroundBattle>? before = null, int most = 30)
    {
        while (!battle.Over && battle.ClashIndex < most)
        {
            before?.Invoke(battle);
            battle.OpenWindow(Runner);
            if (!battle.Over)
                battle.CloseWindow(Runner);
        }
        return battle;
    }

    public static int Out(ClashSideResult side) => side.End.Sum(g => g.CountWithAny(GroundCondition.Out));
}
