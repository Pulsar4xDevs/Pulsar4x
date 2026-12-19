using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>Layout styles: design overrides layered on a faction style, defaults for unset fields, and the built-in presets.</summary>
[TestFixture]
public class LayoutStyleTests
{
    [Test]
    public void DesignOverride_WinsWhereSet_AndFallsBackToFactionElsewhere()
    {
        var faction = LayoutStylePresets.BalancedWarship;
        var design = new LayoutStyle
        {
            Id = "frigate-mk2",
            Scope = LayoutStyleScope.Design,
            TargetAspect = 6,
            SolarFace = LayoutFace.Fore,
            SpacedArmor = false,
        };
        var resolved = LayoutStyle.Resolve(faction, design);

        Assert.That(resolved.Id, Is.EqualTo("frigate-mk2"));
        Assert.That(resolved.Scope, Is.EqualTo(LayoutStyleScope.Design));
        Assert.That(resolved.Name, Is.EqualTo(faction.Name));
        Assert.That(resolved.TargetAspect, Is.EqualTo(6));
        Assert.That(resolved.SolarFace, Is.EqualTo(LayoutFace.Fore));
        Assert.That(resolved.SpacedArmor, Is.False);
        Assert.That(resolved.CoreOrderForeToAft, Is.EqualTo(faction.CoreOrderForeToAft));
        Assert.That(resolved.ProtectFirst, Is.EqualTo(faction.ProtectFirst));
        Assert.That(resolved.SensorFace, Is.EqualTo(faction.SensorFace));
        Assert.That(resolved.BulkheadGapM, Is.EqualTo(faction.BulkheadGapM));
        Assert.That(resolved.SpacedArmorGapM, Is.EqualTo(faction.SpacedArmorGapM));
        Assert.That(resolved.Symmetric, Is.EqualTo(faction.Symmetric));
    }

    [Test]
    public void NoOverride_ResolvesToTheFactionStyle()
    {
        var faction = LayoutStylePresets.SlimFreighter;
        Assert.That(LayoutStyle.Merge(faction, null), Is.SameAs(faction));
        var resolved = LayoutStyle.Resolve(faction);
        Assert.That(resolved.Id, Is.EqualTo(faction.Id));
        Assert.That(resolved.Scope, Is.EqualTo(LayoutStyleScope.Faction));
        Assert.That(resolved.TargetAspect, Is.EqualTo(faction.TargetAspect));
        Assert.That(resolved.BulkheadGapM, Is.EqualTo(faction.BulkheadGapM));
    }

    [Test]
    public void FieldsUnsetEverywhere_ComeFromTheDefaults()
    {
        var bare = new LayoutStyle { Id = "bare" };
        var over = new LayoutStyle { Id = "over", Symmetric = false };
        var resolved = LayoutStyle.Resolve(bare, over);
        var d = ResolvedLayoutStyle.Defaults;
        Assert.That(resolved.Name, Is.EqualTo("over"));
        Assert.That(resolved.Symmetric, Is.False);
        Assert.That(resolved.TargetAspect, Is.EqualTo(d.TargetAspect));
        Assert.That(resolved.CoreOrderForeToAft, Is.EqualTo(d.CoreOrderForeToAft));
        Assert.That(resolved.SolarFace, Is.EqualTo(d.SolarFace));
        Assert.That(resolved.BulkheadGapM, Is.EqualTo(d.BulkheadGapM));
        Assert.That(resolved.Problems(), Is.Empty);
    }

    [Test]
    public void Presets_AreValid()
    {
        Assert.That(LayoutStylePresets.All, Has.Count.GreaterThanOrEqualTo(2));
        Assert.That(LayoutStylePresets.All, Does.Contain(LayoutStylePresets.BalancedWarship));
        Assert.That(LayoutStylePresets.All, Does.Contain(LayoutStylePresets.SlimFreighter));
        Assert.That(LayoutStylePresets.All.Select(p => p.Id), Is.Unique);
        foreach (var preset in LayoutStylePresets.All)
        {
            Assert.That(preset.Scope, Is.EqualTo(LayoutStyleScope.Faction), preset.Id);
            Assert.That(preset.TargetAspect, Is.Not.Null, preset.Id + " sets every field");
            Assert.That(preset.CoreOrderForeToAft, Is.Not.Null, preset.Id);
            Assert.That(preset.ProtectFirst, Is.Not.Null, preset.Id);
            Assert.That(preset.SolarFace, Is.Not.Null, preset.Id);
            Assert.That(preset.SensorFace, Is.Not.Null, preset.Id);
            Assert.That(preset.BulkheadGapM, Is.Not.Null, preset.Id);
            Assert.That(preset.SpacedArmor, Is.Not.Null, preset.Id);
            Assert.That(preset.Symmetric, Is.Not.Null, preset.Id);
            var resolved = LayoutStyle.Resolve(preset);
            Assert.That(resolved.Problems(), Is.Empty, preset.Id);
            Assert.That(resolved.CoreOrderForeToAft.Last(), Is.EqualTo(CoreCategory.Engines), preset.Id);
        }
        Assert.That(LayoutStylePresets.SlimFreighter.TargetAspect, Is.GreaterThan(LayoutStylePresets.BalancedWarship.TargetAspect));
    }

    [Test]
    public void Problems_ReportsABrokenStyle()
    {
        var broken = ResolvedLayoutStyle.Defaults with
        {
            TargetAspect = 0,
            CoreOrderForeToAft = new[] { CoreCategory.Crew, CoreCategory.Crew },
            SolarFace = LayoutFace.None,
            BulkheadGapM = -1,
            SpacedArmor = true,
            SpacedArmorGapM = 0,
            SideSlopeDeg = 5,
        };
        Assert.That(broken.Problems(), Has.Count.EqualTo(6));
        Assert.That(broken.Problems(), Has.Some.Contains("SideSlopeDeg"));
    }
}
