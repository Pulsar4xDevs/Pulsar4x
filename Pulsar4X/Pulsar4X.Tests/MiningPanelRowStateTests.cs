using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// The Mines page's mineral row word: "Digging" for a mineral only dug directly, "By-product" for one only brought up with
/// another, and "Digging + by-product" for one dug directly that another mine on the colony also brings up.
/// </summary>
[TestFixture]
public class MiningPanelRowStateTests
{
    // A nickel mine (copper and cobalt as by-products) and a copper mine: copper is both, cobalt only a by-product.
    static readonly ColonyMiningView Colony = new(2)
    {
        Mines = new[]
        {
            new MineDesignView("nickel-mine", "Nickel Mine", DepositLayer.Crust, 1, new[] { "Nickel" }, new[] { "Copper", "Cobalt" }, 1000),
            new MineDesignView("copper-mine", "Copper Mine", DepositLayer.Crust, 1, new[] { "Copper" }, new string[0], 1000),
        },
    };

    static MineralMiningRow Row(string name, long? storeRoom = 1000)
        => new(0, name, "", 10, 1000, 0.5, 100, true) { StoreRoom = storeRoom };

    static (string Word, System.Numerics.Vector4 Colour, string Why) State(string name, long? storeRoom = 1000)
        => MiningPanel.RowState(Row(name, storeRoom), MiningPanel.ByProducts(Colony), MiningPanel.DugAndByProducts(Colony), true);

    [Test]
    public void SetsSplitPureByProductsFromMineralsAlsoDug()
    {
        Assert.That(MiningPanel.ByProducts(Colony), Is.EquivalentTo(new[] { "Cobalt" }));
        Assert.That(MiningPanel.DugAndByProducts(Colony), Is.EquivalentTo(new[] { "Copper" }));
    }

    [Test]
    public void OnlyDugDirectly_IsDigging()
    {
        var (word, colour, _) = State("Nickel");
        Assert.That(word, Is.EqualTo("Digging"));
        Assert.That(colour, Is.EqualTo(Kit.Success));
    }

    [Test]
    public void OnlyByProduct_IsByProduct()
    {
        var (word, colour, _) = State("Cobalt");
        Assert.That(word, Is.EqualTo("By-product"));
        Assert.That(colour, Is.EqualTo(Kit.Teal));
    }

    [Test]
    public void DugAndByProduct_IsDiggingPlusByProduct()
    {
        var (word, colour, why) = State("Copper");
        Assert.That(word, Is.EqualTo("Digging + by-product"));
        Assert.That(colour, Is.EqualTo(Kit.Success));
        Assert.That(why, Does.Contain("directly").And.Contain("by-product"));
    }

    [Test]
    public void DugAndByProduct_WithFullStore_StillStopsAsDirectlyDug()
    {
        Assert.That(State("Copper", storeRoom: 0).Word, Is.EqualTo("Store full"));
        Assert.That(State("Cobalt", storeRoom: 0).Word, Is.EqualTo("Thrown away"));
    }
}
