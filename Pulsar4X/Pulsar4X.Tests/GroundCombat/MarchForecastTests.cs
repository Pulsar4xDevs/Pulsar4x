using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the player is told of a march before it is ordered, against what comes of it when it is.</summary>
[TestFixture]
[NonParallelizable]
public class MarchForecastTests
{
    /// <summary>The world of <see cref="ArmyTests"/> with the paces, fuel and food of the game data. "Blue north" is 111 km from Red's home, within the range of tanks, and "Blue home" 670 km, beyond it.</summary>
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void TheWorld()
    {
        var world = new ArmyTests.World(ArmyTests.NewWorld(marchKmPerDay: null));
        ColonySites.Place(world.Colony("Blue north"), 2, 19);
        _start = ArmyTests.Save(world.Game);
    }

    static ArmyDB Db(Entity army) => army.Need<ArmyDB>();

    static Entity Raise(ArmyTests.World world, TimeSpan muster, params (string Group, int Count)[] groups)
    {
        world.Game.Settings.FreeArmies = true;
        return GroundArmies.Raise(world.Colony("Red home"), "Red army", groups.ToDictionary(g => g.Group, g => g.Count), ArmyPosture.Defend, muster);
    }

    static string State(ArmyTests.World world, Entity army)
        => JsonConvert.SerializeObject(new { Db(army).Groups, Db(army).Route, Db(army).RouteStarted, Db(army).KmPerDay, Db(army).FuelPaidKm, Db(army).FedAt, Db(army).NextEvent, Db(army).GoesOnTo, Db(army).ReadyAt, Db(army).Crossing,
            Fuel = ArmyRaising.StockKg(world.Colony("Red home"), GroundArmyUpkeep.CampaignFuelId) });

    static void Tell(GroundMarchForecast march)
    {
        var (_, line, more) = MarchForecasts.Text(march);
        TestContext.Out.WriteLine($"{line}\n{more}\n{MarchForecasts.Details(march)}\n");
    }

    /// <summary>Looks ahead, sees that this changed nothing, gives the order, and waits until the army is there.</summary>
    static GroundMarchForecast LooksAndGoes(ArmyTests.World world, Entity army, string to)
    {
        string before = State(world, army);
        var watch = Stopwatch.StartNew();
        var march = MarchForecast.Of(army, world.Colony(to));
        TestContext.Out.WriteLine($"{watch.ElapsedMilliseconds} ms");
        Tell(march);
        Assert.That(State(world, army), Is.EqualTo(before), "a look changes nothing");
        Assert.That(march.Refusal, Is.Empty);
        Assert.That(GroundArmies.Order(army, GroundArmies.SiteOf(world.Colony(to))!.Value), Is.Null);
        world.Run(march.Arrives.AddHours(6) - world.Now, 4);
        Assert.That(Db(army).Marching, Is.False);
        Assert.That(Db(army).RouteStarted, Is.EqualTo(march.Arrives).Within(TimeSpan.FromMinutes(2)), "there when it was said");
        return march;
    }

