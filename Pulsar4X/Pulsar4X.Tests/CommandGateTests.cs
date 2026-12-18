using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Logistics;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// The one CommandGate (docs/plans/bridge-levels-review.md section 3.10): every refusal has a cause and a fix, and the UI's snapshot,
/// the command translator and the planners give the same answer as the gate.
/// </summary>
[TestFixture]
public class CommandGateTests : BridgeShipsBase
{
    CommandResult Send(Entity unit, GameCommand command) => new CommandTranslator(_game).Translate(_faction, unit, command);

    /// <summary>One unit at each level the gate tells apart.</summary>
    Dictionary<string, Entity> Units()
    {
        var captained = NewShip(_faction, "Captained");
        BridgeTestKit.SeatCaptain(captained);
        var empty = NewShip(_faction, "Empty", 50);
        EmptyChair(empty);
        var disabled = NewShip(_faction, "Disabled", 100);
        BridgeTestKit.SeatCaptain(disabled);
        Bridges(disabled)[0].HealthPercent = 0f;
        var drone = NewShip(_faction, "Drone", 150, DroneDesign());

        var lead = NewShip(_faction, "Lead", 200);
        BridgeTestKit.SeatCaptain(lead);
        var unflagged = FleetOf(lead);

        var flagNoOfficer = Flagship("No officer", FlagReach.Well);
        BridgeTestKit.SeatCaptain(flagNoOfficer);
        var noOfficer = FleetOf(flagNoOfficer);

        var flagship = Flagship("Victory", FlagReach.System);
        BridgeTestKit.SeatCaptain(flagship);
        BridgeTestKit.SeatFlagOfficer(flagship, 10);
        var flagged = FleetOf(flagship);

        var emptyLead = NewShip(_faction, "Empty lead", 250);
        EmptyChair(emptyLead);
        var helmFleet = FleetOf(emptyLead);

        return new Dictionary<string, Entity>
        {
            ["captained ship"] = captained,
            ["empty chair"] = empty,
            ["disabled bridge"] = disabled,
            ["automated"] = drone,
            ["fleet, no flag"] = unflagged,
            ["fleet, no flag officer"] = noOfficer,
            ["fleet, flag"] = flagged,
            ["fleet, empty flagship chair"] = helmFleet,
            ["creature"] = ThrumbroodFactory.SpawnLarva(ThrumbroodFactory.CreateFaction(_game), _earth),
        };
    }

    [Test]
    public void EveryRefusal_HasACause_AndAFix()
    {
        foreach (var (name, unit) in Units())
            foreach (var kind in new[] { OrderKind.Plotted, OrderKind.ShipGoal, OrderKind.FleetGoal })
            {
                var result = CommandGate.Check(unit, kind);
                if (result.Allowed)
                    continue;
                Assert.That(result.Cause, Is.Not.Empty, name + " " + kind);
                Assert.That(result.Fix, Is.Not.Empty, name + " " + kind);
                Assert.That(result.Text, Is.EqualTo(result.Cause + " " + result.Fix));
            }
    }

    [Test]
    public void FireControlAndHousekeeping_AreNeverRefused()
    {
        foreach (var (name, unit) in Units())
        {
            if (CommandGate.IsCreature(unit))
                continue;
            Assert.That(CommandGate.Check(unit, OrderKind.FireControl).Allowed, Is.True, name);
            Assert.That(CommandGate.Check(unit, OrderKind.Housekeeping).Allowed, Is.True, name);
        }
    }

    [Test]
    public void TheSnapshot_ShowsTheGatesOwnRefusals()
    {
        foreach (var (name, unit) in Units())
        {
            if (CommandGate.IsCreature(unit))
                continue;
            var view = GameProjector.ProjectCommand(unit, _faction.Id);
            Assert.That(view.PlottedRefusal, Is.EqualTo(CommandGate.Check(unit, OrderKind.Plotted).Text), name);
            Assert.That(view.ShipGoalRefusal, Is.EqualTo(CommandGate.Check(unit, OrderKind.ShipGoal).Text), name);
            Assert.That(view.FleetGoalRefusal, Is.EqualTo(CommandGate.Check(unit, OrderKind.FleetGoal).Text), name);
            Assert.That(view.Level, Is.EqualTo(CommandGate.Word(CommandGate.LevelOf(unit))), name);
        }
    }

    [Test]
    public void TheTranslator_RefusesAShipGoal_WithTheGatesWords()
    {
        var mars = _sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>().First(b => b.Id != _earth.Id);
        var units = Units();
        foreach (var name in new[] { "empty chair", "disabled bridge", "automated", "creature" })
        {
            var unit = units[name];
            var gate = CommandGate.Check(unit, new MoveToBodyCommand(unit.Id, mars.Id));
            Assert.That(gate.Allowed, Is.False, name);

            var result = Send(unit, new MoveToBodyCommand(unit.Id, mars.Id));

            Assert.That(result.Accepted, Is.False, name);
            Assert.That(result.RejectionReason, Does.StartWith(gate.Cause), name);
        }
    }

    [Test]
    public void TheTranslator_RefusesAFleetGoal_WithoutAFlagBridge_AndPassesItToThePlannerWithOne()
    {
        var units = Units();
        var colony = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);

        var refused = Send(units["fleet, no flag"], new FleetHubAndSpokeCommand(units["fleet, no flag"].Id, colony.Id));
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Is.EqualTo(CommandGate.Check(units["fleet, no flag"], OrderKind.FleetGoal).Text));

        // With a Flag Bridge the gate lets it through; Earth is the only colony, so the planner then finds no spoke to haul to.
        Assert.That(CommandGate.Check(units["fleet, flag"], OrderKind.FleetGoal).Allowed, Is.True);
        var planned = Send(units["fleet, flag"], new FleetHubAndSpokeCommand(units["fleet, flag"].Id, colony.Id));
        Assert.That(planned.RejectionReason ?? "", Does.Not.Contain("Flag Bridge").And.Not.Contain("Flag Officer"));
    }

    [Test]
    public void ThePlanner_AsksTheGate_ForAHubAndSpokeGoal()
    {
        var fleet = Units()["fleet, no flag"];
        var goal = new Goal(GoalType.FleetHubAndSpoke) { SourceEntityId = -1 };

        var plan = new FleetHubAndSpokePlan().Plan(fleet, goal, _game.TimePulse.GameGlobalDateTime);

        Assert.That(plan.Message, Is.EqualTo(CommandGate.Check(fleet, OrderKind.FleetGoal).Text));
    }

    [Test]
    public void KindOf_SortsTheCommands()
    {
        Assert.That(CommandGate.KindOf(new GeoSurveyCommand(1, 2)), Is.EqualTo(OrderKind.Plotted));
        Assert.That(CommandGate.KindOf(new MoveToBodyCommand(1, 2)), Is.EqualTo(OrderKind.ShipGoal));
        Assert.That(CommandGate.KindOf(new FleetHubAndSpokeCommand(1, 2)), Is.EqualTo(OrderKind.FleetGoal));
        Assert.That(CommandGate.KindOf(new SetFireModeCommand(1, "fc", true)), Is.EqualTo(OrderKind.FireControl));
        Assert.That(CommandGate.KindOf(new AssignFlagOfficerCommand(1, 2)), Is.EqualTo(OrderKind.Housekeeping));
    }
}
