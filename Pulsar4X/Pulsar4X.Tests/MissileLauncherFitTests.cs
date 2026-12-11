using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Missile designer launcher fit: mass, calibre and length limits, unknown limits, ordering, and reading a launcher design. No ImGui.</summary>
[TestFixture]
public class MissileLauncherFitTests
{
    Pulsar4X.Engine.Game.Scope _scope;

    [SetUp]
    public void EnterGame() => _scope = MissileDesignerTestGame.Enter();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    static MissileLauncherSpec Launcher(string name, double mass, double calibre_mm, double length_m, bool obsolete = false)
        => new("id-" + name, name, mass, calibre_mm, length_m, obsolete);

    [Test]
    public void AMissileInsideEveryLimit_Fits()
    {
        var result = MissileLauncherFit.Check(Launcher("tube", 500, 250, 3), 100, 0.2, 2);
        Assert.That(result.Fits);
        Assert.That(result.Problems, Is.Empty);
    }

    [Test]
    public void EachLimit_IsReportedOnItsOwn()
    {
        var result = MissileLauncherFit.Check(Launcher("tube", 50, 100, 1), 100, 0.2, 2);
        Assert.That(result.Fits, Is.False);
        Assert.That(result.Problems, Has.Count.EqualTo(3));
        Assert.That(result.Problems[0], Does.StartWith("Too heavy"));
        Assert.That(result.Problems[1], Does.StartWith("Too wide"));
        Assert.That(result.Problems[2], Does.StartWith("Too long"));
    }

    [Test]
    public void AnUnknownLimit_IsNotChecked()
    {
        var result = MissileLauncherFit.Check(Launcher("old", 500, double.NaN, double.NaN), 100, 9, 90);
        Assert.That(result.Fits);
    }

    [Test]
    public void ExactlyAtTheLimit_Fits()
    {
        Assert.That(MissileLauncherFit.Check(Launcher("tube", 100, 200, 2), 100, 0.2, 2).Fits);
    }

    [Test]
    public void CheckAll_PutsFittingThenCurrentThenByName()
    {
        var results = MissileLauncherFit.CheckAll(new[]
        {
            Launcher("small", 10, 250, 3),
            Launcher("zeta", 500, 250, 3),
            Launcher("alpha", 500, 250, 3, obsolete: true),
            Launcher("beta", 500, 250, 3),
        }, 100, 0.2, 2);

        Assert.That(results.Select(r => r.Launcher.Name), Is.EqualTo(new[] { "beta", "zeta", "alpha", "small" }));
    }

    [Test]
    public void FromDesign_ReadsMassFromTheAttribute_AndCalibreAndLengthFromTheTemplateInputs()
    {
        var design = new ComponentDesign { Name = "Missile Tube", UniqueID = "tube-1", IsObsolete = true };
        design.AttributesByType[typeof(MissileLauncherAtb)] = new MissileLauncherAtb(500, 1, 1000);
        design.TemplatePropertyValues.Add((MissileLauncherSpec.CalibreProperty, typeof(double), 250.0));
        design.TemplatePropertyValues.Add((MissileLauncherSpec.LengthProperty, typeof(double), 3.0));

        var spec = MissileLauncherSpec.FromDesign(design)!;

        Assert.That(spec.Name, Is.EqualTo("Missile Tube"));
        Assert.That(spec.MaxMass_kg, Is.EqualTo(500));
        Assert.That(spec.MaxCalibre_mm, Is.EqualTo(250));
        Assert.That(spec.MaxLength_m, Is.EqualTo(3));
        Assert.That(spec.IsObsolete);
    }

    [Test]
    public void FromDesign_WithoutTheInputs_GivesNaNLimits_AndANonLauncherGivesNull()
    {
        var design = new ComponentDesign { Name = "Tube", UniqueID = "t" };
        design.AttributesByType[typeof(MissileLauncherAtb)] = new MissileLauncherAtb(500, 1, 1000);
        var spec = MissileLauncherSpec.FromDesign(design)!;
        Assert.That(double.IsNaN(spec.MaxCalibre_mm) && double.IsNaN(spec.MaxLength_m));

        Assert.That(MissileLauncherSpec.FromDesign(new ComponentDesign { Name = "Box", UniqueID = "b" }), Is.Null);
    }
}