    [Test]
    public void ATankSquad_GetsToANearPlace_OnItsFuel()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("tank-squad", 1));
        var march = LooksAndGoes(world, army, "Blue north");
        Assert.That((march.DryAfterKm, march.FoodEnds, march.GoalIsYours, march.RefilledAt), Is.EqualTo(((double?)null, (DateTime?)null, false, "Red home")));
        Assert.That(march.Km, Is.EqualTo(111).Within(5));
        double left = Db(army).Groups.Sum(g => g.Ammo[ClashRunner.Fuel]) / (3 * world.Game.GroundCombat.Runner.PieceOf("tank").FuelKgPerKm);
        Assert.That(march.RangeLeftKm, Is.EqualTo(left).Within(1));
        var (colour, line, more) = MarchForecasts.Text(march);
        Assert.That(colour, Is.EqualTo(Kit.Success));
        Assert.That(line, Does.StartWith("Arrives in about ").And.EndWith($", {march.Km:N0} km."));
        Assert.That(more, Is.EqualTo("The fuel lasts. Food and water last. No refill at Blue north (not yours)."));
    }

    [Test]
    public void WhenTheFuelRunsOut_ItSaysAfterHowFar_AndHowLongItCrawls()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("tank-squad", 1));
        var march = LooksAndGoes(world, army, "Blue home");
        double range = 500 / world.Game.GroundCombat.Runner.PieceOf("tank").FuelKgPerKm;
        Assert.That(march.RangeKm, Is.EqualTo(range).Within(1));
        // Its day comes 27 minutes after it has set out: it is still near enough to be filled up again.
        Assert.That(march.DryAfterKm, Is.InRange(range + 5, range + GroundArmies.RulesOf(world.Game).ColonyReachKm));
        Assert.That(MarchForecasts.Details(march), Does.Contain("fills it up once more"));
        Assert.That(march.CrawlKm, Is.EqualTo(march.Km - march.DryAfterKm!.Value).Within(1));
        Assert.That(march.Crawl.TotalDays, Is.GreaterThanOrEqualTo(march.CrawlKm / 35 - 0.1));
        Assert.That((march.Crawl - march.Delay).TotalDays, Is.InRange(0.5, 2), "what it would take to drive that far");
        var (colour, line, more) = MarchForecasts.Text(march);
        Assert.That(colour, Is.EqualTo(Kit.Warning));
        Assert.That(line, Does.StartWith($"Out of fuel after {march.DryAfterKm:N0} of {march.Km:N0} km. Crawling the rest takes about "));
        Assert.That(more, Does.Contain("with enough fuel").And.Contain("Food and water run out after about"));
    }

    [Test]
    public void TankersCount()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("tank-squad", 1), ("fuel-column", 1));
        var march = LooksAndGoes(world, army, "Blue home");
        Assert.That(march.TankerKg, Is.EqualTo(4000));
        // They burn some themselves, and it is no further than that.
        Assert.That(march.DryAfterKm ?? march.Km, Is.GreaterThan(400));
    }

    [Test]
    public void OnFoot_ItNeedsNoFuel_AndTheFoodRunsOut()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("rifle-section", 2));
        var march = MarchForecast.Of(army, world.Colony("Blue home"));
        Tell(march);
        Assert.That((march.RangeKm, march.DryAfterKm), Is.EqualTo(((double?)null, (double?)null)));
        Assert.That((march.FoodEnds!.Value - march.SuppliesEnd!.Value).TotalDays, Is.EqualTo(GroundArmies.RulesOf(world.Game).RationDays).Within(0.01));
        var (colour, line, more) = MarchForecasts.Text(march);
        Assert.That((colour, more), Is.EqualTo((Kit.Warning, "No refill at Blue home (not yours).")));
        Assert.That(line, Does.EndWith("km. Food and water run out after about 3 days."));
        Assert.That(GroundArmies.Order(army, GroundArmies.SiteOf(world.Colony("Blue home"))!.Value), Is.Null);
        world.Run(march.FoodEnds.Value.AddHours(-1) - world.Now);
        Assert.That(Db(army).Groups.All(g => g.Morale == 100), Is.True);
        world.Run(TimeSpan.FromDays(1.1));
        Assert.That(Db(army).Groups.All(g => g.Morale < 100), Is.True);
    }

    [Test]
    public void WhileItMusters_ItCountsFromNow()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, TimeSpan.FromDays(3), ("tank-squad", 1));
        var march = LooksAndGoes(world, army, "Blue home");
        Assert.That((march.Leaves - march.AsOf).TotalDays, Is.EqualTo(3).Within(0.01));
        Assert.That(MarchForecasts.Details(march), Does.StartWith("Sets out when it is ready on "));
    }

    [Test]
    public void EmptyTanks_AreFilledFromTheColony_AsFarAsItsStockGoes()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("tank-squad", 1));
        world.Game.Settings.FreeArmies = false;
        var home = world.Colony("Red home");
        Db(army).Groups = Db(army).Groups.Select(g => GroundFuel.With(g, ClashRunner.Fuel, 0)).ToList();
        var fuel = world.Game.Factions[home.FactionOwnerID].Need<Pulsar4X.Factions.FactionInfoDB>().Data.CargoGoods.GetAny(GroundArmyUpkeep.CampaignFuelId)!;
        GroundArmyUpkeep.DrawByGoodId(home, GroundArmyUpkeep.CampaignFuelId, ArmyRaising.StockKg(home, GroundArmyUpkeep.CampaignFuelId));
        var dry = MarchForecast.Of(army, world.Colony("Blue north"));
        Tell(dry);
        Assert.That((dry.TankShare, dry.DryAfterKm, dry.RangeKm), Is.EqualTo((0.0, (double?)0, (double?)0)));
        Assert.That(MarchForecasts.Text(dry).Line, Does.StartWith("No fuel for the "));
        Pulsar4X.Storage.CargoTransferProcessor.AddRemoveCargoMass(home, fuel, 10_000);
        Assume.That(ArmyRaising.StockKg(home, GroundArmyUpkeep.CampaignFuelId), Is.GreaterThan(1500));
        var filled = LooksAndGoes(world, army, "Blue north");
        Assert.That((filled.TankShare, filled.DryAfterKm), Is.EqualTo((1.0, (double?)null)));
    }

    [Test]
    public void ThroughTheApi_OnlyForOnesOwnArmies_AndNothingIsToldOfEnemies()
    {
        var world = new ArmyTests.World(_start);
        var army = Raise(world, default, ("tank-squad", 1));
        using var server = new EngineGameServer(world.Game);
        int red = world.Colony("Red home").FactionOwnerID, blue = world.Colony("Blue home").FactionOwnerID, goal = world.Colony("Blue home").Id;
        PlayerSession As(int faction) => server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction }).Session!;
        var before = server.PreviewMarch(As(red), army.Id, goal);
        Assert.That(server.PreviewMarch(As(blue), army.Id, goal).Refusal, Does.Contain("no such army of yours"));
        Assert.That(server.PreviewMarch(As(red), army.Id, world.Colony("Red home").Id).There, Is.True);
        // One in the middle of the road.
        GroundArmies.Place(blue, GroundArmies.BodyOf(army), new RoutePoint(2, 21), "Ambush", new Dictionary<string, int> { ["tank-squad"] = 3 }, ArmyPosture.Defend);
        Assert.That(server.PreviewMarch(As(red), army.Id, goal), Is.EqualTo(before));
    }

    /// <summary>Its pictures go to the folder in the parameter MarchPictures.</summary>
    [Test]
    public void ThePanel_ShowsTheForecast_AndDoesNotWaitForIt()
    {
        var world = new ArmyTests.World(_start);
        var armies = new[] { ("Tanks", "tank-squad", 1), ("Riflemen", "rifle-section", 4) }.Select(a =>
        {
            world.Game.Settings.FreeArmies = true;
            return GroundArmies.Raise(world.Colony("Red home"), a.Item1, new Dictionary<string, int> { [a.Item2] = a.Item3 }, ArmyPosture.Defend);
        }).ToList();
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1500, 1100);
        FunctionBar.GetInstance().SetActive();
        var window = GroundForcesWindow.GetInstance();
        var goals = (Dictionary<int, int>)typeof(GroundForcesWindow).GetField("_goals", HeadlessClient.Any)!.GetValue(window)!;
        var marches = (MarchForecasts)typeof(GroundForcesWindow).GetField("_marches", HeadlessClient.Any)!.GetValue(window)!;
        void Look(string to, string picture)
        {
            int goal = world.Colony(to).Id;
            foreach (var army in armies)
                goals[army.Id] = goal;
            GroundForcesSource.Refresh();
            window.Open(GroundForcesWindow.View.Overview);
            screen.Frame();
            var views = GroundForcesSource.Get(screen.Client).Armies;
            var watch = Stopwatch.StartNew();
            while (views.Any(v => marches.Get(screen.Client, v, goal) == null) && watch.ElapsedMilliseconds < 20000)
                Thread.Sleep(10);
            Assert.That(views.All(v => marches.Get(screen.Client, v, goal) is { Refusal: "" }), Is.True);
            var known = marches.Get(screen.Client, views[0], goal);
            screen.Frame(4);
            Assert.That(marches.Get(screen.Client, views[0], goal), Is.SameAs(known), "it is not worked out for every frame");
            if (TestContext.Parameters["MarchPictures"] is { } folder)
                screen.Save(System.IO.Path.Combine(folder, picture + ".png"));
        }
        Look("Blue north", "march-near");
        Look("Blue home", "march-far");
    }

    /// <summary>Ten men with 8 kg each, who need 40 kg a day on foot.</summary>
    [Test]
    public void Rations_PutTheHungerOff_AndAreTold()
    {
        var world = new ArmyTests.World(_start);
        string? fed = GroundDesigner.Save(world.Game, world.Colony("Red home").FactionOwnerID, new GroundDesignSpec("Fed rifleman", "species-human", new[] { "helmet", "uniform", "rifle", "ration-pack" }, 10), out string problem);
        Assert.That(problem, Is.Empty);
        var plain = MarchForecast.Of(Raise(world, default, ("rifle-section", 1)), world.Colony("Blue home"));
        var march = MarchForecast.Of(Raise(world, default, (fed!, 1)), world.Colony("Blue home"));
        Tell(march);
        Assert.That((plain.RationsKg, march.RationsKg), Is.EqualTo((0.0, 80.0)));
        Assert.That((march.SuppliesEnd!.Value - plain.SuppliesEnd!.Value).TotalDays, Is.EqualTo(2).Within(0.05));
        Assert.That((march.FoodEnds!.Value - plain.FoodEnds!.Value).TotalDays, Is.EqualTo(2).Within(0.05));
        Assert.That(MarchForecasts.Text(march).Line, Does.EndWith("km. Food and water run out after about 5 days."));
        Assert.That(MarchForecasts.Details(march), Does.Contain("It sets out with 80 kg of rations.").And.Contain("Its rations and supplies of food and water last until "));
    }
}
