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
    public void WithoutFuelStore_DropsOnlyTheFuelStoreSoFuelIsNotListedTwice()
    {
        var stores = new Dictionary<string, double> { ["liquid"] = 40, ["general"] = 100 };
        var rows = ShipDesignUi.CapacitiesByType(ShipDesignUi.WithoutFuelStore(stores, "liquid"), id => id);
        Assert.That(rows, Is.EqualTo(new[] { new CargoTypeCapacity("general", 100) }));

        Assert.That(ShipDesignUi.WithoutFuelStore(stores, null), Is.EquivalentTo(stores));
        Assert.That(ShipDesignUi.WithoutFuelStore(stores, ""), Is.EquivalentTo(stores));
    }

    [Test]
    public void StatSections_BareHull_ShowsOnlyMassAndCrew()
    {
        var sections = ShipDesignUi.StatSections(false, false, false, false, 0);
        Assert.That(sections, Is.EqualTo(new[]
        {
            new StatSectionRows(StatSection.Mass, 1),
            new StatSectionRows(StatSection.Crew, 2),
        }));
    }

    [Test]
    public void StatSections_FullDesign_KeepsEachSectionShort()
    {
        var sections = ShipDesignUi.StatSections(hasEngine: true, hasFuel: true, hasWarp: true, hasPower: true, cargoTypeRows: 2);
        Assert.That(sections, Is.EqualTo(new[]
        {
            new StatSectionRows(StatSection.Mass, 1),
            new StatSectionRows(StatSection.Crew, 2),
            new StatSectionRows(StatSection.Propulsion, 3),
            new StatSectionRows(StatSection.Warp, 2),
            new StatSectionRows(StatSection.Power, 4),
            new StatSectionRows(StatSection.Cargo, 3),
        }));
        Assert.That(ShipDesignUi.StatSections(true, false, false, false, 0)[2], Is.EqualTo(new StatSectionRows(StatSection.Propulsion, 2)),
            "no fuel row without a tank");
    }

    [Test]
    public void SplitSections_BalancesTheTwoHalves()
    {
        // Section heights with their headers: 2, 3, 4, 3, 5, 4 = 21; 2+3+4 = 9 against 12 and 2+3+4+3 = 12 against 9
        // tie, and on a tie the left half gets more.
        Assert.That(ShipDesignUi.StatSections(false, false, false, false, 0, station: true).Select(s => s.Section),
            Is.EqualTo(new[] { StatSection.Mass, StatSection.Station, StatSection.Crew }), "a station's own section comes after its mass");
        var sections = ShipDesignUi.StatSections(true, true, true, true, 2);
        Assert.That(ShipDesignUi.SplitSections(sections), Is.EqualTo(4));
        Assert.That(ShipDesignUi.TallerHalfRows(sections), Is.EqualTo(12));

        // 2 and 3: an even split is impossible; the left takes the first section.
        var bare = ShipDesignUi.StatSections(false, false, false, false, 0);
        Assert.That(ShipDesignUi.SplitSections(bare), Is.EqualTo(1));
        Assert.That(ShipDesignUi.TallerHalfRows(bare), Is.EqualTo(3));

        Assert.That(ShipDesignUi.SplitSections(new StatSectionRows[0]), Is.EqualTo(0));
    }

    [Test]
    public void FullLifeSupportLoad_CountsFullBunksAndEveryPassengerBerth()
    {
        // 0.65 m³ of passenger quarters at 0.065 m³ a person is 10 berths; 5 crew and 10 passengers at 0.8 kW each.
        var full = ShipDesignUi.FullLifeSupportLoad(5, 0.65 + 1e-9, 0.065, 0.8);
        Assert.That(full.Crew, Is.EqualTo(5));
        Assert.That(full.Passengers, Is.EqualTo(10));
        Assert.That(full.People, Is.EqualTo(15));
        Assert.That(full.Draw_kW, Is.EqualTo(12.0).Within(1e-9));

        // No passenger quarters: just the crew.
        Assert.That(ShipDesignUi.FullLifeSupportLoad(3, 0, 0.065, 1).Draw_kW, Is.EqualTo(3.0));
        // A part berth does not hold a person.
        Assert.That(ShipDesignUi.FullLifeSupportLoad(0, 0.1, 0.065, 1).Passengers, Is.EqualTo(1));
    }

    [Test]
    public void ImageBandHeight_FitsTheImageToTheBandWidth_CappedAndChromeOnlyWhenHidden()
    {
        // A 200x50 image across 800 px is 200 px tall, plus 30 px of chrome.
        Assert.That(ShipDesignUi.ImageBandHeight(800, 200, 50, 30, 400), Is.EqualTo(230f));
        // Capped: the image then scales down to fit the height.
        Assert.That(ShipDesignUi.ImageBandHeight(800, 100, 100, 30, 300), Is.EqualTo(300f));
        // Hidden or not built yet: just the Show Pic line.
        Assert.That(ShipDesignUi.ImageBandHeight(800, 0, 0, 30, 300), Is.EqualTo(30f));
        // A cap below the chrome never hides the Show Pic line.
        Assert.That(ShipDesignUi.ImageBandHeight(800, 100, 100, 30, 10), Is.EqualTo(30f));
    }

    [Test]
    public void SummarisePower_AddsMeasuredSolarAndFlagsADeficit()
    {
        var noSolar = ShipDesignUi.SummarisePower(10, 0, double.NaN, 8, 4);
        Assert.That(noSolar, Is.EqualTo(new PowerSummary(10, 12, Deficit: true, SolarUnknown: false)));

        var measured = ShipDesignUi.SummarisePower(10, 50, 5, 8, 4);
        Assert.That(measured, Is.EqualTo(new PowerSummary(15, 12, Deficit: false, SolarUnknown: false)));

        // Collectors with no star to measure against: no deficit is claimed.
        var unknown = ShipDesignUi.SummarisePower(0, 50, double.NaN, 8, 4);
        Assert.That(unknown, Is.EqualTo(new PowerSummary(0, 12, Deficit: false, SolarUnknown: true)));

        var malformed = ShipDesignUi.SummarisePower(0, double.NaN, 5, 8, 0);
        Assert.That(malformed.SolarUnknown, Is.True);
        Assert.That(malformed.Deficit, Is.False);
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

    [Test]
    public void MoveItem_DropDown_TakesTheTargetIndexAndShiftsTheRowsBetweenUp()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        Assert.That(ShipDesignUi.MoveItem(list, 0, 2), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "b", "c", "a", "d" }));
    }

    [Test]
    public void MoveItem_DropUp_TakesTheTargetIndexAndShiftsTheRowsBetweenDown()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        Assert.That(ShipDesignUi.MoveItem(list, 3, 1), Is.True);
        Assert.That(list, Is.EqualTo(new[] { "a", "d", "b", "c" }));
    }

    [Test]
    public void MoveItem_DropOnItselfOrOutOfRange_DoesNotChangeTheList()
    {
        var list = new List<string> { "a", "b", "c" };
        Assert.That(ShipDesignUi.MoveItem(list, 1, 1), Is.False);
        Assert.That(ShipDesignUi.MoveItem(list, -1, 0), Is.False, "no row is being dragged");
        Assert.That(ShipDesignUi.MoveItem(list, 0, 3), Is.False);
        Assert.That(ShipDesignUi.MoveItem(list, 3, 0), Is.False);
        Assert.That(list, Is.EqualTo(new[] { "a", "b", "c" }));
    }

    [Test]
    public void MoveItem_MovesTheDraggedRow_WhenTwoRowsShareTheSameComponent()
    {
        var list = new List<(string design, int count)> { ("engine-a", 2), ("tank-b", 1), ("engine-a", 1) };
        Assert.That(ShipDesignUi.MoveItem(list, 2, 1), Is.True);
        Assert.That(list, Is.EqualTo(new[] { ("engine-a", 2), ("engine-a", 1), ("tank-b", 1) }));
    }

    // Playtest 10 Dec 2026: the drop shows a line in a gap; the row must land in that gap.
    static List<string> Drop(int from, int target, bool below)
    {
        var list = new List<string> { "a", "b", "c", "d" };
        ShipDesignUi.MoveItem(list, from, ShipDesignUi.DropIndex(from, target, below));
        return list;
    }

    [Test]
    public void DropIndex_MovingDown_LandsInTheGapTheLineShows()
    {
        Assert.That(Drop(0, 2, below: false), Is.EqualTo(new[] { "b", "a", "c", "d" }), "line above c: between b and c");
        Assert.That(Drop(0, 2, below: true), Is.EqualTo(new[] { "b", "c", "a", "d" }), "line below c: between c and d");
        Assert.That(Drop(1, 3, below: true), Is.EqualTo(new[] { "a", "c", "d", "b" }), "line below the last row: to the end");
        Assert.That(ShipDesignUi.DropIndex(0, 2, below: false), Is.EqualTo(1));
        Assert.That(ShipDesignUi.DropIndex(0, 2, below: true), Is.EqualTo(2));
    }

    [Test]
    public void DropIndex_MovingUp_LandsInTheGapTheLineShows()
    {
        Assert.That(Drop(3, 1, below: false), Is.EqualTo(new[] { "a", "d", "b", "c" }), "line above b: between a and b");
        Assert.That(Drop(3, 1, below: true), Is.EqualTo(new[] { "a", "b", "d", "c" }), "line below b: between b and c");
        Assert.That(Drop(2, 0, below: false), Is.EqualTo(new[] { "c", "a", "b", "d" }), "line above the first row: to the top");
    }

    [Test]
    public void DropIndex_TheGapsEitherSideOfTheDraggedRow_MoveNothing()
    {
        Assert.That(ShipDesignUi.DropIndex(1, 1, below: false), Is.EqualTo(1), "line above itself");
        Assert.That(ShipDesignUi.DropIndex(1, 1, below: true), Is.EqualTo(1), "line below itself");
        Assert.That(ShipDesignUi.DropIndex(1, 0, below: true), Is.EqualTo(1), "line below the row above");
        Assert.That(ShipDesignUi.DropIndex(1, 2, below: false), Is.EqualTo(1), "line above the row below");
        Assert.That(Drop(1, 2, below: false), Is.EqualTo(new[] { "a", "b", "c", "d" }));
    }
}
