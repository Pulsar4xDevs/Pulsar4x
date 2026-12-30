using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Orders;
using GameEngine.Engine.Orders;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// A save made after a jump, before the system the ship or fleet left has run its next removal pass (the clock usually
/// pauses on the jump exit), used to fail to load: the departed system still held the transferred entities, and the
/// list that marks them for removal is not saved. Saves go through <see cref="Game.SaveToFile"/> and
/// <see cref="Game.LoadFromFile"/>, the path the game client uses.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpSaveLoadTests
{
    sealed class Run
    {
        public JumpRevealOnTransitTests.Scene S = null!;
        public EngineGameServer Server = null!;
        public PlayerSession Session;
        public Entity Fleet = null!;
        public Game Game => S.Game;
        public Entity Ship => S.Ship;
    }

    static Run Start(bool captain)
    {
        var s = JumpRevealOnTransitTests.Build();
        JumpRevealOnTransitTests.SurveyAndBuild(s);
        if (captain)
        {
            var captainPerson = CommanderFactory.CreateShipCaptain(s.Game);
            s.Ship.Blob<ShipInfoDB>().CommanderID = CommanderFactory.Create(s.Sol, s.Faction, captainPerson).Id;
            captainPerson.AssignedTo = s.Ship.Id;
        }
        var server = new EngineGameServer(s.Game);
        var session = server.Connect(new ConnectRequest { FactionId = s.Faction }).Session;
        var fleet = s.Sol.GetAllEntitiesWithDataBlob<FleetDB>().First(f => f.FactionOwnerID == s.Faction && f.Blob<FleetDB>().Children.Contains(s.Ship));
        s.Game.Settings.EnforceSingleThread = true;
        return new Run { S = s, Server = server, Session = session, Fleet = fleet };
    }

    static void Step(Run r, int hours = 6) =>
        r.Server.SetTimeControl(r.Session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(hours)));

    static void StepUntil(Run r, Func<bool> done, string what, int max = 40)
    {
        for (int i = 0; i < max && !done(); i++)
            Step(r);
        Assert.That(done(), Is.True, what);
    }

    static Entity Find(Game game, int id)
    {
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(id, out var e), Is.True, $"entity {id} exists");
        return e;
    }

    static Entity GateIn(Entity shipOrGate, Game game)
    {
        // The gate in the ship's current system that leads back or onward: any discovered gate of the faction.
        var system = shipOrGate.Manager!;
        return system.GetAllEntitiesWithDataBlob<JumpPointDB>().First(g => g.Blob<JumpPointDB>().IsDiscovered.Contains(shipOrGate.FactionOwnerID) && g.Blob<JumpPointDB>().DestinationId > 0);
    }

    static void Jump(Run r, int targetId, Entity gate, Func<bool> done, string what)
    {
        r.Ship.Blob<PositionDB>().SetParent(gate);
        r.Ship.Blob<PositionDB>().RelativePosition = Pulsar4X.Orbital.Vector3.Zero;
        var result = r.Server.SubmitCommand(r.Session, new JumpCommand(targetId, gate.Id));
        Assert.That(result.Accepted, Is.True, $"{what}: {result.RejectionReason}");
        StepUntil(r, done, what);
    }

    static string TempSave() => Path.Combine(Path.GetTempPath(), "jump-save-" + Guid.NewGuid().ToString("N") + ".sav");

    static Game SaveAndLoad(Game game, bool oldFormat = false)
    {
        string path = TempSave();
        try
        {
            if (oldFormat) Game.SaveToFileKeepingTransferredGhosts(game, path);
            else Game.SaveToFile(game, path);
            return Game.LoadFromFile(path);
        }
        finally { File.Delete(path); }
    }

    static List<EntityManager> Managers(Game game) => game.GlobalManagerDictionary.Values.Distinct().ToList();

    /// <summary>No entity is held by two managers, and every held entity points back at the manager that holds it.</summary>
    static void AssertNoDuplicates(Game game)
    {
        var seen = new Dictionary<int, string>();
        foreach (var m in Managers(game))
            foreach (var e in m.GetAllEntitiesWithDataBlob<NameDB>().Concat(m.GetAllEntitiesWithDataBlob<FleetDB>()).Concat(m.GetAllEntitiesWithDataBlob<PositionDB>()).Distinct())
            {
                Assert.That(seen.ContainsKey(e.Id), Is.False, $"entity {e.Id} is held by {seen.GetValueOrDefault(e.Id)} and {m.ManagerID}");
                seen[e.Id] = m.ManagerID;
                Assert.That(e.Manager, Is.SameAs(m), $"entity {e.Id} points at its holder {m.ManagerID}");
            }
    }

    /// <summary>Fleet links and position links agree both ways.</summary>
    static void AssertHierarchy(Game game, int fleetId, int shipId, bool shipInFleet)
    {
        var fleet = Find(game, fleetId);
        var ship = Find(game, shipId);
        var fleetDB = fleet.Blob<FleetDB>();
        if (shipInFleet)
            Assert.That(fleetDB.Children.Select(c => c.Id), Does.Contain(shipId), "the fleet lists the ship");
        foreach (var child in fleetDB.Children)
        {
            Assert.That(child.IsValid, Is.True, $"fleet child {child.Id} is valid");
            Assert.That(child.Manager, Is.Not.Null, $"fleet child {child.Id} has a manager");
        }
        if (fleetDB.Parent != null)
        {
            Assert.That(fleetDB.Parent.Manager, Is.Not.Null, "fleet parent has a manager");
            Assert.That(fleetDB.ParentDB!.Children.Select(c => c.Id), Does.Contain(fleetId), "the fleet's parent lists the fleet");
        }

        var position = ship.Blob<PositionDB>();
        Assert.That(position.Parent, Is.Not.Null, "the ship has a position parent");
        Assert.That(position.Parent!.Manager, Is.SameAs(ship.Manager), "the ship's position parent is in the ship's system");
        Assert.That(position.ParentDB!.Children.Select(c => c.Id), Does.Contain(shipId), "the position parent lists the ship");
    }

    static void AssertKeepsRunningAndAcceptsOrders(Game game, int faction, int shipId, int fleetId)
    {
        var before = game.TimePulse.GameGlobalDateTime;
        var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { FactionId = faction }).Session;
        game.Settings.EnforceSingleThread = true;
        for (int i = 0; i < 3; i++)
            server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(6)));
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.GreaterThan(before), "the loaded game keeps running");

        var ship = Find(game, shipId);
        // A fresh jump order to a gate in the ship's system: accepted means the loaded ship takes orders.
        var gate = ship.Manager!.GetAllEntitiesWithDataBlob<JumpPointDB>().First(g => g.Blob<JumpPointDB>().IsDiscovered.Contains(faction));
        ship.Blob<PositionDB>().SetParent(gate);
        ship.Blob<PositionDB>().RelativePosition = Pulsar4X.Orbital.Vector3.Zero;
        var order = server.SubmitCommand(session, new JumpCommand(shipId, gate.Id));
        Assert.That(order.Accepted, Is.True, $"the ship accepts a new order after loading: {order.RejectionReason} gate {gate.Id} ship {shipId}");
    }

    static void CheckLoaded(Game loaded, Run r, bool shipInFleet)
    {
        AssertNoDuplicates(loaded);
        AssertHierarchy(loaded, r.Fleet.Id, r.Ship.Id, shipInFleet);
        Assert.That(Find(loaded, r.Ship.Id).Manager!.ManagerID, Is.EqualTo(r.Ship.Manager!.ManagerID), "the ship is in the system it jumped to");
        AssertKeepsRunningAndAcceptsOrders(loaded, r.S.Faction, r.Ship.Id, r.Fleet.Id);
    }

    [Test]
    public void FleetJump_SaveThenLoad()
    {
        var r = Start(captain: true);
        Jump(r, r.Fleet.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "fleet jump");
        Assert.That(r.Fleet.Manager, Is.Not.SameAs(r.S.Sol), "the fleet followed its ship");
        Assert.That(r.S.Sol.HeldEntityIds(), Does.Contain(r.Fleet.Id), "before the next pass Sol still holds the fleet ghost");
        var loaded = SaveAndLoad(r.Game);
        Assert.That(r.S.Sol.HeldEntityIds(), Does.Not.Contain(r.Fleet.Id), "saving drops the transferred ghosts from the live game");
        CheckLoaded(loaded, r, shipInFleet: true);
        Assert.That(Find(loaded, r.Fleet.Id).Manager!.ManagerID, Is.EqualTo(r.Fleet.Manager!.ManagerID));
    }

    [Test]
    public void SingleShipJump_WithCaptain_SaveThenLoad()
    {
        var r = Start(captain: true);
        Jump(r, r.Ship.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "ship jump");
        Assert.That(r.Fleet.Manager, Is.SameAs(r.S.Sol), "the ship left its fleet behind");
        var loaded = SaveAndLoad(r.Game);
        CheckLoaded(loaded, r, shipInFleet: true);
        Assert.That(Find(loaded, r.Fleet.Id).Manager!.ManagerID, Is.EqualTo("system-sol"), "the fleet stayed in Sol");
    }

    [Test]
    public void SingleShipJump_WithoutCaptain_SaveThenLoad()
    {
        var r = Start(captain: false);
        Assert.That(r.Ship.Blob<ShipInfoDB>().CommanderID, Is.EqualTo(-1));
        Jump(r, r.Ship.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "ship jump");
        Assert.That(r.Fleet.Manager, Is.SameAs(r.S.Sol), "the ship left its fleet behind");
        var loaded = SaveAndLoad(r.Game);
        CheckLoaded(loaded, r, shipInFleet: true);
    }

    [Test]
    public void SaveWhileJumpOrderIsUnderWay_Loads()
    {
        var r = Start(captain: true);
        // Not on the gate and able to warp: the order is under way (the fleet is warping to the gate) but nothing has jumped.
        r.Ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" });
        var result = r.Server.SubmitCommand(r.Session, new JumpCommand(r.Fleet.Id, r.S.Gate.OwningEntity!.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Step(r, 1);
        Assert.That(r.Ship.Manager, Is.SameAs(r.S.Sol), $"saved before the ship went through; ship {r.Ship.Manager!.ManagerID} sol {r.S.Sol.ManagerID} warp {r.Ship.HasDataBlob<WarpAbilityDB>()}");
        var loaded = SaveAndLoad(r.Game);
        AssertNoDuplicates(loaded);
        var ship = Find(loaded, r.Ship.Id);
        var fleetLoaded = Find(loaded, r.Fleet.Id);
        Assert.That(ship.Blob<ActionQueueDB>().ActionList.Count + fleetLoaded.Blob<ActionQueueDB>().ActionList.Count, Is.GreaterThan(0), "the jump order is still queued");
        var server = new EngineGameServer(loaded);
        var session = server.Connect(new ConnectRequest { FactionId = r.S.Faction }).Session;
        for (int i = 0; i < 60 && ship.Manager == loaded.Systems.Single(s => s.ManagerID == "system-sol"); i++)
            server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(6)));
        Assert.That(ship.Manager!.ManagerID, Is.Not.EqualTo("system-sol"), "the loaded jump order completes");
        var again = SaveAndLoad(loaded);
        AssertNoDuplicates(again);
        AssertHierarchy(again, r.Fleet.Id, r.Ship.Id, shipInFleet: true);
    }

    [Test]
    public void JumpBack_SaveThenLoad_AndJumpBackAgainAfterLoad()
    {
        var r = Start(captain: true);
        Jump(r, r.Fleet.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "fleet jump");
        var far = r.Ship.Manager!;
        for (int i = 0; i < 2; i++) Step(r);
        var backGate = GateIn(r.Ship, r.Game);
        Jump(r, r.Fleet.Id, backGate, () => r.Ship.Manager != far, "jump back");
        Assert.That(r.Ship.Manager, Is.SameAs(r.S.Sol), "back in Sol");
        var loaded = SaveAndLoad(r.Game);
        CheckLoaded(loaded, r, shipInFleet: true);

        // From the loaded game, jump out once more.
        var server = new EngineGameServer(loaded);
        var session = server.Connect(new ConnectRequest { FactionId = r.S.Faction }).Session;
        var ship = Find(loaded, r.Ship.Id);
        var fleet = Find(loaded, r.Fleet.Id);
        var sol = loaded.Systems.Single(s => s.ManagerID == "system-sol");
        var gate = sol.GetAllEntitiesWithDataBlob<JumpPointDB>().First(g => g.Id == r.S.Gate.OwningEntity!.Id);
        ship.Blob<PositionDB>().SetParent(gate);
        var again = server.SubmitCommand(session, new JumpCommand(fleet.Id, gate.Id));
        Assert.That(again.Accepted, Is.True, $"jump after load: {again.RejectionReason}");
        for (int i = 0; i < 40 && ship.Manager == sol; i++)
            server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(6)));
        Assert.That(ship.Manager, Is.Not.SameAs(sol), "the fleet jumped again from the loaded game");
        var third = SaveAndLoad(loaded);
        AssertNoDuplicates(third);
        AssertHierarchy(third, r.Fleet.Id, r.Ship.Id, shipInFleet: true);
    }

    [Test]
    public void JumpBackBeforeTheRemovalPass_Succeeds()
    {
        var r = Start(captain: false);
        Jump(r, r.Ship.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "ship jump");
        var far = r.Ship.Manager!;
        // Sol still holds the ship as a ghost: go straight back without a step in between.
        Assert.That(r.S.Sol.HeldEntityIds(), Does.Contain(r.Ship.Id));
        var backGate = GateIn(r.Ship, r.Game);
        Jump(r, r.Ship.Id, backGate, () => r.Ship.Manager != far, "jump back before the removal pass");
        Assert.That(r.Ship.Manager, Is.SameAs(r.S.Sol), "back in Sol");
        var loaded = SaveAndLoad(r.Game);
        CheckLoaded(loaded, r, shipInFleet: true);
    }

    [Test]
    public void SeveralJumps_SaveThenLoad()
    {
        var r = Start(captain: true);
        Jump(r, r.Fleet.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "first jump");
        var far = r.Ship.Manager!;
        var first = SaveAndLoad(r.Game);
        AssertNoDuplicates(first);

        for (int i = 0; i < 2; i++) Step(r);
        var backGate = GateIn(r.Ship, r.Game);
        Jump(r, r.Fleet.Id, backGate, () => r.Ship.Manager != far, "second jump");
        for (int i = 0; i < 2; i++) Step(r);
        Jump(r, r.Fleet.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "third jump");
        var loaded = SaveAndLoad(r.Game);
        CheckLoaded(loaded, r, shipInFleet: true);
    }

    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void SaveWrittenBeforeTheFix_LoadsWithRepair(bool fleetOrder, bool captain)
    {
        var r = Start(captain);
        Jump(r, fleetOrder ? r.Fleet.Id : r.Ship.Id, r.S.Gate.OwningEntity!, () => r.Ship.Manager != r.S.Sol, "jump");
        var loaded = SaveAndLoad(r.Game, oldFormat: true);
        Assert.That(r.S.Sol.HeldEntityIds(), Does.Contain(r.Ship.Id), "the old-format save was written while Sol still held the ghost");
        CheckLoaded(loaded, r, shipInFleet: true);
    }
}
