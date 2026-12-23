using System;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// What a ship or fleet writes down when a goal ends, and what it does with it when it chooses the next target.
/// The Ceres survey flight, planned here without running the clock. A fleet's survey order that skips a body is in
/// <see cref="GeoSurveyFleetTests"/>, and a blocked trade route in <see cref="TradePlannerTests"/>.
/// </summary>
[TestFixture]
public class GoalMemoryTests
{
    Entity _fleet;
    Entity _ship;
    Goal _standing;
    DateTime _now;

    [SetUp]
    public void Place()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        player.GetDataBlob<FactionInfoDB>().KnownSystems.Add("system-sol");
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var strata = game.Factions.Values.Single(f => f.GetDataBlob<NameDB>().DefaultName == CeresStart.SurveyFactionName);
        _fleet = sol.GetAllEntitiesWithDataBlob<FleetDB>().Single(f => f.FactionOwnerID == strata.Id);
        _ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.FactionOwnerID == strata.Id);
        _standing = _fleet.GetDataBlob<GoalsDB>().ActiveGoal!;
        _now = _ship.StarSysDateTime;
        _ship.SetDataBlob(new GoalsDB());
    }

    /// <summary>The rock the standing survey hands out next.</summary>
    int NextRock()
    {
        var plan = new SurveyStandingPlan().Plan(_fleet, _standing, _now);
        return plan.SubGoals.Single(s => s.Goal.Type == GoalType.ServeyBodies).Goal.TargetEntityID;
    }

    Goal End(GoalType type, int target, GoalStatus status, FailCause cause = FailCause.Other)
    {
        var goal = new Goal(type) { TargetEntityID = target, Status = status, FailCause = cause };
        GoalMemory.NoteOutcome(_ship, goal, _now);
        return goal;
    }

    MemoryBook Book => _ship.GetDataBlob<GoalsDB>().Memory;

    [Test]
    public void StandingSurvey_TakesTheNextRock_AndRetriesTheFirstOnceTheBlockFades()
    {
        // Only one rock in range starts unscanned. The ones the seeded charts cover are opened again as other choices.
        foreach (var rock in _ship.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                     .Where(b => b.GetDataBlob<SystemBodyInfoDB>().BodyType == BodyType.Asteroid && b.HasDataBlob<GeoSurveyableDB>()).ToList())
            rock.SetDataBlob(new GeoSurveyableDB { PointsRequired = 100 });

        int first = NextRock();
        Assert.That(NextRock(), Is.EqualTo(first), "nothing remembered, so the choice is stable");

        End(GoalType.ServeyBodies, first, GoalStatus.Failed, FailCause.Unreachable);
        Assert.That(NextRock(), Is.Not.EqualTo(first));

        Assert.That(GoalMemory.Avoids(_ship, first, _now.AddDays(14)), Is.True);
        Assert.That(GoalMemory.Avoids(_ship, first, _now.AddDays(16)), Is.False);
        Book.Entries.Single().At = _now.AddDays(-16);
        Assert.That(NextRock(), Is.EqualTo(first));
    }

    [Test]
    public void Success_ClearsTheBlock()
    {
        End(GoalType.ServeyBodies, 7, GoalStatus.Failed, FailCause.Unreachable);
        End(GoalType.ServeyBodies, 7, GoalStatus.Failed);
        End(GoalType.ServeyBodies, 8, GoalStatus.Failed);

        End(GoalType.ServeyBodies, 7, GoalStatus.Completed);

        Assert.That(GoalMemory.Avoids(_ship, 7, _now), Is.False);
        Assert.That(GoalMemory.Avoids(_ship, 8, _now), Is.True);
    }

    [Test]
    public void AFullTank_ClearsUnreachable_ButNotOtherFailures()
    {
        End(GoalType.ServeyBodies, 7, GoalStatus.Failed, FailCause.Unreachable);
        End(GoalType.ServeyBodies, 8, GoalStatus.Failed);

        End(GoalType.RefuelAt, 9, GoalStatus.Completed);

        Assert.That(GoalMemory.Avoids(_ship, 7, _now), Is.False);
        Assert.That(GoalMemory.Avoids(_ship, 8, _now), Is.True);
    }

    [Test]
    public void AShipThatCannotDoTheJob_DoesNotHoldItAgainstTheTarget()
    {
        End(GoalType.ServeyBodies, 7, GoalStatus.Failed, FailCause.Unit);
        Assert.That(Book, Is.Null);
    }

    [Test]
    public void ADirectOrder_IgnoresMemory()
    {
        int rock = NextRock();
        End(GoalType.ServeyBodies, rock, GoalStatus.Failed, FailCause.Unreachable);

        var order = new Goal(GoalType.ServeyBodies) { TargetEntityID = rock };
        AgentProcessor.AssignGoal(_ship, order);

        Assert.That(order.Status, Is.EqualTo(GoalStatus.Active), order.Message);
    }

    [Test]
    public void Cancelling_WritesNothing()
    {
        var order = new Goal(GoalType.ServeyBodies) { TargetEntityID = NextRock() };
        AgentProcessor.AssignGoal(_ship, order);
        Assert.That(order.Status, Is.EqualTo(GoalStatus.Active), order.Message);

        Assert.That(AgentProcessor.CancelGoal(_ship, CancelTiming.Now, _now), Is.True);
        AgentProcessor.RunAgentNow(_ship);

        Assert.That(order.PlayerCancelled, Is.True);
        Assert.That(Book, Is.Null);
    }

    [Test]
    public void AnAgentFailure_IsRemembered()
    {
        var order = new Goal(GoalType.ServeyBodies) { TargetEntityID = _fleet.Id };
        AgentProcessor.AssignGoal(_ship, order);

        Assert.That(order.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(Book.Find(MemoryKind.Failed, _fleet.Id), Is.Not.Null);
    }

    [Test]
    public void TheOwner_SeesWhatIsSkippedAndUntilWhen_AnotherFactionDoesNot()
    {
        int rock = NextRock();
        End(GoalType.ServeyBodies, rock, GoalStatus.Failed, FailCause.Unreachable);
        End(GoalType.ServeyBodies, rock, GoalStatus.Failed, FailCause.Unreachable);
        _ship.GetDataBlob<GoalsDB>().ActiveGoal = new Goal(GoalType.Trade) { Choice = new GoalChoice { Job = "Trade", Urgency = 2 } };

        var projector = new GameProjector(_ship.Manager.Game);
        string why = projector.ProjectEntity(_ship, _ship.FactionOwnerID).GetView<OrdersView>()!.goal.Why;
        Assert.That(why, Does.StartWith("Chose Trade: it is needed soon.\nSkipping "));
        Assert.That(why, Does.Contain("could not reach it, 2 tries. Will try again about "));

        int stranger = _ship.Manager.Game.Factions.Keys.First(id => id != _ship.FactionOwnerID);
        Assert.That(projector.ProjectEntity(_ship, stranger)?.GetView<OrdersView>(), Is.Null);
    }

    [Test]
    public void TheFleet_LearnsThatADepotIsDry_ButNotWhatOneShipCouldNotReach()
    {
        foreach (var cause in new[] { FailCause.Dry, FailCause.Unreachable })
        {
            var goal = new Goal(GoalType.RefuelAt)
            {
                TargetEntityID = 9, IssuerEntityId = _fleet.Id, Status = GoalStatus.Failed, FailCause = cause,
            };
            GoalMemory.NoteOutcome(_ship, goal, _now);
        }

        Assert.That(GoalMemory.AvoidsDepot(_ship, 9, _now), Is.True);
        Assert.That(GoalMemory.AvoidsDepot(_fleet, 9, _now), Is.True);
        Assert.That(GoalMemory.Avoids(_ship, 9, _now), Is.True);
        Assert.That(GoalMemory.Avoids(_fleet, 9, _now), Is.False);
    }
}
