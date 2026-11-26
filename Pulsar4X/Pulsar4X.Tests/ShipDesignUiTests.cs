using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

[TestFixture]
public class ShipDesignUiTests
{
    [Test]
    public void AddRow_AppendsANewRowWhenTheComponentIsNew()
    {
        var list = new List<(string design, int count)>();
        ShipDesignUi.AddRow(list, "engine-a");
        Assert.That(list, Is.EqualTo(new[] { ("engine-a", 1) }));
    }

    [Test]
    public void AddRow_AddsASecondGroupWhenTheComponentIsAlreadyInTheDesign()
    {
        var list = new List<(string design, int count)> { ("engine-a", 2), ("tank-b", 1) };
        ShipDesignUi.AddRow(list, "engine-a");
        Assert.That(list, Is.EqualTo(new[] { ("engine-a", 2), ("tank-b", 1), ("engine-a", 1) }),
            "a second group is intentional: it can sit in a different place and change the ship's shape");
    }

    [Test]
    public void NameMatches_IsCaseInsensitiveAndTreatsABlankSearchAsAMatch()
    {
        Assert.That(ShipDesignUi.NameMatches("Ion Drive", ""), Is.True);
        Assert.That(ShipDesignUi.NameMatches("Ion Drive", "  "), Is.True);
        Assert.That(ShipDesignUi.NameMatches("Ion Drive", "ion"), Is.True);
        Assert.That(ShipDesignUi.NameMatches("Ion Drive", "DRIVE"), Is.True);
        Assert.That(ShipDesignUi.NameMatches("Ion Drive", "warp"), Is.False);
        Assert.That(ShipDesignUi.NameMatches(null, "ion"), Is.False);
    }

    [Test]
    public void FilterByName_KeepsOnlyMatchingItems()
    {
        var names = new[] { "Ion Drive", "Warp Core", "Ion Battery" };
        var hits = ShipDesignUi.FilterByName(names, n => n, "ion");
        Assert.That(hits, Is.EqualTo(new[] { "Ion Drive", "Ion Battery" }));
        Assert.That(ShipDesignUi.FilterByName(names, n => n, ""), Is.EqualTo(names));
    }

    [Test]
    public void SectionVisibility_HidesEmptyStatsButIsIndependentOfWarnings()
    {
        Assert.That(ShipDesignUi.ShowWarp(false), Is.False);
        Assert.That(ShipDesignUi.ShowWarp(true), Is.True);
        Assert.That(ShipDesignUi.ShowNewtonian(false), Is.False);
        Assert.That(ShipDesignUi.ShowNewtonian(true), Is.True);
        Assert.That(ShipDesignUi.ShowFuel(false), Is.False);
        Assert.That(ShipDesignUi.ShowFuel(true), Is.True);
        Assert.That(ShipDesignUi.ShowCargo(false), Is.False);
        Assert.That(ShipDesignUi.ShowCargo(true), Is.True);
        Assert.That(ShipDesignUi.ShowPower(false), Is.False);
        Assert.That(ShipDesignUi.ShowPower(true), Is.True);
    }

    [Test]
    public void HasPowerStats_IsTrueWhenAnyGenerationStorageOrDrawExists()
    {
        Assert.That(ShipDesignUi.HasPowerStats(0, 0, 0, 0, 0), Is.False);
        Assert.That(ShipDesignUi.HasPowerStats(10, 0, 0, 0, 0), Is.True);
        Assert.That(ShipDesignUi.HasPowerStats(0, 5, 0, 0, 0), Is.True);
        Assert.That(ShipDesignUi.HasPowerStats(0, 0, 1, 0, 0), Is.True, "life-support draw must keep the section (and its deficit warning) visible");
        Assert.That(ShipDesignUi.HasPowerStats(0, 0, 0, 2, 0), Is.True);
        Assert.That(ShipDesignUi.HasPowerStats(0, 0, 0, 0, 1), Is.True);
        Assert.That(ShipDesignUi.HasPowerStats(0, 0, 0, 0, double.NaN), Is.True);
    }

