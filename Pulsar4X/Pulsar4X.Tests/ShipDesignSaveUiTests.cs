using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Jon, 11 Dec 2026: editing a ship design that has been built (not a prototype, DesignVersion above 0) saves a copy. The designer's save button says so,
/// and after the save the new design is selected by id, since the server may rename the copy.
/// </summary>
[TestFixture]
public class ShipDesignSaveUiTests
{
    [Test]
    public void Label_SaysSaveAsCopy_OnlyWhenTheSaveMakesACopy()
    {
        Assert.That(ShipDesignSaveUi.Label(true), Is.EqualTo("Save as Copy"));
        Assert.That(ShipDesignSaveUi.Label(false), Is.EqualTo("Save Design"));
        Assert.That(ShipDesignSaveUi.CopyTooltip(3), Does.Contain("original design is kept").And.Contain("has been built")
            .And.Contain("not a prototype, version 3"));
    }

    [Test]
    public void SelectAfterSave_PicksTheNewId_ElseTheEditedOne()
    {
        var before = new[] { "a", "b" };
        Assert.That(ShipDesignSaveUi.SelectAfterSave("a", before, new[] { "a", "b", "c" }), Is.EqualTo("c"), "a copy was made");
        Assert.That(ShipDesignSaveUi.SelectAfterSave(null, before, new[] { "c", "a", "b" }), Is.EqualTo("c"), "a new design");
        Assert.That(ShipDesignSaveUi.SelectAfterSave("a", before, new[] { "a", "b" }), Is.EqualTo("a"), "saved in place");
        Assert.That(ShipDesignSaveUi.SelectAfterSave(null, before, new[] { "a", "b" }), Is.Null);
    }
}
