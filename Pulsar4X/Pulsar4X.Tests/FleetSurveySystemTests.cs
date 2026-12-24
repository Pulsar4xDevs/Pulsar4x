using System;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.GeoSurveys;

namespace Pulsar4X.Tests;

/// <summary>The fleet order <see cref="GoalType.SurveySystem"/>: who surveys, who escorts whom, who holds.</summary>
public class FleetSurveySystemTests : FleetSurveyTestBase
{
    [Test]
    public void EscortDemand_FallsWithTheSurveyorsOwnGunsAndArmour()
    {
        Assert.That(SurveyDoctrine.EscortDemand(0, false, false), Is.EqualTo(1.5));
        Assert.That(SurveyDoctrine.EscortDemand(0, false, true), Is.EqualTo(1));
        Assert.That(SurveyDoctrine.EscortDemand(0, true, false), Is.EqualTo(1));
        Assert.That(SurveyDoctrine.EscortDemand(1, false, true), Is.EqualTo(0.5));
        Assert.That(SurveyDoctrine.EscortDemand(3, false, false), Is.EqualTo(0.25));
        Assert.That(SurveyDoctrine.EscortDemand(3, false, true), Is.EqualTo(0));
    }

    [Test]
    public void ShipsAreSortedByWhatTheyCarry()
    {
        var guardian = Add(Warship("Guardian"));
        var sentinel = Add(Warship("Sentinel"));
        var vigilant = Add(Surveyor("Vigilant"));
        var resolute = Add(Surveyor("Resolute", guns: 3));
        var tanker = Add(Tanker("Tanker"));

        var force = SurveyDoctrine.Sort(_fleet, _order);

        Assert.That(force.Surveyors, Is.EquivalentTo(new[] { vigilant, resolute }));
        Assert.That(force.Warships, Is.EqualTo(new[] { sentinel, guardian }), "the flagship is the last to be sent off");
        Assert.That(force.Support, Is.EquivalentTo(new[] { tanker }));
    }

    [Test]
    public void TheUnarmedSurveyorGetsTheEscort_TheSurveyCruiserGoesAlone()
    {
        Add(Warship("Guardian"));
        var sentinel = Add(Warship("Sentinel"));
        var vigilant = Add(Surveyor("Vigilant"));
        var resolute = Add(Surveyor("Resolute", guns: 3));
        var tanker = Add(Tanker("Tanker"));

        var plan = PlanOnce();

        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(ShareOf(plan, vigilant)?.Type, Is.EqualTo(GoalType.ServeyBodies));
        Assert.That(ShareOf(plan, resolute)?.Type, Is.EqualTo(GoalType.ServeyBodies));
        Assert.That(ShareOf(plan, vigilant)!.TargetEntityID, Is.Not.EqualTo(ShareOf(plan, resolute)!.TargetEntityID));
        Assert.That(ShareOf(plan, sentinel)?.Type, Is.EqualTo(GoalType.Defend));
        Assert.That(plan.SubGoals.Where(s => s.Goal.Type == GoalType.Defend).Select(s => s.Goal.TargetEntityID),
            Is.All.EqualTo(vigilant.Id));
        Assert.That(ShareOf(plan, tanker), Is.Null, "it is at the jump point already");
        Assert.That(plan.Route!.SourceEntityId, Is.EqualTo(_gate.Id));
    }

    [Test]
    public void OneWarshipGoesToTheMostExposedOfTwo()
    {
        Add(Surveyor("Armed", guns: 1));
        var escort = Add(Warship("Sentinel"));
        var unarmed = Add(Surveyor("Unarmed"));

        Assert.That(ShareOf(PlanOnce(), escort)?.TargetEntityID, Is.EqualTo(unarmed.Id));
    }

    [Test]
    public void AShipInASubFleetIsUsed()
    {
        Add(Warship("Guardian"));
        var squadron = FleetFactory.Create(_sys, _faction.Id, "Survey Squadron");
        var surveyor = Surveyor("Vigilant");
        squadron.Blob<FleetDB>().AddChild(surveyor);
        _fleet.Blob<FleetDB>().AddChild(squadron);

        Assert.That(ShareOf(PlanOnce(), surveyor)?.Type, Is.EqualTo(GoalType.ServeyBodies));
    }

