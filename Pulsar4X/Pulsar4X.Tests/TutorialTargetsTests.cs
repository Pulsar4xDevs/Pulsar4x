using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// The tutorial's button outline: which of a step's targets is outlined, given what the client drew last frame
/// (<see cref="TutorialTargets"/>).
/// </summary>
[TestFixture]
public class TutorialTargetsTests
{
    const string Path = "toolbar:colony | card-colony:7 > colony-tab:Production > production-new-job";

    [Test]
    public void Parse_SplitsLevelsAndAlternatives()
    {
        var levels = TutorialTargets.Parse(Path);
        Assert.That(levels, Has.Count.EqualTo(3));
        Assert.That(levels[0], Is.EqualTo(new[] { "toolbar:colony", "card-colony:7" }));
        Assert.That(levels[2], Is.EqualTo(new[] { "production-new-job" }));
        Assert.That(TutorialTargets.Parse(null), Is.Empty);
    }

    [Test]
    public void Lit_IsTheDeepestDrawnLevel_WithEveryDrawnAlternative()
    {
        var levels = TutorialTargets.Parse(Path);

        Assert.That(TutorialTargets.Lit(levels, new HashSet<string> { "toolbar:colony", "card-colony:7" }),
            Is.EquivalentTo(new[] { "toolbar:colony", "card-colony:7" }), "both openers, when the window is shut");
        Assert.That(TutorialTargets.Lit(levels, new HashSet<string> { "toolbar:colony" }),
            Is.EquivalentTo(new[] { "toolbar:colony" }), "only what is on screen");
        Assert.That(TutorialTargets.Lit(levels, new HashSet<string> { "toolbar:colony", "colony-tab:Production" }),
            Is.EquivalentTo(new[] { "colony-tab:Production" }), "the window is open on another tab");
        Assert.That(TutorialTargets.Lit(levels, new HashSet<string> { "toolbar:colony", "colony-tab:Production", "production-new-job" }),
            Is.EquivalentTo(new[] { "production-new-job" }), "the step's own button");
        Assert.That(TutorialTargets.Lit(levels, new HashSet<string> { "something-else" }), Is.Empty);
    }

    [Test]
    public void OnlyTheLastLevel_IsFinal()
    {
        var levels = TutorialTargets.Parse("selector-body:3 > card-zoom:3 | card-pin:3");
        Assert.That(TutorialTargets.IsFinal(levels, "card-pin:3"), Is.True);
        Assert.That(TutorialTargets.IsFinal(levels, "card-zoom:3"), Is.True);
        Assert.That(TutorialTargets.IsFinal(levels, "selector-body:3"), Is.False);
    }
}
