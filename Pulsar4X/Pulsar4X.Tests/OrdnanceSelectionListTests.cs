using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The launcher's ordnance combo in the component designer. Its loop never advanced the index, so every design
/// wrote row 0 and the other rows stayed null. No ImGui and no game.
/// </summary>
[TestFixture]
public class OrdnanceSelectionListTests
{
    static OrdnanceDesign Missile(string name) => new() { Name = name };

    [Test]
    public void EveryMissileDesign_GetsItsOwnRow_InOrder_WithNoNulls()
    {
        var first = Missile("Hornet");
        var second = Missile("Wasp");
        var third = Missile("Lance");
        var designs = new Dictionary<string, OrdnanceDesign>
        {
            [first.UniqueID] = first,
            [second.UniqueID] = second,
            [third.UniqueID] = third,
        };

        var (names, ordnances) = OrdnanceSelectionList.Build(designs);

        Assert.That(names, Is.EqualTo(new[] { "Hornet", "Wasp", "Lance" }));
        Assert.That(ordnances, Is.EqualTo(new[] { first, second, third }));
        Assert.That(ordnances, Has.None.Null);
    }

    [Test]
    public void NoMissileDesigns_GivesNoRows()
    {
        var (names, ordnances) = OrdnanceSelectionList.Build(new Dictionary<string, OrdnanceDesign>());
        Assert.That(names, Is.Empty);
        Assert.That(ordnances, Is.Empty);
    }

    /// <summary>
    /// The submunitions bay's Submunition Type is a missile id (a string). Reading it as a number threw
    /// "Unexpected Result data Type System.String is not double or int" when the designer drew it.
    /// </summary>
    [Test]
    public void SubmunitionsBay_DesignerFrame_ReadsTheMissileIdAsAString()
    {
        var kit = OrdnanceTestKit.Bare();
        var child = kit.Missile("Bomblet", 5, (kit.Srb(), 1), (kit.Explosive(), 1));
        if (!kit.Faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(kit.Info.Data.ComponentTemplates["missile-warhead-submunitions"], kit.Info.Data,
            factionTechDB);
        var type = designer.ComponentDesignProperties["Submunition Type"];
        Assert.That(type.GuiHint, Is.EqualTo(GuiHint.GuiOrdnanceSelectionList));

        foreach (var property in designer.ComponentDesignProperties.Values)
            Assert.DoesNotThrow(() => ComponentDesignDisplay.ReadGuiHintValues(property), property.Name);
        Assert.That(type.ResultAsString, Is.Empty, "no missile picked yet");

        type.SetValueFromString(child.UniqueID);
        foreach (var property in designer.ComponentDesignProperties.Values)
            Assert.DoesNotThrow(() => ComponentDesignDisplay.ReadGuiHintValues(property), property.Name);
        Assert.That(type.ResultAsString, Is.EqualTo(child.UniqueID));

        var (_, ordnances) = OrdnanceSelectionList.Build(kit.Info.MissileDesigns);
        int row = System.Array.FindIndex(ordnances, o => o.UniqueID == type.ResultAsString);
        Assert.That(ordnances[row].Name, Is.EqualTo("Bomblet"));
    }
}
