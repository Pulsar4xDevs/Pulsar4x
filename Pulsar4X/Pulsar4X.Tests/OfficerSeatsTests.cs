using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>Officer seats and command rooms (docs/design/officer-seats.md), on real Early Tech ships.</summary>
[TestFixture]
public class OfficerSeatsTests : BridgeShipsBase
{
    // Short names: Pulsar4X.Sensors and Pulsar4X.Tests.Weapons are namespaces, so a "using static" cannot give them.
    const OfficerSeatRole Captain = OfficerSeatRole.Captain, Sensors = OfficerSeatRole.Sensors,
        Weapons = OfficerSeatRole.Weapons, Engineering = OfficerSeatRole.Engineering;

    // ---------------- helpers ----------------

    ComponentDesign Room(string name, params OfficerSeatRole[] roles)
        => DesignFrom(_faction, "ship-command", name, designer => SetSeats(designer, roles));

    static void SetSeats(ComponentDesigner designer, params OfficerSeatRole[] roles)
    {
        for (int i = 0; i < 6; i++)
            designer.ComponentDesignProperties["Seat " + (i + 1)].SetValueFromInput(i < roles.Length ? (int)roles[i] : 0);
    }

    /// <summary>The Starship with these rooms in place of its bridge, and no one in a seat.</summary>
    Entity ShipWith(string name, params ComponentDesign[] rooms)
    {
        var parts = _design.Components.Where(c => !ShipCrew.IsBridge(c.design)).ToList();
        parts.AddRange(rooms.GroupBy(r => r).Select(g => (g.Key, g.Count())));
        var ship = NewShip(_faction, name, design: new ShipDesign(_info, name + " design", parts, _design.Armor));
        EmptyChair(ship);
        return ship;
    }

    static ComponentInstance RoomOf(Entity ship, ComponentDesign design, int index = 0)
    {
        var ids = Seats(ship).Select(s => s.RoomId).Distinct().ToList();
        return Parts(ship, d => d == design).OrderBy(p => ids.IndexOf(p.UniqueID)).ElementAt(index);
    }

    static List<OfficerSeat> Seats(Entity holder)
        => (holder.TryGetDataBlob<OfficerSeatsDB>(out var db) ? db : throw new KeyNotFoundException(nameof(OfficerSeatsDB))).Seats;

    static OfficerSeat SeatOf(Entity holder, OfficerSeatRole role, int index = 0) => Seats(holder).Where(s => s.Role == role).ElementAt(index);

    static CommanderDB Person(Entity officer)
        => officer.TryGetDataBlob<CommanderDB>(out var db) ? db : throw new KeyNotFoundException(nameof(CommanderDB));

