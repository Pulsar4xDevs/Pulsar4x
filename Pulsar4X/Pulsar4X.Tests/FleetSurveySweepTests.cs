using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>Sweeps ahead of the surveyors, the picket at the jump point, and what a contact does to a survey under way.</summary>
public class FleetSurveySweepTests : FleetSurveyTestBase
{
    Entity _guardian = null!;
    Entity _sentinel = null!;
    Entity _falcon = null!;
    Entity _surveyor = null!;

    void MixedFleet(int command = 0, int nav = 0)
    {
        _guardian = Add(Warship("Guardian"));
        _sentinel = Add(Warship("Sentinel"));
        _falcon = Add(Warship("Falcon"));
        _surveyor = Add(Surveyor("Vigilant"));
        FlagOfficer().Skills[SkillDomain.Command] = command;
        FlagOfficer().Skills[SkillDomain.Nav] = nav;
    }

    /// <summary>Flies the order until it ends or <paramref name="until"/> says so, an hour at a time.</summary>
    void Fly(int days, Func<bool>? until = null)
    {
        var start = _sys.StarSysDateTime;
        for (int hour = 1; hour <= 24 * days && _order.Status == GoalStatus.Active && until?.Invoke() != true; hour++)
            _sys.ManagerSubpulses.ProcessSystem(start + TimeSpan.FromHours(hour));
    }

    [Test]
    public void ASeasonedOfficerSweepsBeforeTheSurveyorGoes()
    {
        MixedFleet(command: 30);
        var plan = PlanOnce();

        Assert.That(ShareOf(plan, _surveyor), Is.Null, plan.Message);
        Assert.That(ShareOf(plan, _sentinel)?.Type, Is.EqualTo(GoalType.Scout));
        Assert.That(ShareOf(plan, _sentinel)!.SweepRoute, Is.Empty, "one body at a time without the Nav skill");
        Assert.That(ShareOf(plan, _falcon)?.TargetEntityID, Is.EqualTo(_gate.Id));
        Assert.That(ShareOf(plan, _guardian)?.TargetEntityID, Is.EqualTo(_gate.Id));

        Take(plan);
        _order.Swept = new List<int> { _middle.Id };
        plan = PlanOnce();
        Assert.That(ShareOf(plan, _surveyor)?.TargetEntityID, Is.EqualTo(_middle.Id));
        Assert.That(ShareOf(plan, _sentinel), Is.Null, "still on its sweep");
        Assert.That(ShareOf(plan, _falcon)?.TargetEntityID, Is.EqualTo(_surveyor.Id));
    }

    [Test]
    public void WithTheNavSkillOneRunPassesAllTheBodies()
    {
        MixedFleet(command: 30, nav: 30);
        var sweep = ShareOf(PlanOnce(), _sentinel)!;
        Assert.That(sweep.SweepRoute!.Append(sweep.TargetEntityID), Is.EquivalentTo(new[] { _inner.Id, _middle.Id, _outer.Id }));
    }

    [Test]
    public void ACautiousOfficerSweepsWithTwo()
    {
        MixedFleet(command: 30);
        FlagOfficer().Doctrine = new OfficerDoctrine { Caution = 0.9f };
        Assert.That(PlanOnce().SubGoals.Count(s => s.Goal.Type == GoalType.Scout), Is.EqualTo(2));
    }

    [Test]
    public void NoSweepWithoutTheSkill_OrWithoutAWarshipToSpare_OrForASurveyCruiser()
    {
        MixedFleet();
        Assert.That(PlanOnce().SubGoals.Any(s => s.Goal.Type == GoalType.Scout), Is.False);
        Assert.That(ShareOf(PlanOnce(), _surveyor), Is.Not.Null);

        FlagOfficer().Skills[SkillDomain.Command] = 30;
        Arm(_surveyor, 3);
        Assert.That(PlanOnce().SubGoals.Any(s => s.Goal.Type == GoalType.Scout), Is.False);
    }

    [Test]
    public void ASpareWarshipGuardsTheJumpPoint()
    {
        MixedFleet();
        var plan = PlanOnce();
        var guards = plan.SubGoals.Where(s => s.Goal.Type == GoalType.Defend && s.Goal.TargetEntityID == _gate.Id).Select(s => s.Sub).ToList();
        Assert.That(guards, Is.EqualTo(new[] { _guardian }), "the flagship stays, the other two escort");
        Take(plan);
        Assert.That(PlanOnce().SubGoals, Is.Empty, "nobody is told twice");
    }

