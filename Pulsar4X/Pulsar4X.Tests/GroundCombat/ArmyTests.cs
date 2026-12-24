using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Armies and their battles in a running game: marching, meeting, supply, and acceptance tests D5 and D6. Three colonies stand on the
/// quickstart's Earth: Red's, and two of Blue's, at least 500 km from each other.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ArmyTests
{
    /// <summary>In the middle of Africa.</summary>
    static readonly RoutePoint RedSite = new(2, 18), BlueSite = new(2, 24), NorthSite = new(8.5, 21);

    static readonly Dictionary<string, int> TestForce = new() { ["rifle-section"] = 6, ["tank-squad"] = 3, ["anti-tank-gun-team"] = 2, ["supply-column"] = 1 };

    /// <summary>The game before any army is raised, saved: every test loads its own.</summary>
    byte[] _start = Array.Empty<byte>();

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    [OneTimeSetUp]
    public void ThreeColonies()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        var (game, red) = (created.game, created.faction);
        var home = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == red.Id);
        ColonySites.Place(home, RedSite.LatitudeDeg, RedSite.LongitudeDeg);
        home.GetDataBlob<NameDB>().SetName(red.Id, "Red home");
        var blue = FactionFactory.CreateBasicFaction(game, "Blue", "BLU", 0);
        foreach (var (site, name) in new[] { (BlueSite, "Blue home"), (NorthSite, "Blue north") })
        {
            var colony = ColonyFactory.CreateColony(blue, red.GetDataBlob<FactionInfoDB>().Species[0], home.GetDataBlob<ColonyInfoDB>().PlanetEntity, 1000);
            ColonySites.Place(colony, site.LatitudeDeg, site.LongitudeDeg);
            colony.GetDataBlob<NameDB>().SetName(blue.Id, name);
        }
        _start = Save(game);
    }

    /// <summary>One loaded copy of the game, and what the tests look at in it.</summary>
    sealed class World
    {
        public Game Game { get; }
        public World(byte[] save)
        {
            Game = Game.Load(new MemoryStream(save));
            Game.Settings.EnforceSingleThread = true;
        }

        public Entity Colony(string name) => Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.GetDataBlob<NameDB>().GetName(c.FactionOwnerID) == name);
        public Entity Raise(string colony, string name, ArmyPosture posture) => GroundArmies.Raise(Colony(colony), name, TestForce, posture);
        public Entity Army(string name) => Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single(a => a.GetDataBlob<NameDB>().DefaultName == name);
        public List<GroundBattle> Battles => Colony("Red home").Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().OrderBy(e => e.Id).Select(e => e.GetDataBlob<GroundBattleDB>().Battle).ToList();
        public DateTime Now => Colony("Red home").Manager.StarSysDateTime;

        public void Run(TimeSpan time, int steps = 1)
        {
            for (int i = 0; i < steps; i++)
            {
                Game.TimePulse.TimeStep(Game.TimePulse.GameGlobalDateTime + time / steps);
                Assert.That(Game.TimePulse.LastFault, Is.Null, "the clock runs without a fault");
            }
        }

        /// <summary>Everything the battles have written down, and where every army is and what is left of it.</summary>
        public string Record => JsonConvert.SerializeObject(new
        {
            Battles,
            Armies = Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().OrderBy(a => a.Id)
                .Select(a => a.GetDataBlob<ArmyDB>()).Select(a => new { a.Route, a.RouteStarted, a.Posture, a.Groups, a.BattleId, a.NoContactBefore }),
        });

        /// <summary>Red marches on Blue's home, where a Blue army goes out to meet him, and a second one comes down from the north.</summary>
        public World War()
        {
            Assert.That(GroundArmies.March(Raise("Red home", "Red army", ArmyPosture.Attack), BlueSite), Is.True);
            Assert.That(GroundArmies.March(Raise("Blue home", "Blue army", ArmyPosture.Attack), RedSite), Is.True);
            Assert.That(GroundArmies.March(Raise("Blue north", "Blue relief", ArmyPosture.Attack), new RoutePoint(2, 21)), Is.True);
            return this;
        }
    }

    [Test]
    public void ARouteGoesStraightOverLand_AndRoundTheSea()
    {
        var world = new World(_start);
        var body = world.Colony("Red home").GetDataBlob<ColonyInfoDB>().PlanetEntity;
        var surface = BodySurfaces.SurfaceFor(body);
        var rules = world.Game.GroundCombat.Rules;
        double radius = surface.Params.RadiusM;
        Assert.That(LandRoutes.Find(surface, RedSite, BlueSite, rules), Is.EqualTo(new[] { RedSite, BlueSite }), "nothing in the way");
        Assert.That(LandRoutes.DistanceKm(RedSite, BlueSite, radius), Is.InRange(500, 800));

        // From the coast of Ghana to that of Gabon, round the Gulf of Guinea.
        RoutePoint west = new(7, -1), south = new(-1, 11);
        var route = LandRoutes.Find(surface, west, south, rules)!;
        Assert.That((route[0], route[^1]), Is.EqualTo((west, south)));
        double km = LandRoutes.LengthKm(route, radius), direct = LandRoutes.DistanceKm(west, south, radius);
        TestContext.Out.WriteLine($"{direct:0} km direct, {km:0} km over land: {string.Join(" ", route.Select(p => $"({p.LatitudeDeg:0.0}, {p.LongitudeDeg:0.0})"))}");
        Assert.That(route, Has.Count.GreaterThan(2));
        Assert.That(km, Is.InRange(direct * 1.02, direct * 1.6));
        for (double at = 50; at < km - 50; at += 25)
        {
            var place = LandRoutes.At(route, at, radius);
            Assert.That(surface.Sample(place.LatitudeDeg, place.LongitudeDeg).Kind, Is.Not.EqualTo(SurfaceKind.Ocean), $"dry after {at} km");
        }
        Assert.That(LandRoutes.Find(surface, west, new RoutePoint(-19, 46.5), rules), Is.Null, "no land joins Africa and Madagascar");
    }

    [Test]
    public void AnArmyMarches300KmADay_AndArrivesToTheSecond()
    {
        var world = new World(_start);
        var army = world.Raise("Red home", "Red army", ArmyPosture.Defend);
        var db = army.GetDataBlob<ArmyDB>();
        var body = army.GetDataBlob<PositionDB>().Parent!;
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        double radius = body.GetDataBlob<MassVolumeDB>().RadiusInM, km = LandRoutes.DistanceKm(RedSite, BlueSite, radius);
        var arrives = db.RouteStarted.AddSeconds(Math.Ceiling(km / 300 * 86400));

        world.Run(TimeSpan.FromDays(1));
        Pulsar4X.Orbital.Vector3 here = army.GetDataBlob<PositionDB>().RelativePosition, home = world.Colony("Red home").GetDataBlob<PositionDB>().RelativePosition;
        double marched = Math.Acos(Pulsar4X.Orbital.Vector3.Dot(here, home) / here.Length() / home.Length()) * radius / 1000;
        Assert.That(marched, Is.EqualTo(300).Within(15), "its position on the map is brought up to date with the colonies'");

        world.Run(TimeSpan.FromDays(3));
        Assert.That(db.Marching, Is.False);
        Assert.That(db.RouteStarted, Is.EqualTo(arrives), "it has stood there since the very second of its arrival");
    }

    [Test]
    public void ArmiesMeetHalfWay_FightForDays_AndTheReliefComesInFromItsOwnSide()
    {
        var world = new World(_start).War();
        world.Run(TimeSpan.FromDays(10));
        var battle = world.Battles[0];
        TestContext.Out.WriteLine(BattleLog.Write(battle, world.Game.StartingGameData));
        double km = LandRoutes.DistanceKm(RedSite, BlueSite, BodySurfaces.SurfaceFor(world.Colony("Red home").GetDataBlob<ColonyInfoDB>().PlanetEntity).Params.RadiusM);
        var met = battle.Armies[0].Arrives;
        Assert.That((met - battle.Armies[1].Arrives).TotalSeconds, Is.Zero);
        Assert.That(battle.Reports, Is.Not.Empty);
        // Both march 300 km a day, and meet when 5 km are left.
        double days = (km - 5) / 600;
        TestContext.Out.WriteLine($"{km:0} km apart, {days:0.00} days to meet");
        Assert.That(battle.Armies.Take(2).Select(a => Math.Round(((a.FromDeg % 360) + 360) % 360 / 10) * 10 % 360), Is.EquivalentTo(new[] { 180.0, 0.0 }), "Red from the west, Blue from the east");
        var relief = battle.Armies.Single(a => a.Name == "Blue relief");
        Assert.That(relief.Side, Is.EqualTo(battle.Armies.Single(a => a.Name == "Blue army").Side));
        Assert.That(relief.FromDeg, Is.EqualTo(90).Within(10), "from the north");
        Assert.That(battle.Over, Is.True);
        Assert.That(world.Game.Factions.Values.Single(f => f.GetDataBlob<NameDB>().DefaultName == "Blue").GetDataBlob<FactionInfoDB>().EventLog, Is.Not.Null);
    }

    [Test]
    public void AnArmyAcrossTheRoadHome_CutsTheSupplies_AndTheBeatenGoHome()
    {
        var world = new World(_start);
        var red = world.Raise("Red home", "Red army", ArmyPosture.Attack);
        GroundArmies.March(red, BlueSite);
        GroundArmies.March(world.Raise("Blue home", "Blue army", ArmyPosture.Attack), RedSite);
        // 200 km behind the battle, where it arrives on the third day.
        Assert.That(GroundArmies.March(world.Raise("Blue north", "Blue raiders", ArmyPosture.Defend), new RoutePoint(2, 19)), Is.True);
        world.Run(TimeSpan.FromDays(3));
        Assert.That(world.Army("Blue raiders").GetDataBlob<ArmyDB>().Marching, Is.False);
        var raiders = world.Army("Blue raiders").GetDataBlob<ArmyDB>().RouteStarted;
        var battle = world.Battles.Single();
        for (int i = 0; i < 40 && !battle.Over; i++)
            world.Run(TimeSpan.FromHours(6));
        var nights = battle.Notes.Where(n => n.Text.StartsWith("Red army") && n.Text.Contains("supply route", StringComparison.OrdinalIgnoreCase)).ToList();
        TestContext.Out.WriteLine(BattleLog.Write(battle, world.Game.StartingGameData));
        Assert.That(nights[0].Text, Does.Contain("supply route open"));
        Assert.That(battle.Armies, Has.Count.EqualTo(2), "the raiders keep out of the battle");
        Assert.That(nights.Where(n => n.At > raiders), Is.Not.Empty);
        foreach (var night in nights)
            Assert.That(night.Text.Contains("SUPPLY ROUTE CUT"), Is.EqualTo(night.At > raiders), night.Text);

        Assert.That(battle.Over, Is.True);
        Assert.That(battle.SideNames[battle.Winner!.Value], Is.EqualTo("Blue"));
        ArmyDB beaten = red.GetDataBlob<ArmyDB>(), victor = world.Army("Blue army").GetDataBlob<ArmyDB>();
        Assert.That((beaten.BattleId, beaten.Posture, beaten.Route[^1]), Is.EqualTo((-1, ArmyPosture.Withdraw, RedSite)), "the beaten army is on its way home");
        Assert.That(beaten.Groups, Is.Not.Empty);
        Assert.That((victor.BattleId, victor.Posture, victor.Route[^1]), Is.EqualTo((-1, ArmyPosture.Attack, RedSite)), "and the victor goes on to where it was going");
    }

    [Test]
    public void D6_OneTenDayJump_IsTenOneDaySteps()
    {
        var war = SaveAfter(_start, w => w.War());
        string jump = RecordAfter(war, w => w.Run(TimeSpan.FromDays(10))), steps = RecordAfter(war, w => w.Run(TimeSpan.FromDays(10), 10));
        Assert.That(jump.Split("\"ClashIndex\"").Length, Is.GreaterThan(3), "it was a war of several clashes");
        SameRecord(steps, jump);
    }

    // A whole game is large: these let each go before the next is loaded.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static byte[] SaveAfter(byte[] save, Action<World> what)
    {
        var world = new World(save);
        what(world);
        return Save(world.Game);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string RecordAfter(byte[] save, Action<World> what)
    {
        var world = new World(save);
        what(world);
        return world.Record;
    }

    [Test]
    public void D5_SavingBetweenClashes_AndInAWindow_ChangesNothing()
    {
        var war = SaveAfter(_start, w => w.War());
        string unsaved = RecordAfter(war, w => w.Run(TimeSpan.FromHours(120)));
        // The armies meet after 26 and a half hours: on the march, in the first window, at night, in the third window, at night.
        int hours = 0;
        foreach (int until in new[] { 12, 28, 40, 76, 90 })
        {
            war = SaveAfter(war, w => w.Run(TimeSpan.FromHours(until - hours)));
            hours = until;
        }
        string saved = RecordAfter(war, w => w.Run(TimeSpan.FromHours(120 - hours)));
        Assert.That(saved.Split("\"ClashIndex\"").Length, Is.GreaterThan(3), "it was a war of several clashes");
        SameRecord(saved, unsaved);
    }

    /// <summary>The records are some megabytes: a failure shows only where they part.</summary>
    static void SameRecord(string actual, string expected)
    {
        int same = actual.Zip(expected).TakeWhile(c => c.First == c.Second).Count();
        string From(string record) => record.Substring(Math.Max(0, same - 300), Math.Min(600, record.Length - Math.Max(0, same - 300)));
        Assert.That(actual == expected, Is.True, $"they part after {same} of {expected.Length} characters:\n{From(actual)}\nnot\n{From(expected)}");
    }
}
