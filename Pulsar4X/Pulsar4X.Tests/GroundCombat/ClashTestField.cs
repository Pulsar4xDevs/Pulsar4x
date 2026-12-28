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

    public BattleTerrain Terrain(int seed) => BattleTerrain.Generate(Surface, Site.Latitude, Site.Longitude, SeedTree.Root(seed), Rules.Terrain);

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
