using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Armies that cross the sea aboard a flotilla (<see cref="SeaTransports"/>), on the quickstart's Earth: Red's colony is a port in Mozambique, and
/// Blue's stands in the middle of Madagascar.
/// </summary>
[TestFixture]
[NonParallelizable]
public partial class SeaTransportTests
{
    static readonly RoutePoint Port = new(-15.1, 40.4), Inland = new(-14.5, 37.5), Island = new(-18.9, 46.9), AtSea = new(-16.5, 42.4);
    static readonly Dictionary<string, int> Company = new() { ["rifle-section"] = 6, ["tank-squad"] = 1 };
    static readonly Dictionary<string, int> Ships = new() { ["landing-ship-squad"] = 2 };

    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void APort_AndAnIsland()
    {
        var world = new ArmyTests.World(ArmyTests.NewWorld(retired: false));
        ColonySites.Place(world.Colony("Red home"), Port.LatitudeDeg, Port.LongitudeDeg);
        ColonySites.Place(world.Colony("Blue home"), Island.LatitudeDeg, Island.LongitudeDeg);
        _start = ArmyTests.Save(world.Game);
    }

    ArmyTests.World Load() => new(_start);

    static Entity Put(ArmyTests.World world, RoutePoint place, string name, Dictionary<string, int> groups, string of = "Red home", ArmyPosture posture = ArmyPosture.Defend)
        => GroundArmies.Place(world.Colony(of).FactionOwnerID, world.Colony(of).Need<ColonyInfoDB>().PlanetEntity, place, name, groups, posture, world.Colony(of).Id);

    static (Entity Army, Entity Flotilla) Pair(ArmyTests.World world, ArmyPosture posture = ArmyPosture.Defend)
        => (Put(world, Inland, "Expedition", Company, posture: posture), Put(world, Port, "Flotilla", Ships));