    [Test]
    public void AnEscortWhoseWardHasNoMoreWork_IsSentToOneThatHas()
    {
        Add(Surveyor("Flag", guns: 3));
        var escort = Add(Warship("Sentinel"));
        var first = Add(Surveyor("First"));
        var second = Add(Surveyor("Second"));
        Take(PlanOnce());
        var ward = Holding(escort)!.TargetEntityID == first.Id ? first : second;
        var other = ward == first ? second : first;
        Assert.That(ShareOf(PlanOnce(), escort), Is.Null, "it is not handed the same escort again");

        Holding(ward)!.Status = GoalStatus.Completed;
        MarkSurveyed(_inner);
        MarkSurveyed(_middle);
        MarkSurveyed(_outer);

        var share = ShareOf(PlanOnce(), escort);
        Assert.That(share?.TargetEntityID, Is.EqualTo(other.Id));
        Assert.That(share!.Recall, Is.True);
    }

    [Test]
    public void ABodyNoShipCouldReachIsSkipped_AndTheOrderSaysSo()
    {
        var surveyor = Add(Surveyor("Vigilant"));
        MarkSurveyed(_inner);
        MarkSurveyed(_middle);
        Take(PlanOnce());
        var share = Holding(surveyor)!;
        Assert.That(share.TargetEntityID, Is.EqualTo(_outer.Id));
        share.Status = GoalStatus.Failed;
        share.FailCause = FailCause.Unreachable;
        GoalMemory.NoteOutcome(surveyor, share, _epoch);

        var plan = PlanOnce();
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Completed));
        Assert.That(plan.Message, Is.EqualTo("1 body skipped: could not reach it"));
    }

    [Test]
    public void AFleetWithoutSystemReach_IsToldWhatItNeeds()
    {
        var flagship = Surveyor("Vigilant");
        _fleet.Blob<FleetDB>().AddChild(flagship);
        _fleet.Blob<FleetDB>().FlagShipID = flagship.Id;
        BridgeTestKit.AttachFlagBridge(flagship, FlagReach.Well);

        var plan = PlanOnce();
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(plan.Message, Does.Contain("reach"));
    }

    [Test]
    public void TheCommandGivesTheOrder_ToAFleetOnly()
    {
        var surveyor = Add(Surveyor("Vigilant"));
        var translator = new CommandTranslator(Game);

        Assert.That(translator.Translate(_faction, surveyor, new SurveySystemCommand(surveyor.Id)).Accepted, Is.False);
        var sent = translator.Translate(_faction, _fleet, new SurveySystemCommand(_fleet.Id));
        Assert.That(sent.Accepted, Is.True, sent.RejectionReason);
        Assert.That(Holding(_fleet)?.Type, Is.EqualTo(GoalType.SurveySystem));
        Assert.That(Holding(_fleet)!.TargetEntityID, Is.EqualTo(_star.Id));
    }

    [Test]
    public void TheEscortFollowsItsSurveyorFromBodyToBody_AndTheOrderEnds()
    {
        var surveyor = Add(Surveyor("Vigilant"));
        var escort = Add(Warship("Sentinel"));
        AgentProcessor.AssignGoal(_fleet, _order);
        Assert.That(_order.Status, Is.EqualTo(GoalStatus.Active), _order.Message);

        var together = new System.Collections.Generic.HashSet<int>();
        for (int hour = 6; hour <= 24 * 30 && _order.Status == GoalStatus.Active; hour += 6)
        {
            _sys.ManagerSubpulses.ProcessSystem(_epoch + TimeSpan.FromHours(hour));
            if (surveyor.GetSOIParentEntity() is { } place && place != _gate && place != _star && escort.GetSOIParentEntity() == place)
                together.Add(place.Id);
        }

        Assert.That(together, Is.EquivalentTo(new[] { _inner.Id, _middle.Id, _outer.Id }), Describe());
        Assert.That(_order.Status, Is.EqualTo(GoalStatus.Completed), Describe());
        _sys.ManagerSubpulses.ProcessSystem(_sys.StarSysDateTime + TimeSpan.FromHours(3));
        Assert.That(Holding(escort)!.Status, Is.EqualTo(GoalStatus.Completed), Describe());
    }
}
