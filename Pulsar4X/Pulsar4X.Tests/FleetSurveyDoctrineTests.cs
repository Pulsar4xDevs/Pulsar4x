using System;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Comms;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.GeoSurveys;
using Pulsar4X.People;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>How the Flag Officer's doctrine changes a system survey, and what they say about it.</summary>
public class FleetSurveyDoctrineTests : FleetSurveyTestBase
{
    static readonly OfficerDoctrine Cautious = new() { Caution = 0.9f };
    static readonly OfficerDoctrine Bold = new() { Caution = 0.1f };

    string[] Notes()
    {
        Game.CaptainReports.Post(Game);
        return FactionComms.Of(_faction).Messages.Select(m => m.Body).ToArray();
    }

    [Test]
    public void EveryPersonGetsADoctrine_TheSameForTheSameSeed_AndItIsSaved()
    {
        var first = CommanderFactory.Create(_sys, _faction.Id, new CommanderDB("A", 1, CommanderTypes.Civilian) { PortraitSeed = 1234 }).Blob<CommanderDB>();
        var again = CommanderFactory.Create(_sys, _faction.Id, new CommanderDB("B", 1, CommanderTypes.Navy) { PortraitSeed = 1234 }).Blob<CommanderDB>();
        Assert.That(first.Doctrine, Is.Not.Null);
        Assert.That(again.Doctrine!.Caution, Is.EqualTo(first.Doctrine!.Caution));
        Assert.That(again.Doctrine.Sensors, Is.EqualTo(first.Doctrine.Sensors));
        Assert.That(again.Doctrine.Initiative, Is.EqualTo(first.Doctrine.Initiative));

        var many = Enumerable.Range(1, 3000).Select(OfficerDoctrine.FromSeed).ToList();
        Assert.That(many.Count(d => d.Cautious), Is.InRange(850, 1150));
        Assert.That(many.Count(d => d.Bold), Is.InRange(850, 1150));
        Assert.That(many.All(d => d.Caution is >= 0 and <= 1 && d.Sensors is >= 0 and <= 1 && d.Initiative is >= 0 and <= 1));

        var loaded = JsonConvert.DeserializeObject<OfficerDoctrine>(JsonConvert.SerializeObject(first.Doctrine))!;
        Assert.That(loaded.Caution, Is.EqualTo(first.Doctrine.Caution));
        Assert.That(((CommanderDB)first.Clone()).Doctrine!.Initiative, Is.EqualTo(first.Doctrine.Initiative));
    }

    [Test]
    public void TheAxesReadInWords()
    {
        var words = new OfficerDoctrine { Caution = 0.9f, Sensors = 0.1f, Initiative = 0.5f }.Describe();
        Assert.That(words.Select(w => w.Label), Is.EqualTo(new[] { "Cautious", "Silent", "Balanced" }));
    }

    [TestCase(1.5, 2)]
    [TestCase(1.0, 1)]
    [TestCase(0.5, 1)]
    [TestCase(0.49, 0)]
    [TestCase(0, 0)]
    public void WarshipsFor_IsWhatTheShareOutGives(double demand, int ships)
        => Assert.That(SurveyDoctrine.WarshipsFor(demand), Is.EqualTo(ships));

    [Test]
    public void ACautiousOfficerSendsOnlyWhatCanBeEscorted_ABoldOneSendsThemAll()
    {
        Add(Warship("Guardian"));
        Add(Warship("Sentinel"));
        var one = Add(Surveyor("One"));
        var two = Add(Surveyor("Two"));
        int Out(PlanResult plan) => new[] { one, two }.Count(ship => ShareOf(plan, ship) != null);

        FlagOfficer().Doctrine = Cautious;
        var careful = PlanOnce();
        Assert.That(Out(careful), Is.EqualTo(1));
        Assert.That(careful.SubGoals.Count(s => s.Goal.Type == GoalType.Defend), Is.EqualTo(2));

        FlagOfficer().Doctrine = Bold;
        var quick = PlanOnce();
        Assert.That(Out(quick), Is.EqualTo(2));
        Assert.That(quick.SubGoals.Where(s => s.Goal.Type == GoalType.Defend).Select(s => s.Goal.TargetEntityID),
            Is.EquivalentTo(new[] { one.Id, two.Id }));
    }

    [Test]
    public void ACautiousOfficerWithNoWarships_StillSendsEverybody()
    {
        Add(Surveyor("One"));
        Add(Surveyor("Two"));
        FlagOfficer().Doctrine = Cautious;
        Assert.That(PlanOnce().SubGoals.Count, Is.EqualTo(2));
    }

