using GameEngine.Engine.Orders;
using NUnit.Framework;

namespace Pulsar4X.Tests;

/// <summary>The record behind a decision: one set of factors, read as numbers by the dev tools and as a sentence by the player.</summary>
[TestFixture]
public class GoalChoiceTests
{
    static GoalChoice Refuel() => new()
    {
        Job = "Refuel at Ceres Depot",
        Base = 0.2,
        Urgency = 1.5,
        Convenience = 1.4,
        RunnerUp = "Haul",
        RunnerUpScore = 0.35,
    };

    [Test]
    public void Score_IsTheProductOfTheSixFactors()
    {
        var choice = new GoalChoice { Base = 0.5, Urgency = 2, Convenience = 0.8, Memory = 1.1, Neglect = 1.5, Commitment = 1.25 };
        Assert.That(choice.Score, Is.EqualTo(0.5 * 2 * 0.8 * 1.1 * 1.5 * 1.25).Within(1e-12));
    }

    [Test]
    public void Numbers_ShowEveryFactorAndTheRunnerUp()
        => Assert.That(Refuel().Numbers(), Is.EqualTo(
            "Refuel at Ceres Depot 0.42 = base 0.20 × urgency 1.50 × ease 1.40 × memory 1.00 × neglect 1.00 × commit 1.00 | next: Haul 0.35"));

    [Test]
    public void Sentence_NamesTheFactorFurthestFromOne_AndACloseRunnerUp()
    {
        var choice = Refuel();
        Assert.That(choice.Sentence(), Is.EqualTo("Chose Refuel at Ceres Depot over Haul: it is needed soon."));

        choice.Convenience = 0.3;
        Assert.That(choice.Sentence(), Does.Contain("it is far"));

        choice.RunnerUpScore = 0.01;
        Assert.That(choice.Sentence(), Does.Not.Contain("Haul"), "a distant second is not worth a word");

        choice.Memory = 0.2;
        Assert.That(choice.Sentence(), Does.Contain("nothing safer"));
        choice.Neglect = 8;
        Assert.That(choice.Sentence(), Does.Contain("waited long enough"));
    }

    [Test]
    public void Sentence_FallsBackToTheUsualWork_WhenNothingStandsOut()
        => Assert.That(new GoalChoice { Job = "Haul", Base = 0.4 }.Sentence(), Is.EqualTo("Chose Haul: it is this unit's usual work."));
}