    [TestCase(0)]
    [TestCase(30)]
    public void FlownToTheEnd_TheSurveyorOnlyGoesWhereItWasSwept_AndEveryShipEndsUpSafe(int nav)
    {
        MixedFleet(command: 30, nav: nav);
        AgentProcessor.AssignGoal(_fleet, _order);
        var early = new List<string>();
        bool passed = false;
        Fly(60, () =>
        {
            if (Holding(_surveyor) is { Type: GoalType.ServeyBodies } share && _order.Swept?.Contains(share.TargetEntityID) != true)
                early.Add(share.TargetEntityID + " " + Describe());
            // A pass is a warp with no burn into orbit behind it.
            if (Holding(_sentinel) is { Type: GoalType.Scout, SweepRoute.Count: > 0 }
                && _sentinel.Blob<ActionQueueDB>().ActionList.Where(a => !a.IsFinished).ToList() is [Pulsar4X.Movement.WarpMoveAction])
                passed = true;
            return false;
        });

        Assert.That(early, Is.Empty);
        Assert.That(passed, Is.EqualTo(nav > 0), "only a skilled navigator chains a pass");
        Assert.That(_order.Status, Is.EqualTo(GoalStatus.Completed), Describe());
        Assert.That(_order.Message, Is.EqualTo("nothing left to survey"));
        Assert.That(_order.Swept, Is.EquivalentTo(new[] { _inner.Id, _middle.Id, _outer.Id }));

        // Give the last ones time to stand down.
        _sys.ManagerSubpulses.ProcessSystem(_sys.StarSysDateTime + TimeSpan.FromDays(3));
        foreach (var ship in new[] { _guardian, _sentinel, _falcon })
        {
            Assert.That(Holding(ship)!.Status, Is.EqualTo(GoalStatus.Completed), Describe());
            if (ship.TryGetDataBlob<OrbitDB>(out var orbit))
                Assert.That(orbit.Eccentricity, Is.LessThan(0.05), ship.GetName(_faction.Id) + " is parked. " + Describe());
        }
    }

    [Test]
    public void AContactOnTheWay_CallsTheSurveyorHomeAtOnce_WithItsEscort()
    {
        MixedFleet();
        FlagOfficer().Doctrine = new OfficerDoctrine { Caution = 0.9f };
        AgentProcessor.AssignGoal(_fleet, _order);
        Fly(20, () => _surveyor.GetSOIParentEntity() is { } at && at != _gate && at != _star);
        Assert.That(_surveyor.GetSOIParentEntity(), Is.Not.EqualTo(_gate), Describe());

        Contact(_star, 3e10);
        _sys.ManagerSubpulses.ProcessSystem(_sys.StarSysDateTime + TimeSpan.FromMinutes(20));
        Assert.That(Holding(_surveyor)?.Type, Is.EqualTo(GoalType.MoveTo), Describe());

        Fly(20, () => FleetSurveySystemPlan.IsAt(_surveyor, _gate) && FleetSurveySystemPlan.IsAt(_sentinel, _gate));
        Assert.That(FleetSurveySystemPlan.IsAt(_surveyor, _gate), Is.True, Describe());
        Assert.That(FleetSurveySystemPlan.IsAt(_sentinel, _gate), Is.True, Describe());
        Assert.That(_order.Status, Is.EqualTo(GoalStatus.Active), "the survey goes on when the contact is gone");

        _sys.GetSensorContacts(_faction.Id).RemoveContact(_sys.GetSensorContacts(_faction.Id).GetAllContactIds().Single());
        Fly(60);
        Assert.That(_order.Status, Is.EqualTo(GoalStatus.Completed), Describe());
    }

    [Test]
    public void AShipThatLightsUsUpIsAContact_SeenOrNot()
    {
        MixedFleet();
        Take(PlanOnce());
        FlagOfficer().Doctrine = new OfficerDoctrine { Caution = 0.9f };
        var raider = Contact(_star, 3e10);
        _sys.GetSensorContacts(_faction.Id).RemoveContact(raider.Id);
        Assert.That(PlanOnce().SubGoals.Any(s => s.Goal.Type == GoalType.MoveTo), Is.False);

        Emcon.NotePainted(_guardian, raider, _epoch);
        Assert.That(ShareOf(PlanOnce(), _surveyor)?.Type, Is.EqualTo(GoalType.MoveTo));
    }

    [Test]
    public void AnIndependentOfficerMovesTheSurveyorOffABodyAContactComesNear()
    {
        MixedFleet();
        Take(PlanOnce());
        var share = Holding(_surveyor)!;
        Assert.That(_sys.TryGetEntityById(share.TargetEntityID, out var body), Is.True);
        Contact(body);
        Assert.That(ShareOf(PlanOnce(), _surveyor), Is.Null, "a balanced one lets it finish");

        FlagOfficer().Doctrine = new OfficerDoctrine { Initiative = 0.9f };
        var moved = ShareOf(PlanOnce(), _surveyor);
        Assert.That(moved?.Type, Is.EqualTo(GoalType.ServeyBodies));
        Assert.That(moved!.TargetEntityID, Is.Not.EqualTo(body.Id));
    }

    [Test]
    public void TheFlagOfficerAnnouncesTheSweep()
    {
        int human = Game.LocalHumanFactionId;
        Game.LocalHumanFactionId = _faction.Id;
        try
        {
            MixedFleet(command: 30);
            PlanOnce();
            Game.CaptainReports.Post(Game);
            Assert.That(FactionComms.Of(_faction).Messages.Single().Body,
                Does.Match("^Sending Sentinel ahead to sweep \\w+ before committing the survey ships\\.$"));
        }
        finally
        {
            Game.LocalHumanFactionId = human;
        }
    }
}
