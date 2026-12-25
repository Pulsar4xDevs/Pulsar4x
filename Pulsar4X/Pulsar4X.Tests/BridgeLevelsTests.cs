using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine.Api;
using Pulsar4X.Fleets;
using Pulsar4X.People;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// The finalized bridge rules (docs/plans/bridge-levels-review.md, 18 Dec 2026) on real Early Tech ships: Ship Bridge and captain,
/// Flag Bridge and Flag Officer, HQ, autofill, automated ships, reach, damage, rank caps and Thrumbrood minds.
/// </summary>
[TestFixture]
public class BridgeLevelsTests : BridgeShipsBase
{
    CommandResult Send(Entity unit, GameCommand command) => new CommandTranslator(_game).Translate(_faction, unit, command);

    // ---------------- Ship Bridge and captain ----------------

    [Test]
    public void AnEmptyChair_IsHelm_PlotsActions_AndTakesNoGoals()
    {
        var ship = NewShip(_faction, "Empty");
        EmptyChair(ship);

        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Helm));
        Assert.That(CommandGate.Check(ship, OrderKind.Plotted).Allowed, Is.True);
        var goal = CommandGate.Check(ship, OrderKind.ShipGoal);
        Assert.That(goal.Allowed, Is.False);
        Assert.That(goal.Cause, Is.EqualTo("Helm: this ship has no captain."));
        Assert.That(goal.Fix, Does.Contain("Seat a captain"));
    }

    [Test]
    public void ACaptain_GivesShipGoals_ButNoFleetGoals()
    {
        var ship = NewShip(_faction, "Captained");
        BridgeTestKit.SeatCaptain(ship);

        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Ship));
        Assert.That(CommandGate.Check(ship, OrderKind.ShipGoal).Allowed, Is.True);
        Assert.That(CommandGate.Check(ship, OrderKind.FleetGoal).Allowed, Is.False);
    }

    [Test]
    public void AFleetWithNoFlagBridge_RunsOnItsCaptains_AndRefusesFleetGoals()
    {
        var lead = NewShip(_faction, "Lead");
        BridgeTestKit.SeatCaptain(lead);
        var fleet = FleetOf(lead);

        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Ship));
        Assert.That(CommandGate.Check(fleet, OrderKind.ShipGoal).Allowed, Is.True);
        var refusal = CommandGate.Check(fleet, OrderKind.FleetGoal);
        Assert.That(refusal.Allowed, Is.False);
        Assert.That(refusal.Cause, Does.StartWith("No Flag Bridge"));
        Assert.That(refusal.Fix, Does.Contain("Flag Officer"));
    }

    // ---------------- Flag Bridge and Flag Officer ----------------

    [Test]
    public void AFlagBridgeWithAFlagOfficer_GivesFleetGoals_AtItsRating()
    {
        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatCaptain(flagship);
        var fleet = FleetOf(flagship, NewShip(_faction, "Escort", 100));
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Ship), "a Flag Bridge with no Flag Officer gives nothing");
        Assert.That(CommandGate.Check(fleet, OrderKind.FleetGoal).Cause, Does.StartWith("No Flag Officer"));

        BridgeTestKit.SeatFlagOfficer(flagship, 10);

        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.System));
        Assert.That(CommandGate.HasWorkingFlag(fleet), Is.True);
        Assert.That(CommandGate.Check(fleet, OrderKind.FleetGoal).Allowed, Is.True);
    }

    [Test]
    public void AFlagBridgeHasNoCaptainSeat_TheFlagshipsOwnChairStillNeedsACaptain()
    {
        var flagship = Flagship("Victory", FlagReach.Well);
        EmptyChair(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);

        Assert.That(Bridges(flagship).Count(b => OfficerSeatsDB.HasCaptainSeat(b.Design)), Is.EqualTo(1), "only the cockpit seats a captain");
        Assert.That(FlagBridges(flagship), Has.Length.EqualTo(1));
        Assert.That(CommandGate.LevelOf(flagship), Is.EqualTo(CommandLevel.Helm), "two seats: the Flag Officer does not captain the ship");
        Assert.That(CommandGate.LevelOf(FleetOf(flagship)), Is.EqualTo(CommandLevel.Well), "the fleet still runs from the Flag Bridge");
    }

    [Test]
    public void AStationHeadquarters_RunsAFleetWithNoFlagship()
    {
        var hq = Station("Depot", FlagReach.System);
        BridgeTestKit.SeatFlagOfficer(hq, 10);
        var hauler = NewShip(_faction, "Hauler", 100);
        BridgeTestKit.SeatCaptain(hauler);
        var fleet = FleetOf(hauler);
        Assert.That(CommandGate.Check(fleet, OrderKind.FleetGoal).Allowed, Is.False);

        Assert.That(Send(fleet, new SetFleetHeadquartersCommand(fleet.Id, hq.Id)).Accepted, Is.True);

        Assert.That(CommandGate.HeadquartersOf(fleet), Is.SameAs(hq));
        Assert.That(CommandGate.FlagHolderOf(fleet, out bool fromHq), Is.SameAs(hq));
        Assert.That(fromHq, Is.True);
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.System));
        Assert.That(CommandGate.StateOf(fleet).Line, Does.Contain("at HQ Depot"));
    }

    [Test]
    public void TheHeadquartersMustHaveAFlagBridge()
    {
        var plain = NewShip(_faction, "Plain");
        var fleet = FleetOf(NewShip(_faction, "Hauler", 100));

        var result = Send(fleet, new SetFleetHeadquartersCommand(fleet.Id, plain.Id));

        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain("Flag Bridge"));
    }

    [Test]
    public void AssigningAFlagOfficer_ThroughTheTranslator_SeatsANavyOfficer()
    {
        var flagship = Flagship("Victory", FlagReach.Well);
        var officer = CommanderFactory.Create(flagship.Manager!, _faction.Id, new CommanderDB("Ito", 4, CommanderTypes.Navy));

        Assert.That(Send(flagship, new AssignFlagOfficerCommand(flagship.Id, officer.Id)).Accepted, Is.True);

        if (!flagship.TryGetDataBlob<FlagBridgeDB>(out var flagBridgeDB)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
        Assert.That(flagBridgeDB.FlagOfficerID, Is.EqualTo(officer.Id));
        Assert.That(CommandGate.LevelOf(FleetOf(flagship)), Is.EqualTo(CommandLevel.Well));
        var plain = NewShip(_faction, "No flag", 100);
        Assert.That(Send(plain, new AssignFlagOfficerCommand(plain.Id, officer.Id)).Accepted, Is.False,
            "a ship with no Flag Bridge has no flag seat");
    }

    // ---------------- autofill ----------------

    [Test]
    public void TheAutofillCheckbox_FillsTheEmptyChairsUnderTheFlagOfficer_FromFreeNavyOfficers()
    {
        var flagship = Flagship("Victory", FlagReach.Well);
        EmptyChair(flagship);
        var escort = NewShip(_faction, "Escort", 100);
        EmptyChair(escort);
        var drone = NewShip(_faction, "Drone", 200, DroneDesign());
        FleetOf(flagship, escort, drone);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        for (int i = 0; i < 3; i++)
            CommanderFactory.Create(flagship.Manager!, _faction.Id, new CommanderDB("Spare " + i, 30 + i, CommanderTypes.Navy));

        Assert.That(Send(flagship, new SetFlagAutofillCommand(flagship.Id, true)).Accepted, Is.True);

        if (!flagship.TryGetDataBlob<FlagBridgeDB>(out var flagshipFlagBridgeDB)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
        Assert.That(flagshipFlagBridgeDB.AutofillCaptains, Is.True);
        Assert.That(ShipCrew.HasCaptain(flagship), Is.True, "the flagship's own chair is filled too");
        Assert.That(ShipCrew.HasCaptain(escort), Is.True);
        Assert.That(ShipCrew.HasCaptain(drone), Is.False, "an automated ship has no chair");
        Assert.That(CommandGate.LevelOf(escort), Is.EqualTo(CommandLevel.Ship));
    }

    [Test]
    public void WithAutofillOff_TheChairsStayEmpty()
    {
        var flagship = Flagship("Victory", FlagReach.Well);
        EmptyChair(flagship);
        FleetOf(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        CommanderFactory.Create(flagship.Manager!, _faction.Id, new CommanderDB("Spare", 30, CommanderTypes.Navy));

        Assert.That(CommandGate.Autofill(flagship), Is.Zero);
        Assert.That(ShipCrew.HasCaptain(flagship), Is.False);
    }

    // ---------------- automated ships ----------------

    [Test]
    public void AnAutomatedShip_TakesNoOrdersOfItsOwn_ButUsesFireControl()
    {
        var drone = NewShip(_faction, "Drone", design: DroneDesign());

        Assert.That(CommandGate.LevelOf(drone), Is.EqualTo(CommandLevel.Automated));
        foreach (var kind in new[] { OrderKind.Plotted, OrderKind.ShipGoal, OrderKind.FleetGoal })
        {
            var refusal = CommandGate.Check(drone, kind);
            Assert.That(refusal.Allowed, Is.False, kind.ToString());
            Assert.That(refusal.Cause, Is.EqualTo(CommandGate.AutomatedCause));
        }
        Assert.That(CommandGate.Check(drone, OrderKind.FireControl).Allowed, Is.True);
        Assert.That(CommandGate.Check(drone, OrderKind.Housekeeping).Allowed, Is.True);
    }

    [Test]
    public void AnAutomatedShip_FollowsOnlyAFlagBridgesFleet()
    {
        var lead = NewShip(_faction, "Lead");
        BridgeTestKit.SeatCaptain(lead);
        var drone = NewShip(_faction, "Drone", 100, DroneDesign());
        var fleet = FleetOf(lead, drone);

        Assert.That(CommandGate.FollowsFleet(drone, fleet), Is.False, "no solo goals, and a captain's fleet hands it nothing");
        Assert.That(CommandGate.TakesLogisticsHandDown(drone, fleet), Is.False);
        Assert.That(CommandGate.FollowsFleet(lead, fleet), Is.True);

        var flagship = Flagship("Victory", FlagReach.Well);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var flagFleet = FleetOf(flagship, drone);

        Assert.That(CommandGate.FollowsFleet(drone, flagFleet), Is.True);
        Assert.That(CommandGate.TakesLogisticsHandDown(drone, flagFleet), Is.True);
    }

    [Test]
    public void AnEmptyChair_TakesLogisticsOnlyFromAFlagBridge()
    {
        var empty = NewShip(_faction, "Empty");
        EmptyChair(empty);
        Assert.That(CommandGate.TakesLogisticsHandDown(empty, FleetOf(empty)), Is.False);

        var flagship = Flagship("Victory", FlagReach.Well);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        Assert.That(CommandGate.TakesLogisticsHandDown(empty, FleetOf(flagship, empty)), Is.True);
    }

    // ---------------- reach ----------------

    [TestCase(CommandLevel.Ship, CommandSpanKind.Body, CommandSpanKind.Well)]
    [TestCase(CommandLevel.Well, CommandSpanKind.Well, CommandSpanKind.System)]
    [TestCase(CommandLevel.System, CommandSpanKind.System, CommandSpanKind.Neighbor)]
    [TestCase(CommandLevel.Sector, CommandSpanKind.Neighbor, CommandSpanKind.Sector)]
    public void TradeReach_IsOneStepWiderThanSurveyReach(CommandLevel level, CommandSpanKind survey, CommandSpanKind trade)
    {
        Assert.That(CommandGate.SurveyReach(level), Is.EqualTo(survey));
        Assert.That(CommandGate.TradeReach(level), Is.EqualTo(trade));
    }

    [Test]
    public void TheCommandView_ShowsSurveyAndTradeReachSideBySide()
    {
        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var fleet = FleetOf(flagship);

        var view = GameProjector.ProjectCommand(fleet, _faction.Id);

        Assert.That(view.Level, Is.EqualTo("System"));
        Assert.That(view.SurveyReach, Is.EqualTo(CommandGate.ReachWords(CommandSpanKind.System)));
        Assert.That(view.TradeReach, Is.EqualTo(CommandGate.ReachWords(CommandSpanKind.Neighbor)));
        Assert.That(view.FlagHolderId, Is.EqualTo(flagship.Id));
    }

    // ---------------- rank caps ----------------

    [Test]
    public void AnUnderRankedFlagOfficer_CapsTheReach_AndTheLimitSaysWhy()
    {
        var flagship = Flagship("Victory", FlagReach.Sector);
        BridgeTestKit.SeatFlagOfficer(flagship, 3);
        var fleet = FleetOf(flagship);

        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Well));
        var limit = CommandGate.StateOf(fleet).Limit;
        Assert.That(limit, Is.EqualTo("Fleet reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."));
        Assert.That(GameProjector.ProjectCommand(fleet, _faction.Id).Limit, Is.EqualTo(limit));
    }

    [TestCase(1, CommandLevel.Well)]
    [TestCase(CommandGate.SystemFlagRank, CommandLevel.System)]
    [TestCase(CommandGate.SectorFlagRank, CommandLevel.Sector)]
    public void TheFlagOfficersRank_SetsTheWidestLevel(int rank, CommandLevel level)
    {
        var flagship = Flagship("Victory", FlagReach.Sector);
        BridgeTestKit.SeatFlagOfficer(flagship, rank);

        Assert.That(CommandGate.LevelOf(FleetOf(flagship)), Is.EqualTo(level));
    }

    [Test]
    public void TheFlagBridgesRating_CapsAHighRank()
    {
        var flagship = Flagship("Victory", FlagReach.Well);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var fleet = FleetOf(flagship);

        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Well));
        Assert.That(CommandGate.StateOf(fleet).Limit, Does.Contain("limited by the Flag Bridge (rated Well)"));
    }

    // ---------------- disabled and destroyed ----------------

    [Test]
    public void ADisabledShipBridge_DropsTheShipToHelm()
    {
        var ship = NewShip(_faction, "Hit");
        BridgeTestKit.SeatCaptain(ship);

        Bridges(ship)[0].HealthPercent = 0f;

        Assert.That(CommandGate.LevelOf(ship), Is.EqualTo(CommandLevel.Helm));
        var refusal = CommandGate.Check(ship, OrderKind.ShipGoal);
        Assert.That(refusal.Cause, Does.Contain("Ship Bridge is disabled"));
        Assert.That(refusal.Fix, Does.StartWith("Repair the Ship Bridge"));
        Assert.That(CommandGate.Check(ship, OrderKind.Plotted).Allowed, Is.True);
    }

    [Test]
    public void ADisabledFlagBridge_LeavesTheShipsOnTheirOwnBridges()
    {
        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatCaptain(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var escort = NewShip(_faction, "Escort", 100);
        BridgeTestKit.SeatCaptain(escort);
        var fleet = FleetOf(flagship, escort);
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.System));

        FlagBridges(flagship)[0].HealthPercent = 0f;

        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Ship));
        Assert.That(CommandGate.Check(fleet, OrderKind.FleetGoal).Cause, Does.Contain("is disabled"));
        Assert.That(CommandGate.LevelOf(flagship), Is.EqualTo(CommandLevel.Ship), "the flagship's own Ship Bridge still works");
        Assert.That(CommandGate.LevelOf(escort), Is.EqualTo(CommandLevel.Ship));
        Assert.That(CommandGate.Check(escort, OrderKind.ShipGoal).Allowed, Is.True);
    }

    [Test]
    public void ADestroyedFlagBridge_DoesNotWreckTheShip_AndTheFleetFallsBackToItsCaptains()
    {
        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatCaptain(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var fleet = FleetOf(flagship);

        var applied = Destroy(flagship, FlagBridges(flagship));

        Assert.That(applied.ShipDestroyed, Is.False);
        Assert.That(flagship.IsValid, Is.True);
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Ship));
        Assert.That(CommandGate.LevelOf(flagship), Is.EqualTo(CommandLevel.Ship));
    }

    [Test]
    public void LosingTheCaptainsBridge_LeavesHelmAndTheFleet_WhileTheFlagBridgeIsLeft_ThenTheLastRoomWrecks()
    {
        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatCaptain(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var fleet = FleetOf(flagship);

        var cockpit = Bridges(flagship).Single(b => !CommandGate.IsFlagBridge(b.Design));
        Assert.That(Destroy(flagship, cockpit).ShipDestroyed, Is.False, "the Flag Bridge is a Command Room too");
        Assert.That(CommandGate.LevelOf(flagship), Is.EqualTo(CommandLevel.Helm), "with no Captain seat");
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.System), "the Flag Officer still runs the fleet");

        Assert.That(Destroy(flagship, FlagBridges(flagship)).ShipDestroyed, Is.True, "no Command Room left");
        Assert.That(WrecksIn(), Has.Count.EqualTo(1));
    }

    // ---------------- Thrumbrood ----------------

    [Test]
    public void ThrumbroodMinds_LarvaShip_Stage8Well_QueenSystem_WithNoCaptain()
    {
        var brood = ThrumbroodFactory.CreateFaction(_game);
        var larva = ThrumbroodFactory.SpawnLarva(brood, _earth);

        Assert.That(CommandGate.IsAutomated(larva), Is.False);
        Assert.That(ShipCrew.HasCaptain(larva), Is.False);
        Assert.That(CommandGate.LevelOf(larva), Is.EqualTo(CommandLevel.Ship));

        if (!larva.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        thrumbroodDB.Stage = CommandGate.CreatureWellStage;
        Assert.That(CommandGate.LevelOf(larva), Is.EqualTo(CommandLevel.Well));

        var queen = ThrumbroodFactory.SeedQueen(brood, _earth);
        Assert.That(CommandGate.LevelOf(queen), Is.EqualTo(CommandLevel.System));
        Assert.That(CommandGate.StateOf(queen).Line, Does.StartWith("Mind: the queen"));
    }
}
