using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// A nose (or stern) the design chooses in its Layout Rules is the nose it gets. The solver used to drop any shaped end that
/// added a layout error back to plainer ends, the design's own choice included, so on a ship with a fore weapon (the Expanse
/// Skiff-class Gunboat) every nose setting gave the same cut hull. A nose from the faction's house style is kept the same way;
/// one from the defaults (or a preset) still falls back.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NoseRuleTests
{
    [Test]
    public void ADesignsOwnNose_ChangesTheHull_EvenWhenItBlocksAnArc_WhileTheDefaultsNoseStillFallsBack()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        var design = created.Faction.GetDataBlob<FactionInfoDB>().ShipDesigns.Values.Single(d => d.Name == "Skiff-class Gunboat");
        var styleId = ShipDesignLayout.StyleFor(design).Id;

        design.LayoutStyleOverrides = null;
        var house = design.Relayout(data);
        Assert.That(ShipDesignLayout.StyleFor(design).NoseShape, Is.EqualTo(HullEndShape.Rounded), "the defaults ask for a rounded nose");
        Assert.That(house.Ends.Nose, Is.EqualTo(HullEndShape.Cut45), "which would block the fore gun, so the defaults' nose falls back");
        int houseErrors = design.LayoutProblems(data).Count(p => p.StartsWith("Error"));

        double NoseTip(HullEndShape shape, double fineness)
        {
            design.LayoutStyleOverrides = new LayoutStyle { Id = styleId, NoseShape = shape, NoseFineness = fineness };
            var layout = design.Relayout(data);
            Assert.That(layout.Ends.Nose, Is.EqualTo(shape), shape + ": the design's own nose is kept");
            return layout.ArmorOutlineM.Bounds.MaxX;
        }

        double cut = NoseTip(HullEndShape.Cut45, 0.5);
        double rounded = NoseTip(HullEndShape.Rounded, 0.5);
        double blunt = NoseTip(HullEndShape.Blunt, 0.5);
        double longRounded = NoseTip(HullEndShape.Rounded, 2);
        TestContext.Out.WriteLine($"nose tip x: cut {cut:0.00}, blunt {blunt:0.00}, rounded {rounded:0.00}, rounded 2.0 {longRounded:0.00} m");
        Assert.That(cut, Is.EqualTo(house.ArmorOutlineM.Bounds.MaxX).Within(1e-9));
        Assert.That(blunt, Is.GreaterThan(cut), "a blunt nose runs past the cut");
        Assert.That(rounded, Is.GreaterThan(blunt), "a rounded one further");
        Assert.That(longRounded, Is.GreaterThan(rounded), "and fineness lengthens it");
        // With the side guns amidships (item 11) the long nose may block no arc; any it does block is shown, not hidden.
        Assert.That(design.LayoutProblems(data).Count(p => p.StartsWith("Error")), Is.GreaterThanOrEqualTo(houseErrors),
            "the arc the nose blocks is shown, not hidden");

        design.LayoutStyleOverrides = null;
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Cut45), "inheriting again falls back again");
    }

    [Test]
    public void AHouseStylesNose_IsKept_AndItsErrorShown_LikeTheDesignsOwn()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.GetDataBlob<FactionInfoDB>();
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Skiff-class Gunboat");
        design.LayoutStyleOverrides = null;
        var plain = design.Relayout(data);
        Assume.That(plain.Ends.Nose, Is.EqualTo(HullEndShape.Cut45), "the defaults' rounded nose falls back");
        int plainErrors = design.LayoutProblems(data).Count(p => p.StartsWith("Error"));

        info.LayoutStyles.Add(new LayoutStyle { Id = "house-rounded", Name = "House Rounded", NoseShape = HullEndShape.Rounded, NoseFineness = 0.5 });
        design.LayoutStyleId = "house-rounded";
        Assert.That(ShipDesignLayout.StyleFor(design).KeepEnds, Is.True, "the house style sets the nose");
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Rounded), "the house style's nose is kept");
        Assert.That(design.LayoutProblems(data).Count(p => p.StartsWith("Error")), Is.GreaterThan(plainErrors),
            "the arc the house style's nose blocks is shown, not hidden");

        // A house style that leaves the ends to the defaults keeps nothing: the defaults' nose still falls back.
        info.LayoutStyles.Add(new LayoutStyle { Id = "house-no-ends", Name = "House No Ends", BulkheadGapM = 0.2 });
        design.LayoutStyleId = "house-no-ends";
        Assert.That(ShipDesignLayout.StyleFor(design).KeepEnds, Is.False);
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Cut45));
    }
}
