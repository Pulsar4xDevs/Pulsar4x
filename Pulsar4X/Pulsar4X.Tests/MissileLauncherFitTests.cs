using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Missile designer launcher fit: calibre and length limits (mass is no limit), unknown limits, ordering, and reading a launcher design. No ImGui.</summary>
[TestFixture]
public class MissileLauncherFitTests
{
    Pulsar4X.Engine.Game.Scope _scope;

    [SetUp]
    public void EnterGame() => _scope = MissileDesignerTestGame.Enter();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    static MissileLauncherSpec Launcher(string name, double calibre_mm, double length_m, bool obsolete = false)
        => new("id-" + name, name, 30, calibre_mm, length_m, obsolete);

    [Test]
    public void AMissileInsideEveryLimit_Fits()
    {
        var result = MissileLauncherFit.Check(Launcher("tube", 250, 3), 0.2, 2);
        Assert.That(result.Fits);
        Assert.That(result.Problems, Is.Empty);
    }

    [Test]
    public void EachLimit_IsReportedOnItsOwn()
    {
        var result = MissileLauncherFit.Check(Launcher("tube", 100, 1), 0.2, 2);
        Assert.That(result.Fits, Is.False);
        Assert.That(result.Problems, Has.Count.EqualTo(2));
        Assert.That(result.Problems[0], Does.StartWith("Too wide"));
        Assert.That(result.Problems[1], Does.StartWith("Too long"));
    }

    [Test]
    public void AnUnknownLimit_IsNotChecked()
    {
        var result = MissileLauncherFit.Check(Launcher("old", double.NaN, double.NaN), 9, 90);
        Assert.That(result.Fits);
    }

    [Test]
    public void ExactlyAtTheLimit_Fits()
    {
        Assert.That(MissileLauncherFit.Check(Launcher("tube", 200, 2), 0.2, 2).Fits);
    }

    [Test]
    public void CheckAll_PutsFittingThenCurrentThenByName()
    {
        var results = MissileLauncherFit.CheckAll(new[]
        {
            Launcher("small", 100, 3),
            Launcher("zeta", 250, 3),
            Launcher("alpha", 250, 3, obsolete: true),
            Launcher("beta", 250, 3),
        }, 0.2, 2);

        Assert.That(results.Select(r => r.Launcher.Name), Is.EqualTo(new[] { "beta", "zeta", "alpha", "small" }));
    }

    [Test]
    public void FromDesign_ReadsVelocityCalibreAndLengthFromTheAttribute()
    {
        var design = new ComponentDesign { Name = "Missile Tube", UniqueID = "tube-1", IsObsolete = true };
        design.AttributesByType[typeof(MissileLauncherAtb)] = new MissileLauncherAtb(40, 0, 250, 3, 20000, 18);

        var spec = MissileLauncherSpec.FromDesign(design)!;

        Assert.That(spec.Name, Is.EqualTo("Missile Tube"));
        Assert.That(spec.LaunchVelocity_ms, Is.EqualTo(40));
        Assert.That(spec.MaxCalibre_mm, Is.EqualTo(250));
        Assert.That(spec.MaxLength_m, Is.EqualTo(3));
        Assert.That(spec.IsObsolete);
    }

    [Test]
    public void FromDesign_OfALauncherFromBeforeTheRework_GivesNaNLimits_AndANonLauncherGivesNull()
    {
        var design = new ComponentDesign { Name = "Tube", UniqueID = "t" };
        design.AttributesByType[typeof(MissileLauncherAtb)] = new MissileLauncherAtb();
        var spec = MissileLauncherSpec.FromDesign(design)!;
        Assert.That(double.IsNaN(spec.MaxCalibre_mm) && double.IsNaN(spec.MaxLength_m) && double.IsNaN(spec.LaunchVelocity_ms));

        Assert.That(MissileLauncherSpec.FromDesign(new ComponentDesign { Name = "Box", UniqueID = "b" }), Is.Null);
    }
}
