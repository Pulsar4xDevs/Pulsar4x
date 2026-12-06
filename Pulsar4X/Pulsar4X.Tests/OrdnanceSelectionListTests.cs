using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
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
}