    static ArmyDB Db(Entity entity) => entity.Need<ArmyDB>();
    static RoutePoint At(ArmyTests.World world, Entity entity) => Db(entity).PlaceAt(world.Now, GroundArmies.RulesOf(world.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));
    static double Km(Entity entity, RoutePoint a, RoutePoint b) => LandRoutes.DistanceKm(a, b, GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));
    static int Living(Entity army) => ColonyAssaults.Living(Db(army).Groups);
    static RouteGrid Grid(ArmyTests.World world) => new(BodySurfaces.SurfaceFor(world.Colony("Red home").Need<ColonyInfoDB>().PlanetEntity), world.Game.GroundCombat.Rules);

    static void RunUntil(ArmyTests.World world, Func<bool> there, int mostDays = 60)
    {
        for (int i = 0; i < mostDays * 4 && !there(); i++)
            world.Run(TimeSpan.FromHours(6));
        Assert.That(there(), Is.True, "it did not come to that");
    }

    [Test]
    public void AWayOverTheSea_GoesFromShoreToShore()
    {
        var world = Load();
        var grid = Grid(world);
        Assert.That(grid.Find(Inland, Island, RouteOver.Land), Is.Null);
        var watch = Stopwatch.StartNew();
        var way = SeaRoutes.Find(grid, Inland, Port, RouteOver.Water, Island, 30, 120)!;
        TestContext.Out.WriteLine($"{watch.ElapsedMilliseconds} ms");
        double Length(List<RoutePoint> points) => LandRoutes.LengthKm(points, grid.RadiusM);
        TestContext.Out.WriteLine(FormattableString.Invariant($"march {Length(way.Approach):0} km to {way.Approach[^1]}, fetch {Length(way.Fetch):0} km, sea {Length(way.Sea):0} km to {way.Sea[^1]}, ashore {Length(way.Ashore):0} km"));
        Assert.Multiple(() =>
        {
            Assert.That((way.Approach[0], way.Fetch[0], way.Ashore[^1]), Is.EqualTo((Inland, Port, Island)));
            Assert.That(way.Fetch[^1], Is.EqualTo(way.Approach[^1]));
            Assert.That(way.Sea[0], Is.EqualTo(way.Approach[^1]));
            Assert.That(way.Ashore[0], Is.EqualTo(way.Sea[^1]));
            foreach (var shore in new[] { way.Sea[0], way.Sea[^1] })
                Assert.That(grid.IsLand(shore), Is.True, "a shore is dry");
            Assert.That(Length(way.Sea), Is.InRange(300, 1200));
        });
        // Over the sea nothing but water, and on land none: no two looks in a row, since narrow water has a ford.
        int InARow(List<RoutePoint> points, Func<RoutePoint, bool> wrong)
        {
            int most = 0, run = 0;
            for (double km = 0; km < Length(points); km += 10)
                most = Math.Max(most, run = wrong(LandRoutes.At(points, km, grid.RadiusM)) ? run + 1 : 0);
            return most;
        }
        Assert.That(InARow(way.Sea, p => !grid.IsSea(p)), Is.LessThan(4));
        Assert.That(InARow(way.Ashore, grid.IsSea), Is.LessThan(4));
        Assert.That(InARow(way.Approach, grid.IsSea), Is.LessThan(4));
        var again = SeaRoutes.Find(Grid(world), Inland, Port, RouteOver.Water, Island, 30, 120)!;
        Assert.That(JsonConvert.SerializeObject(again), Is.EqualTo(JsonConvert.SerializeObject(way)), "the same way again");
    }

    [Test]
    public void AnArmy_IsFetched_TakenAcross_PutAshore_AndMarchesOn()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        int people = Living(army), soldiers = GroundArmyUpkeep.SoldiersIn(Db(army).Groups, world.Game.StartingGameData);
        var watch = Stopwatch.StartNew();
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        TestContext.Out.WriteLine($"ordered in {watch.ElapsedMilliseconds} ms");
        Assert.That((Db(army).Crossing!.FlotillaId, Db(flotilla).ServesId, Db(army).Aboard, Db(army).Marching), Is.EqualTo((flotilla.Id, army.Id, false, true)));

        RunUntil(world, () => Db(army).Aboard);
        Assert.That(Db(flotilla).Marching, Is.True, "it sails at once");
        Assert.That(SeaTransports.CargoOf(flotilla), Is.EqualTo(army));
        world.Run(TimeSpan.FromHours(12));
        Assert.That(Km(army, At(world, army), At(world, flotilla)), Is.LessThan(0.001), "it is where the flotilla is");
        Assert.That(Grid(world).IsSea(At(world, army)), Is.True);

        RunUntil(world, () => !Db(army).Aboard);
        var coast = At(world, flotilla);
        Assert.That((Db(army).Crossing, Db(flotilla).ServesId, Db(flotilla).Marching, Db(army).Marching), Is.EqualTo(((SeaCrossing?)null, -1, false, true)));
        RunUntil(world, () => !Db(army).Marching);
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));
        Assert.That(At(world, flotilla), Is.EqualTo(coast), "the flotilla stays free at the coast");
        Assert.That((Living(army), GroundArmyUpkeep.SoldiersIn(Db(army).Groups, world.Game.StartingGameData)), Is.EqualTo((people, soldiers)));
    }

    [Test]
    public void Embarked_SavedAndLoaded_ItGoesOnTheSame()
    {
        string Rest(ArmyTests.World world)
        {
            world.Run(TimeSpan.FromDays(25), 5);
            return JsonConvert.SerializeObject(new[] { "Expedition", "Flotilla" }.Select(n => Db(world.Army(n))).Select(a => new { a.Route, a.RouteStarted, a.Groups, a.Crossing, a.ServesId, a.Posture }));
        }
        var world = Load();
        var (army, _) = Pair(world);
        Assert.That(GroundArmies.March(army, Island), Is.True);
        var waiting = ArmyTests.Save(world.Game);
        RunUntil(world, () => Db(army).Aboard);
        world.Run(TimeSpan.FromHours(6));
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        var its = Db(loaded.Army("Expedition"));
        Assert.That(JsonConvert.SerializeObject(its.Crossing), Is.EqualTo(JsonConvert.SerializeObject(Db(army).Crossing)));
        Assert.That((its.Aboard, Db(loaded.Army("Flotilla")).ServesId), Is.EqualTo((true, loaded.Army("Expedition").Id)));
        Assert.That(JsonConvert.SerializeObject(((ArmyDB)its.Clone()).Crossing), Is.EqualTo(JsonConvert.SerializeObject(its.Crossing)));
        string rest = Rest(world);
        Assert.That(Rest(loaded), Is.EqualTo(rest), "saved at sea");
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));

        var before = new ArmyTests.World(waiting);
        before.Run(world.Now - before.Now, 10);
        Assert.That(At(before, before.Army("Expedition")), Is.EqualTo(At(world, army)), "saved before they met");
    }
}
