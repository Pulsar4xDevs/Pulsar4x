using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// A nose (or stern) the design chooses in its Layout Rules is the nose it gets. The solver used to drop any shaped end that
/// added a layout error back to plainer ends, the design's own choice included, so on a ship with a fore weapon (the Expanse
/// Skiff-class Gunboat) every nose setting gave the same cut hull. A nose from the faction's house style is kept the same way,
/// and since the designer overhaul (Q3) so is one from the defaults or a preset: the rounded nose is never swapped quietly.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NoseRuleTests
{
    [Test]
    public void ADesignsOwnNose_ChangesTheHull_EvenWhenItBlocksAnArc_AndTheDefaultsNoseIsKeptToo()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns.Values.Single(d => d.Name == "Skiff-class Gunboat");
        var styleId = ShipDesignLayout.StyleFor(design).Id;

        design.LayoutStyleOverrides = null;
        var house = design.Relayout(data);
        Assert.That(ShipDesignLayout.StyleFor(design).NoseShape, Is.EqualTo(HullEndShape.Rounded), "the defaults ask for a rounded nose");
        Assert.That(house.Ends.Nose, Is.EqualTo(HullEndShape.Rounded), "kept, even where it blocks the fore gun (Q3)");
        int houseErrors = design.LayoutProblems(data).Count(p => p.StartsWith("Error"));

        // One layout, the long rounded one, where the fore gun and sensor have moved aft and leave the nose room: only the
        // nose shape changes, so the nose's own reach is measured without the parts moving between layouts. Laid out again
        // for each nose, the rounded nose pushes them aft, and the tips of those different layouts do not compare.
        design.LayoutStyleOverrides = new LayoutStyle { Id = styleId, NoseShape = HullEndShape.Rounded, NoseFineness = 2 };
        var single = design.Relayout(data);
        design.LayoutStyleOverrides = null;
        double NoseTip(HullEndShape shape, double fineness)
        {
            var layout = ShipDesignLayout.Recontour(design, single with { Ends = single.Ends with { Nose = shape, NoseFineness = fineness } }, data);
            Assert.That(layout.Ends.Nose, Is.EqualTo(shape), shape + ": the nose asked for is wrapped");
            Assert.That(layout.Slots.Select(s => (s.SlotId, s.RectM)), Is.EqualTo(single.Slots.Select(s => (s.SlotId, s.RectM))), "same layout");
            return layout.ArmorOutlineM.Bounds.MaxX;
        }

        double cut = NoseTip(HullEndShape.Cut45, 0.5);
        double rounded = NoseTip(HullEndShape.Rounded, 0.5);
        double blunt = NoseTip(HullEndShape.Blunt, 0.5);
        double longRounded = NoseTip(HullEndShape.Rounded, 2);
        TestContext.Out.WriteLine($"nose tip x on one layout: cut {cut:0.00}, blunt {blunt:0.00}, rounded {rounded:0.00}, rounded 2.0 {longRounded:0.00} m");
        // The design's own choices are still kept when it is laid out again.
        foreach (var (shape, fineness) in new[] { (HullEndShape.Cut45, 0.5), (HullEndShape.Blunt, 0.5), (HullEndShape.Rounded, 0.5), (HullEndShape.Rounded, 2.0) })
        {
            design.LayoutStyleOverrides = new LayoutStyle { Id = styleId, NoseShape = shape, NoseFineness = fineness };
            Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(shape), shape + ": the design's own nose is kept");
        }
        design.LayoutStyleOverrides = new LayoutStyle { Id = styleId, NoseShape = HullEndShape.Rounded, NoseFineness = 2 };
        design.Relayout(data);
        Assert.That(blunt, Is.GreaterThan(cut), "a blunt nose runs past the cut");
        Assert.That(rounded, Is.GreaterThan(blunt), "a rounded one further");
        Assert.That(longRounded, Is.GreaterThan(rounded), "and fineness lengthens it");
        // With the side guns amidships (item 11) the long nose may block no arc; any it does block is shown, not hidden.
        Assert.That(design.LayoutProblems(data).Count(p => p.StartsWith("Error")), Is.GreaterThanOrEqualTo(houseErrors),
            "the arc the nose blocks is shown, not hidden");

        design.LayoutStyleOverrides = null;
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Rounded), "inheriting again gives the defaults' rounded nose");
    }

    [Test]
    public void AHouseStylesNose_IsKept_AndItsErrorShown_LikeTheDesignsOwn()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Skiff-class Gunboat");
        design.LayoutStyleOverrides = null;
        var plain = design.Relayout(data);
        Assume.That(plain.Ends.Nose, Is.EqualTo(HullEndShape.Rounded), "the defaults' rounded nose is kept (Q3)");
        int plainErrors = design.LayoutProblems(data).Count(p => p.StartsWith("Error"));

        info.LayoutStyles.Add(new LayoutStyle { Id = "house-rounded", Name = "House Rounded", NoseShape = HullEndShape.Rounded, NoseFineness = 0.5 });
        design.LayoutStyleId = "house-rounded";
        Assert.That(ShipDesignLayout.StyleFor(design).KeepEnds, Is.True, "the house style sets the nose");
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Rounded), "the house style's nose is kept");
        Assert.That(design.LayoutProblems(data).Count(p => p.StartsWith("Error")), Is.GreaterThanOrEqualTo(plainErrors),
            "the arc the house style's nose blocks is shown, not hidden");

        // A house style that leaves the ends to the defaults gets the defaults' nose, kept too.
        info.LayoutStyles.Add(new LayoutStyle { Id = "house-no-ends", Name = "House No Ends", BulkheadGapM = 0.2 });
        design.LayoutStyleId = "house-no-ends";
        Assert.That(ShipDesignLayout.StyleFor(design).KeepEnds, Is.False);
        Assert.That(design.Relayout(data).Ends.Nose, Is.EqualTo(HullEndShape.Rounded));
    }
}
