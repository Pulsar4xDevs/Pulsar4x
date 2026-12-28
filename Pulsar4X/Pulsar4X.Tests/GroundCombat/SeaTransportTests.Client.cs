using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the player orders and is told about armies that cross the sea.</summary>
public partial class SeaTransportTests
{
    [Test]
    public void ThroughTheApi_TheCrossingIsOrdered_Told_AndCancelled()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        int red = army.FactionOwnerID, island = world.Colony("Blue home").Id, port = world.Colony("Red home").Id;
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = red }).Session!;
        GroundArmyView View(string name) => server.GetGroundForces(session).Armies.Single(a => a.Name == name);
        string? Send(GameCommand command) => server.SubmitCommand(session, command) is { Accepted: false } no ? no.RejectionReason : null;
        void Told(string name, string ferry, params string[] doing)
        {
            var view = View(name);
            TestContext.Out.WriteLine($"{name}: [{view.Ferry}] it {view.Doing}");
            Assert.That(view.Ferry, Is.EqualTo(ferry));
            foreach (string part in doing)
                Assert.That(view.Doing, Does.Contain(part));
        }

        var before = View("Expedition");
        Assert.That((before.SeaSeats, before.Flotillas.Single().Name, before.Flotillas.Single().Seats, before.Flotillas.Single().DeckKg, before.Flotillas.Single().Refusal), Is.EqualTo((60, "Flotilla", 120, 160000.0, "")));
        Assert.That(before.SeaDeckKg, Is.GreaterThan(90000));
        Assert.That((View("Flotilla").DeckKg, View("Flotilla").Seats, View("Flotilla").Flotillas.Count), Is.EqualTo((160000.0, 120, 0)));
        var ship = server.GetGroundForces(session).Designs.Single(d => d.Id == "landing-ship");
        Assert.That((ship.Seats, ship.DeckKg), Is.EqualTo((30, 40000.0)));

        Assert.That(Send(new MarchArmyCommand(army.Id, island)), Is.Null);
        Told("Expedition", "", "marches to the shore", "Flotilla", "on its way to Blue home");
        Told("Flotilla", "Fetching Expedition", "goes to fetch Expedition");
        Assert.That(View("Expedition").FlotillaId, Is.EqualTo(flotilla.Id));
        Assert.That(Send(new LeaveFlotillaCommand(army.Id)), Is.Null);
        Told("Expedition", "", "stands at");
        Told("Flotilla", "", "stands at");
        Assert.That(Send(new LeaveFlotillaCommand(army.Id)), Does.Contain("not aboard"));
        Assert.That(Send(new BoardFlotillaCommand(army.Id, army.Id)), Is.Not.Null);
        Assert.That(Send(new BoardFlotillaCommand(army.Id, port)), Is.Not.Null);

        Assert.That(Send(new BoardFlotillaCommand(army.Id, flotilla.Id)), Is.Null);
        RunUntil(world, () => Boards(army));
        world.Run(Db(army).Crossing!.Done!.Value.AddMinutes(-125) - world.Now);
        Told("Expedition", "Boarding Flotilla, 2 h 5 min left", "is going aboard Flotilla at", "2 h 5 min left, done on");
        Told("Flotilla", "Loading Expedition, 2 h 5 min left", "is loading Expedition at", "2 h 5 min left, done on");
        Assert.That((View("Expedition").BoardingEnds, View("Flotilla").BoardingEnds), Is.EqualTo((Db(army).Crossing!.Done, Db(army).Crossing!.Done)));
        Assert.That(ArmyMarks.Label(View("Expedition")), Is.EqualTo("Expedition (Boarding Flotilla, 2 h 5 min left)"));
        RunUntil(world, () => Db(army).Aboard);
        Assert.That(ArmyMarks.Label(View("Expedition")), Is.EqualTo("Expedition"));
        Told("Expedition", "Aboard Flotilla", "is aboard Flotilla", "waits for orders");
        Told("Flotilla", "Ferrying Expedition", "has Expedition aboard");
        Assert.That((View("Expedition").NoLanding, View("Flotilla").HasArmyAboard), Is.EqualTo(("", true)));
        Assert.That(Send(new DisbandArmyCommand(army.Id)), Does.Contain("go ashore first"));
        Assert.That(Send(new DisbandArmyCommand(flotilla.Id)), Does.Contain("go ashore first"));

        Assert.That(Send(new MarchArmyCommand(army.Id, island)), Is.Null);
        world.Run(TimeSpan.FromHours(8));
        Told("Expedition", "Aboard Flotilla", "on its way to Blue home", "begins to go ashore on");
        Told("Flotilla", "Ferrying Expedition", "takes Expedition across the sea");
        Assert.That(View("Expedition").NoLanding, Does.Contain("at sea"));
        Assert.That(Send(new LeaveFlotillaCommand(army.Id)), Does.Contain("at sea"));

        RunUntil(world, () => Lands(army));
        world.Run(Db(army).Crossing!.Done!.Value.AddMinutes(-40) - world.Now);
        Told("Expedition", "Going ashore from Flotilla, 40 min left", "is going ashore from Flotilla at", "40 min left, done on", "Then it marches to Blue home");
        Told("Flotilla", "Landing Expedition, 40 min left", "is landing Expedition at", "Then Expedition marches to Blue home");
        Assert.That(View("Expedition").NoLanding, Does.Contain("going ashore already"));
    }

    [Test]
    public void ThePanel_ShowsTheCrossing_AndWhatAFlotillaCarries()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        using var screen = new HeadlessClient(world.Game, army.FactionOwnerID, 1500, 1100);
        var window = GroundForcesWindow.GetInstance();
        FunctionBar.GetInstance().SetActive();
        void Look(GroundForcesWindow.View view, string picture)
        {
            GroundForcesSource.Refresh();
            window.Open(view);
            screen.Frame(4);
            if (TestContext.Parameters["SeaPictures"] is { } folder)
                screen.Save(System.IO.Path.Combine(folder, picture + ".png"));
        }
        Look(GroundForcesWindow.View.Overview, "free");
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        Look(GroundForcesWindow.View.Overview, "fetched");
        RunUntil(world, () => Boards(army));
        Look(GroundForcesWindow.View.Overview, "boarding");
        Look(GroundForcesWindow.View.Map, "map-boarding");
        RunUntil(world, () => Db(army).Aboard);
        world.Run(TimeSpan.FromHours(6));
        Look(GroundForcesWindow.View.Overview, "aboard");
        Look(GroundForcesWindow.View.Map, "map");
        Look(GroundForcesWindow.View.Raise, "raise");
        Look(GroundForcesWindow.View.Formations, "formations");

        var forces = screen.Client.GetGroundForces();
        var formation = forces.Formations.Single(f => f.Id == "transport-flotilla");
        string carries = GroundFormationBuilder.Carries(forces, formation.AllGroups.Select(g => (forces.GroupDesigns.Single(d => d.Id == g.Key), (long)g.Value)));
        Assert.That(carries, Is.EqualTo("Takes across the sea: 120 soldiers in seats and 160.0 t of vehicles and guns on its vehicle decks."));
        Assert.That(GroundFormationBuilder.Carries(forces, new Dictionary<string, long> { ["rifle-soldier"] = 5 }), Is.Empty);
        Assert.That(flotilla.IsValid, Is.True);
    }
}