    [TestCase(0.1f, EmconLevel.PassiveOnly)]
    [TestCase(0.5f, EmconLevel.Silent)]
    [TestCase(0.9f, EmconLevel.Active)]
    public void TheSensorDoctrineSetsTheEmissionControl_OnlyWhenTheOrderStarts(float sensors, EmconLevel expected)
    {
        var ship = Add(Surveyor("Vigilant"));
        FlagOfficer().Doctrine = new OfficerDoctrine { Sensors = sensors };
        Emcon.Set(_fleet, EmconLevel.Silent);
        Take(PlanOnce());
        Assert.That(Emcon.LevelOf(ship), Is.EqualTo(expected));

        Emcon.Set(_fleet, EmconLevel.Silent);
        PlanOnce();
        Assert.That(Emcon.LevelOf(ship), Is.EqualTo(EmconLevel.Silent), "the player's change stands");
    }

    [Test]
    public void ACautiousOfficerCallsTheUnarmedSurveyorBack_WithItsEscort()
    {
        var cruiser = Add(Surveyor("Resolute", guns: 3));
        var escort = Add(Warship("Sentinel"));
        var unarmed = Add(Surveyor("Vigilant"));
        Take(PlanOnce());
        Assert.That(Holding(unarmed)!.Type, Is.EqualTo(GoalType.ServeyBodies));

        FlagOfficer().Doctrine = Cautious;
        Contact(_star, 3e10);
        var plan = PlanOnce();

        Assert.That(ShareOf(plan, unarmed)?.Type, Is.EqualTo(GoalType.MoveTo));
        Assert.That(ShareOf(plan, unarmed)!.TargetEntityID, Is.EqualTo(_gate.Id));
        Assert.That(ShareOf(plan, unarmed)!.Recall, Is.True);
        Assert.That(ShareOf(plan, cruiser), Is.Null, "it keeps its body");
        Assert.That(ShareOf(plan, escort), Is.Null, "it stays with its ward");
        Assert.That(plan.Message, Does.Contain("called back"));
    }

    [Test]
    public void AnOfficerByTheBookStartsNothingNew_UntilTheOrderIsGivenAgain()
    {
        var surveyor = Add(Surveyor("Vigilant"));
        FlagOfficer().Doctrine = new OfficerDoctrine { Initiative = 0.1f };
        Take(PlanOnce());
        MarkSurveyed(_outer);
        Holding(surveyor)!.Status = GoalStatus.Completed;
        Contact(_star, 3e10);

        var plan = PlanOnce();
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), "the order is not over");
        Assert.That(plan.SubGoals, Is.Empty);
        Assert.That(plan.Message, Does.Contain("Holding"));

        _order = new Goal(GoalType.SurveySystem) { TargetEntityID = _star.Id };
        Assert.That(ShareOf(PlanOnce(), surveyor), Is.Not.Null);
    }

    [Test]
    public void ABodyWithAContactNearItWaits_UnlessTheOfficerIsBold()
    {
        var surveyor = Add(Surveyor("Vigilant"));
        MarkSurveyed(_inner);
        MarkSurveyed(_middle);
        Contact(_outer);

        var plan = PlanOnce();
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(ShareOf(plan, surveyor), Is.Null);

        FlagOfficer().Doctrine = Bold;
        Assert.That(ShareOf(PlanOnce(), surveyor)?.TargetEntityID, Is.EqualTo(_outer.Id));
    }

    [Test]
    public void TheFlagOfficerSaysWhoGoesWhere_AndWhatAContactChanges_OnceEach()
    {
        int human = Game.LocalHumanFactionId;
        Game.LocalHumanFactionId = _faction.Id;
        try
        {
            Add(Surveyor("Resolute", guns: 3));
            Add(Warship("Sentinel"));
            Add(Surveyor("Vigilant"));
            Take(PlanOnce());
            Assert.That(Notes(), Is.EqualTo(new[]
                { "Detaching Sentinel to escort Vigilant; Resolute surveying independently; holding the rest at Gate." }));
            Assert.That(FactionComms.Of(_faction).Messages[0].SpeakerTitle, Does.StartWith("Flag Officer"));

            FlagOfficer().Doctrine = Cautious;
            Contact(_star, 3e10);
            PlanOnce();
            PlanOnce();
            var notes = Notes();
            Assert.That(notes, Has.Length.EqualTo(2));
            Assert.That(notes[1], Does.Match("^Unexpected contact on bearing \\d{3}: pulling the unarmed surveyors back to Gate, screening with Sentinel\\.$"));
        }
        finally
        {
            Game.LocalHumanFactionId = human;
        }
    }
}