    static int CaptainOf(Entity ship)
        => (ship.TryGetDataBlob<ShipInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID;

    Entity Officer(string name, CommanderTypes type = CommanderTypes.Navy)
        => CommanderFactory.Create(_sol, _faction.Id, new CommanderDB(name, 3, type));

    CommandResult Send(Entity unit, GameCommand command) => new CommandTranslator(_game).Translate(_faction, unit, command);

    /// <summary>Seats a new officer through the API.</summary>
    Entity Seat(Entity holder, OfficerSeatRole role, int index = 0)
    {
        var officer = Officer(role + " " + index);
        var result = Send(holder, new AssignOfficerSeatCommand(holder.Id, SeatOf(holder, role, index).Id, officer.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        return officer;
    }

    // ---------------- rooms on an entity ----------------

    [Test]
    public void InstallingARoom_AddsItsSeats_AndRemovingIt_TakesOnlyThose()
    {
        var bridge = Room("Bridge", Captain, Weapons);
        var ops = Room("Ops", Sensors);
        var ship = ShipWith("Rooms", bridge, ops);

        Assert.That(Seats(ship).Select(s => s.Role), Is.EquivalentTo(new[] { Captain, Weapons, Sensors }));
        Assert.That(Seats(ship).Select(s => s.Id).Distinct().Count(), Is.EqualTo(3));

        var gunner = Seat(ship, Weapons);
        var watch = Seat(ship, Sensors);
        ship.RemoveComponent(RoomOf(ship, ops));

        Assert.That(Seats(ship).Select(s => s.Role), Is.EquivalentTo(new[] { Captain, Weapons }));
        Assert.That(Person(watch).AssignedTo, Is.EqualTo(-1), "the removed room's officer is free");
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Weapons)?.Id, Is.EqualTo(gunner.Id));
    }

    [Test]
    public void ADestroyedRoom_UnseatsOnlyItsOwnOfficers()
    {
        var ops = Room("Ops", Sensors, Engineering);
        var ship = ShipWith("Hit", Room("Bridge", Captain, Weapons), ops);
        var captain = Seat(ship, Captain);
        var gunner = Seat(ship, Weapons);
        var watch = Seat(ship, Sensors);
        var engineer = Seat(ship, Engineering);

        Assert.That(Destroy(ship, RoomOf(ship, ops)).ShipDestroyed, Is.False);

        Assert.That(CaptainOf(ship), Is.EqualTo(captain.Id));
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Weapons)?.Id, Is.EqualTo(gunner.Id));
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Sensors), Is.Null);
        foreach (var unseated in new[] { watch, engineer })
        {
            Assert.That(unseated.IsValid, Is.True, "unseated, not killed");
            Assert.That(Person(unseated).AssignedTo, Is.EqualTo(-1));
        }
    }

    // ---------------- command and the wreck rule ----------------

    [Test]
    public void LosingTheBridge_LeavesHelm_WhileAnOperationsRoomIsLeft_ThenTheLastRoomWrecks()
    {
        var bridge = Room("Bridge", Captain, Weapons);
        var ops = Room("Ops", Sensors);
        var ship = ShipWith("Fallback", bridge, ops);
        var captain = Seat(ship, Captain);
        var gunner = Seat(ship, Weapons);
        var watch = Seat(ship, Sensors);
        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Ship));

        Assert.That(Destroy(ship, RoomOf(ship, bridge)).ShipDestroyed, Is.False);
        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Helm));
        Assert.That(CommandGate.Check(ship, OrderKind.Plotted).Allowed, Is.True);
        Assert.That(CommandGate.Check(ship, OrderKind.ShipGoal).Cause, Does.Contain("no room on this ship has a Captain seat"));
        Assert.That(CaptainOf(ship), Is.EqualTo(-1));
        Assert.That(new[] { captain, gunner }.Select(o => Person(o).AssignedTo), Is.All.EqualTo(-1));
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Sensors)?.Id, Is.EqualTo(watch.Id), "the surviving room still works");

        Assert.That(Destroy(ship, RoomOf(ship, ops)).ShipDestroyed, Is.True, "no command room left");
        Assert.That(watch.IsValid, Is.False, "the last room's officer goes down with the ship");
        Assert.That(captain.IsValid, Is.True);
    }

    [Test]
    public void OneHitThatTakesEveryRoom_KillsEveryOfficerAboard()
    {
        var bridge = Room("Bridge", Captain);
        var ops = Room("Ops", Sensors);
        var ship = ShipWith("Gone", bridge, ops);
        var officers = new[] { Seat(ship, Captain), Seat(ship, Sensors) };

        Assert.That(Destroy(ship, RoomOf(ship, bridge), RoomOf(ship, ops)).ShipDestroyed, Is.True);
        Assert.That(officers.Select(o => o.IsValid), Is.All.False);
    }

    [Test]
    public void AShipWithNoCaptainSeat_FliesAtHelm_AndRefusesACaptain()
    {
        var ship = ShipWith("Ops only", Room("Ops", Engineering));

        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Helm));
        var refused = Send(ship, new AssignCaptainCommand(ship.Id, Officer("Hopeful").Id));
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Is.EqualTo(CrewText.NoCaptainSeat));
        Assert.That(ShipCrew.DesignCrewWarnings(new[] { (Room("Ops 2", Sensors), 1) }), Does.Contain(CrewText.NoCaptainSeatDesign));
        Assert.That(ShipCrew.DesignCrewWarnings(new[] { (Room("Bridge", Captain), 1) }), Does.Not.Contain(CrewText.NoCaptainSeatDesign));
    }

    [Test]
    public void ABackupCaptain_TakesOver_WhenTheBridgeIsDestroyed()
    {
        var bridge = Room("Bridge", Captain);
        var backup = Room("Backup", Captain);
        var ship = ShipWith("Two bridges", bridge, backup);
        var first = Seat(ship, Captain);
        var second = Seat(ship, Captain, 1);
        Assert.That(CaptainOf(ship), Is.EqualTo(first.Id), "the backup's officer does not command yet");

        // Rooms install in the design's order, so the first seat may be in either design.
        var main = Bridges(ship).Single(p => p.UniqueID == SeatOf(ship, Captain).RoomId);
        Assert.That(Destroy(ship, main).ShipDestroyed, Is.False);

        Assert.That(CaptainOf(ship), Is.EqualTo(second.Id));
        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Ship));
        Assert.That(Person(first).AssignedTo, Is.EqualTo(-1));
    }

    [Test]
    public void TheCaptain_MovesToAnEmptyBackup_WhenTheBridgeIsDestroyed()
    {
        var ship = ShipWith("Empty backup", Room("Bridge", Captain), Room("Backup", Captain));
        var captain = Seat(ship, Captain);

        Destroy(ship, Bridges(ship).Single(p => p.UniqueID == SeatOf(ship, Captain).RoomId));

        Assert.That(CaptainOf(ship), Is.EqualTo(captain.Id));
        Assert.That(SeatOf(ship, Captain).OfficerID, Is.EqualTo(captain.Id));
        Assert.That(Person(captain).AssignedTo, Is.EqualTo(ship.Id));
    }

    [Test]
    public void ADisabledBridge_PassesCommandToTheBackup_WithoutUnseatingItsCaptain()
    {
        var ship = ShipWith("Disabled", Room("Bridge", Captain), Room("Backup", Captain));
        var first = Seat(ship, Captain);
        var second = Seat(ship, Captain, 1);

        Damage(ship, Bridges(ship).Single(p => p.UniqueID == SeatOf(ship, Captain).RoomId), 0.05f);

        Assert.That(CaptainOf(ship), Is.EqualTo(second.Id));
        Assert.That(SeatOf(ship, Captain).OfficerID, Is.EqualTo(first.Id));
        Assert.That(Person(first).AssignedTo, Is.EqualTo(ship.Id));
    }

    [Test]
    public void ARefit_OfTheOnlyBridge_KeepsTheCaptain_UnlessNoCaptainSeatIsLeft()
    {
        var yard = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);
        var ship = ShipWith("Refitted", Room("Bridge", Captain));
        var captain = Seat(ship, Captain);

        void Swap(ComponentDesign to)
        {
            ship.RemoveComponent(Bridges(ship).Single());
            ship.AddComponent(to);
            ShipCrew.AfterRefit(ship, yard);
        }

        Swap(Room("New bridge", Captain, Sensors));
        Assert.That(CaptainOf(ship), Is.EqualTo(captain.Id));
        Assert.That(SeatOf(ship, Captain).OfficerID, Is.EqualTo(captain.Id));

        Swap(Room("Ops", Sensors));
        Assert.That(CaptainOf(ship), Is.EqualTo(-1));
        Assert.That(Person(captain).AssignedTo, Is.EqualTo(-1), "free for another ship");
    }

    // ---------------- backups ----------------

    [Test]
    public void ABackupSpecialist_AddsNothing_UntilTheActiveRoomIsLost()
    {
        var ops = Room("Ops", Sensors);
        var ship = ShipWith("Backups", Room("Bridge", Captain), ops, ops);
        var first = Seat(ship, Sensors);
        var second = Seat(ship, Sensors, 1);
        CommanderSkills.Grant(Person(first), SkillDomain.Sensors, 20);
        CommanderSkills.Grant(Person(second), SkillDomain.Sensors, 50);

        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Sensors)?.Id, Is.EqualTo(first.Id));
        Assert.That(OfficerSeatsDB.GetActiveSkillLevel(ship, Sensors), Is.EqualTo(20), "one officer's skill: not the sum, not the best");

        OfficerSeatsDB.GrantWorkXp(ship, Sensors, ship.StarSysDateTime);
        Assert.That(CommanderSkills.Get(Person(second), SkillDomain.Sensors), Is.EqualTo(50), "a backup learns nothing");

        Destroy(ship, RoomOf(ship, ops));
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Sensors)?.Id, Is.EqualTo(second.Id));
        Assert.That(OfficerSeatsDB.GetActiveSkillLevel(ship, Sensors), Is.EqualTo(50));
    }

    // ---------------- the designer ----------------

    ComponentDesigner Designer(string templateId)
    {
        _info.Data.Unlock(templateId);
        if (!_faction.TryGetDataBlob<Pulsar4X.Factions.FactionTechDB>(out var tech)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionTechDB));
        return new ComponentDesigner(_info.Data.ComponentTemplates[templateId], _info.Data, tech);
    }

    static int Dropdowns(ComponentDesigner designer)
        => designer.ComponentDesignProperties.Values.Count(p => p.EnumType == typeof(OfficerSeatRole) && p.IsEnabled);

    [Test]
    public void TheDesigner_ShowsOneEmptySeatAfterTheFilledOnes()
    {
        var designer = Designer("ship-command");
        Assert.That(designer.ComponentDesignProperties["Seat 1"].Value, Is.EqualTo((double)Captain));
        Assert.That(Dropdowns(designer), Is.EqualTo(2), "a new bridge: Captain, and one empty");

        SetSeats(designer, Captain, Sensors, Weapons);
        Assert.That(Dropdowns(designer), Is.EqualTo(4));

        designer.ComponentDesignProperties["Seat 2"].SetValueFromInput(0);
        OfficerSeatsAtb.CloseGaps(designer);
        Assert.That(designer.ComponentDesignProperties["Seat 2"].Value, Is.EqualTo((double)Weapons), "the later seat moves up");
        Assert.That(Dropdowns(designer), Is.EqualTo(3));

        SetSeats(designer);
        Assert.That(Dropdowns(designer), Is.EqualTo(1), "all cleared: one empty");

        SetSeats(designer, Captain, Sensors, Weapons, Engineering, Sensors, Weapons);
        Assert.That(Dropdowns(designer), Is.EqualTo(6), "six at most");
    }

    [Test]
    public void SeatChoices_SurviveTheDesignerInputs_AndSaving()
    {
        var designer = Designer("ship-command");
        // A gap in the inputs closes, as in the window.
        DesignerInputs.Apply(designer, new[]
        {
            new DesignerInput("Seat 1", (int)Engineering), new DesignerInput("Seat 2", 0), new DesignerInput("Seat 3", (int)Sensors),
        });
        designer.Name = "Control Room";
        var design = designer.CreateDesign(_faction);
        var atb = design.GetAttribute<OfficerSeatsAtb>();
        Assert.That(atb.Seats, Is.EqualTo(new[] { Engineering, Sensors }));

        var loaded = JsonConvert.DeserializeObject<OfficerSeatsAtb>(JsonConvert.SerializeObject(atb))!;
        Assert.That(loaded.Seats, Is.EqualTo(atb.Seats));

        var ship = ShipWith("Saved", design);
        var watch = Seat(ship, Sensors);
        if (!ship.TryGetDataBlob<OfficerSeatsDB>(out var db)) throw new KeyNotFoundException(nameof(OfficerSeatsDB));
        var again = JsonConvert.DeserializeObject<OfficerSeatsDB>(JsonConvert.SerializeObject(db))!;
        Assert.That(again.Seats.Select(s => (s.Id, s.Role, s.RoomId, s.OfficerID)), Is.EqualTo(db.Seats.Select(s => (s.Id, s.Role, s.RoomId, s.OfficerID))));
        Assert.That(again.Seats.Single(s => s.Role == Sensors).OfficerID, Is.EqualTo(watch.Id));
    }

    [Test]
    public void OneSharedRoom_CostsLessThanARoomForEachSeat()
    {
        var one = Room("One", Captain);
        var shared = Room("Shared", Captain, Sensors, Weapons, Engineering);

        Assert.That(one.MassPerUnit, Is.EqualTo(500), "one seat costs what a bridge always did");
        Assert.That(shared.MassPerUnit, Is.EqualTo(500 * 2.05).Within(1));
        Assert.That(shared.VolumePerUnit, Is.LessThan(one.VolumePerUnit * 4));
        Assert.That(shared.CrewReq, Is.LessThan(one.CrewReq * 4));
        Assert.That(shared.CreditCost, Is.LessThan(one.CreditCost * 4));
        Assert.That(shared.IndustryPointCosts, Is.LessThan(one.IndustryPointCosts * 4));
        Assert.That(ShipCrew.SlotsPer(Room("Six", Captain, Sensors, Weapons, Engineering, Sensors, Weapons)), Is.EqualTo(6), "a cabin a seat");
    }

    [Test]
    public void TheCommandRoom_IsTheOnlyBridgeTemplate_AndHasNoConsoleSpace()
    {
        var templates = _game.StartingGameData.ComponentTemplates;
        Assert.That(templates["ship-command"].Name, Is.EqualTo("Command Room"));
        Assert.That(templates["ship-command"].Properties.Select(p => p.Name), Does.Not.Contain("Console Space"));
        Assert.That(templates.Keys, Does.Not.Contain("flag-bridge"));
    }

    /// <summary>A Flag Deck makes the room a Flag Bridge, for a quarter more of a plain room a step, and one more cabin.</summary>
    [TestCase(FlagReach.None, 500, 120, 4)]
    [TestCase(FlagReach.Well, 625, 150, 5)]
    [TestCase(FlagReach.System, 750, 180, 5)]
    [TestCase(FlagReach.Sector, 875, 210, 5)]
    public void AFlagDeck_MakesAFlagBridge_AndCostsMore(FlagReach reach, int mass, int credits, int slotsWithFourSeats)
    {
        ComponentDesign Rated(params OfficerSeatRole[] roles) => DesignFrom(_faction, "ship-command", "Rated " + reach + roles.Length, designer =>
        {
            SetSeats(designer, roles);
            designer.ComponentDesignProperties["Flag Deck"].SetValueFromInput((int)reach);
        });

        var room = Rated(Captain);
        Assert.That(CommandGate.IsFlagBridge(room), Is.EqualTo(reach != FlagReach.None));
        Assert.That(room.GetAttribute<FlagBridgeAtb>().Reach, Is.EqualTo(reach));
        Assert.That(OfficerSeatsDB.HasCaptainSeat(room), Is.True, "a captain runs the ship from it as well");
        Assert.That((room.MassPerUnit, room.CreditCost, room.IndustryPointCosts), Is.EqualTo((mass, credits, mass)));
        Assert.That(ShipCrew.SlotsPer(room), Is.EqualTo(2));
        Assert.That(ShipCrew.SlotsPer(Rated(Captain, Sensors, Weapons, Engineering)), Is.EqualTo(slotsWithFourSeats));
    }

    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    public void EveryStockBridge_HasACaptainSeat_AndTheCicsOnlyAFlag(string scenario)
    {
        var paths = new List<string> { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path };
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        if (!created!.Value.faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));

        var bridges = info.ComponentDesigns.Values.Where(d => d.TemplateID == "ship-command").ToList();
        var cics = new[] { "default-design-flag-bridge-well", "default-design-cic-system", "default-design-cic-sector" };
        Assert.That(bridges.Select(b => b.UniqueID), Is.SupersetOf(cics));
        foreach (var bridge in bridges)
        {
            bool cic = cics.Contains(bridge.UniqueID);
            Assert.That(bridge.GetAttribute<OfficerSeatsAtb>().Seats, Is.EqualTo(cic ? new OfficerSeatRole[0] : new[] { Captain }), bridge.Name);
            if (cic)
                Assert.That(CommandGate.IsFlagBridge(bridge), Is.True, bridge.Name);
        }
    }

    // ---------------- orders, views and skills ----------------

    [Test]
    public void SeatsAreAssigned_ShownByRoom_AndEmptied()
    {
        var ops = Room("Ops", Sensors);
        var ship = ShipWith("Orders", Room("Bridge", Captain), ops, ops);
        var watch = Seat(ship, Sensors);
        CommanderSkills.Grant(Person(watch), SkillDomain.Sensors, 7);

        var seats = new GameProjector(_game).ProjectEntity(ship, _faction.Id).GetView<OfficerSeatsView>()!.Seats;
        Assert.That(seats, Has.Count.EqualTo(3));
        var sensors = seats.Where(s => s.Role == "Sensors").ToList();
        Assert.That(sensors.Select(s => s.Active), Is.EqualTo(new[] { true, false }));
        Assert.That(sensors.Select(s => s.RoomName), Is.EqualTo(new[] { "Ops 1", "Ops 2" }), "rooms of one design can be told apart");
        Assert.That((sensors[0].OfficerId, sensors[0].SkillPoints), Is.EqualTo(((int?)watch.Id, 7)));
        Assert.That(sensors[1].OfficerId, Is.Null);
        Assert.That(new GameProjector(_game).ProjectEntity(ship, Rival().Id).GetView<OfficerSeatsView>(), Is.Null, "owner only");

        Assert.That(Send(ship, new AssignOfficerSeatCommand(ship.Id, sensors[0].SeatId, -1)).Accepted, Is.True);
        Assert.That(OfficerSeatsDB.GetActiveOfficer(ship, Sensors), Is.Null);
        Assert.That(Person(watch).AssignedTo, Is.EqualTo(-1));

        Assert.That(Send(ship, new AssignOfficerSeatCommand(ship.Id, sensors[0].SeatId, Officer("Clerk", CommanderTypes.Civilian).Id)).Accepted, Is.False);
        Assert.That(Send(ship, new AssignOfficerSeatCommand(ship.Id, 999, watch.Id)).Accepted, Is.False);
    }

    [Test]
    public void AnOfficerHoldsOneSeat_AndCanMoveFromASpecialistsSeatToCaptain()
    {
        var ship = ShipWith("Career", Room("Bridge", Captain, Weapons));
        var other = ShipWith("Other", Room("Bridge 2", Captain, Engineering));
        var officer = Seat(ship, Weapons);

        // To another ship's seat, then up to captain there, then back down.
        Assert.That(Send(other, new AssignOfficerSeatCommand(other.Id, SeatOf(other, Engineering).Id, officer.Id)).Accepted, Is.True);
        Assert.That(SeatOf(ship, Weapons).OfficerID, Is.EqualTo(-1));

        Assert.That(Send(other, new AssignCaptainCommand(other.Id, officer.Id)).Accepted, Is.True);
        Assert.That(SeatOf(other, Engineering).OfficerID, Is.EqualTo(-1));
        Assert.That(SeatOf(other, Captain).OfficerID, Is.EqualTo(officer.Id));

        Assert.That(Send(other, new AssignOfficerSeatCommand(other.Id, SeatOf(other, Engineering).Id, officer.Id)).Accepted, Is.True);
        Assert.That(CaptainOf(other), Is.EqualTo(-1));
        Assert.That(SeatOf(other, Captain).OfficerID, Is.EqualTo(-1));
        Assert.That(Person(officer).AssignedTo, Is.EqualTo(other.Id));
    }

    [Test]
    public void AColony_SeatsSpecialists_ButNoCaptain()
    {
        var colony = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);
        colony.AddComponent(DesignFrom(_faction, "admin-complex", "Defence HQ", designer => SetSeats(designer, Sensors, Captain)));

        var watch = Seat(colony, Sensors);
        Assert.That(OfficerSeatsDB.GetActiveOfficer(colony, Sensors)?.Id, Is.EqualTo(watch.Id));

        var refused = Send(colony, new AssignOfficerSeatCommand(colony.Id, SeatOf(colony, Captain).Id, Officer("Lost").Id));
        Assert.That((refused.Accepted, refused.RejectionReason), Is.EqualTo((false, "A captain sits a ship.")));

        // A colony's officer can be given a ship, and leaves the seat.
        var ship = ShipWith("Called up", Room("Bridge", Captain));
        Assert.That(Send(ship, new AssignCaptainCommand(ship.Id, watch.Id)).Accepted, Is.True);
        Assert.That(SeatOf(colony, Sensors).OfficerID, Is.EqualTo(-1));
    }

    [Test]
    public void SpecialistsLearnFromWork_UpToADailyCap_AndTheirSkillSetsTheMultiplier()
    {
        var ship = ShipWith("School", Room("Bridge", Captain, Engineering, Weapons));
        Assert.That(OfficerSeatsDB.RepairMultiplier(ship), Is.EqualTo(1f), "an empty seat gives nothing");
        var engineer = Seat(ship, Engineering);
        Seat(ship, Weapons);

        var hold = Parts(ship, d => !ShipCrew.IsBridge(d) && d.HasAttribute<Pulsar4X.Storage.CargoStorageAtb>()).First();
        Assert.That(Damage(ship, hold, 0.9f).ShipDestroyed, Is.False);
        Assert.That(OfficerSeatsDB.GetActiveSkillLevel(ship, Engineering), Is.EqualTo(OfficerSeatsDB.WorkXp), "a hit survived");

        for (int i = 0; i < 30; i++)
            OfficerSeatsDB.GrantWorkXp(ship, Weapons, ship.StarSysDateTime);
        Assert.That(OfficerSeatsDB.GetActiveSkillLevel(ship, Weapons), Is.EqualTo(OfficerSeatsDB.WorkXpDailyCap));
        Assert.That(OfficerSeatsDB.GunneryMultiplier(ship), Is.GreaterThan(1f));

        CommanderSkills.Grant(Person(engineer), SkillDomain.Engineering, 200);
        Assert.That(OfficerSeatsDB.RepairMultiplier(ship), Is.EqualTo(CommanderSkills.Quality(Person(engineer), SkillDomain.Engineering)));
        Assert.That(OfficerSeatsDB.SensorMultiplier(ship), Is.EqualTo(1f), "no Sensors seat");
    }
}