    [Test]
    public void CapacitiesByType_GroupsNamedVolumesAndSkipsEmptyStores()
    {
        var stores = new Dictionary<string, double>
        {
            ["fuel"] = 12.5,
            ["general"] = 100,
            ["ordnance"] = 0,
            ["battery"] = 3,
        };
        var names = new Dictionary<string, string>
        {
            ["fuel"] = "Fuel",
            ["general"] = "General",
            ["ordnance"] = "Ordnance",
            ["battery"] = "Battery",
        };

        var rows = ShipDesignUi.CapacitiesByType(stores, id => names[id]);
        Assert.That(rows, Is.EqualTo(new[]
        {
            new CargoTypeCapacity("Battery", 3),
            new CargoTypeCapacity("Fuel", 12.5),
            new CargoTypeCapacity("General", 100),
        }));
    }

    [Test]
    public void CapacitiesByType_FallsBackToTheTypeIdWhenTheNameIsMissing()
    {
        var stores = new Dictionary<string, double> { ["mystery"] = 8 };
        var rows = ShipDesignUi.CapacitiesByType(stores, _ => null);
        Assert.That(rows, Is.EqualTo(new[] { new CargoTypeCapacity("mystery", 8) }));
    }

    [Test]
    public void DirtyName_MarksAnUnsavedDesign()
    {
        Assert.That(ShipDesignUi.DirtyName("Tanker", false), Is.EqualTo("Tanker"));
        Assert.That(ShipDesignUi.DirtyName("Tanker", true), Is.EqualTo("Tanker *"));
    }

    [Test]
    public void MoveRow_PlainClick_MovesOneStep()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        Assert.That(ShipDesignUi.MoveRow(list, 2, up: true, toEnd: false), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "a", "c", "b", "d" }));
        Assert.That(ShipDesignUi.MoveRow(list, 1, up: false, toEnd: false), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "a", "b", "c", "d" }));
    }

    [Test]
    public void MoveRow_ToEnd_MovesToTheTopOrBottom()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        Assert.That(ShipDesignUi.MoveRow(list, 2, up: true, toEnd: true), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "c", "a", "b", "d" }));
        Assert.That(ShipDesignUi.MoveRow(list, 1, up: false, toEnd: true), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "c", "b", "d", "a" }));
    }

    [Test]
    public void MoveRow_AlreadyAtTheEnd_DoesNotChangeTheList()
    {
        var list = new List<string> { "a", "b", "c" };
        var original = list.ToArray();
        Assert.That(ShipDesignUi.MoveRow(list, 0, up: true, toEnd: false), Is.False);
        Assert.That(ShipDesignUi.MoveRow(list, 0, up: true, toEnd: true), Is.False);
        Assert.That(ShipDesignUi.MoveRow(list, 2, up: false, toEnd: false), Is.False);
        Assert.That(ShipDesignUi.MoveRow(list, 2, up: false, toEnd: true), Is.False);
        Assert.That(list, Is.EqualTo(original));
    }

    [Test]
    public void MoveRow_SingleItem_DoesNotChangeTheList()
    {
        var list = new List<string> { "only" };
        Assert.That(ShipDesignUi.MoveRow(list, 0, up: true, toEnd: true), Is.False);
        Assert.That(ShipDesignUi.MoveRow(list, 0, up: false, toEnd: true), Is.False);
        Assert.That(ShipDesignUi.MoveRow(list, 0, up: true, toEnd: false), Is.False);
        Assert.That(list, Is.EqualTo(new[] { "only" }));
    }

    [Test]
    public void MoveRow_MovesTheClickedRow_WhenTwoRowsShareTheSameComponent()
    {
        var list = new List<(string design, int count)>
        {
            ("engine-a", 2),
            ("tank-b", 1),
            ("engine-a", 1),
        };
        Assert.That(ShipDesignUi.MoveRow(list, 2, up: true, toEnd: true), Is.True);
        Assert.That(list, Is.EqualTo(new[] { ("engine-a", 1), ("engine-a", 2), ("tank-b", 1) }),
            "the clicked second group moves; the first match is left in place");
    }
}
