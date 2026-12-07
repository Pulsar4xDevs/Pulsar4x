using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;

namespace Pulsar4X.Tests;

/// <summary>The designer's jump-drive rows and the fleet window's Jump refusal. No GUI.</summary>
[TestFixture]
public class JumpDriveUiTests
{
    static ComponentDesign Part(IComponentDesignAttribute atb)
    {
        var design = new ComponentDesign();
        design.AttributesByType[atb.GetType()] = atb;
        return design;
    }

    [Test]
    public void ShipDesign_WithAJumpDrive_ListsMaxHullMassAndEnergy()
    {
        var parts = new[]
        {
            (Part(new JumpDriveAtb(100_000, "electricity", 15_000)), 1),
            (Part(new EnergyStoreAtb("electricity", 3_000_000)), 1),
        };

        var rows = JumpDriveStats.ForShipDesign(parts, dryMass_kg: 80_000);

        Assert.That(rows.Select(r => r.Label),
            Is.EqualTo(new[] { "Max hull mass", "Jump energy per tonne", "Energy per jump" }));
        Assert.That(rows[0].Value, Is.EqualTo(Stringify.Mass(100_000)));
        Assert.That(rows[1].Value, Is.EqualTo(Stringify.Energy(15_000) + "/t"));
        // 15,000 kJ/t × 80 t.
        Assert.That(rows[2].Value, Is.EqualTo(Stringify.Energy(1_200_000)));
        Assert.That(rows.Any(r => r.Short), Is.False);
    }

    [Test]
    public void ShipDesign_WithoutAJumpDrive_ListsNothing()
    {
        var parts = new[] { (Part(new EnergyStoreAtb("electricity", 3_000_000)), 1) };
        Assert.That(JumpDriveStats.ForShipDesign(parts, 80_000), Is.Empty);
    }

    [Test]
    public void ShipDesign_DrivesAddMass_HungriestSetsEnergy_AndProblemsAreFlagged()
    {
        var parts = new[]
        {
            (Part(new JumpDriveAtb(50_000, "electricity", 10_000)), 1),
            (Part(new JumpDriveAtb(20_000, "electricity", 20_000)), 1),
            (Part(new EnergyStoreAtb("electricity", 1_000_000)), 1),
        };

        var rows = JumpDriveStats.ForShipDesign(parts, dryMass_kg: 80_000);

        Assert.That(rows[0].Value, Is.EqualTo(Stringify.Mass(70_000)));
        Assert.That(rows[0].Short, Is.True, "80 t is over 70 t");
        Assert.That(rows[1].Value, Is.EqualTo(Stringify.Energy(20_000) + "/t"));
        Assert.That(rows[2].Value, Is.EqualTo(Stringify.Energy(1_600_000)));
        Assert.That(rows[2].Short, Is.True, "a 1 GJ store can never hold 1.6 GJ");
    }

    [Test]
    public void Component_ShowsTheJumpAtMaxHull_OnlyForAJumpDrive()
    {
        var rows = JumpDriveStats.ForComponent(new JumpDriveAtb(100_000, "electricity", 15_000));
        Assert.That(rows.Single().Value, Is.EqualTo(Stringify.Energy(1_500_000)));
        Assert.That(JumpDriveStats.ForComponent(null), Is.Empty);
    }

    [Test]
    public void ShipDesignUi_JumpSectionOnlyWithADrive()
    {
        Assert.That(ShipDesignUi.StatSections(false, false, true, false, 0).Any(s => s.Section == StatSection.Jump), Is.False);
        var sections = ShipDesignUi.StatSections(false, false, true, false, 0, hasJump: true);
        Assert.That(sections.Select(s => s.Section),
            Is.EqualTo(new[] { StatSection.Mass, StatSection.Crew, StatSection.Warp, StatSection.Jump }));
        Assert.That(sections.Last().Rows, Is.EqualTo(3));
    }

    [Test]
    public void FleetWindow_JumpRefusal_SaysNoJumpDrive()
    {
        Assert.That(JumpDriveGate.Refusal(canJump: true, fleet: false), Is.Null);
        Assert.That(JumpDriveGate.Refusal(false, fleet: false), Does.Contain("no jump drive"));
        Assert.That(JumpDriveGate.Refusal(false, fleet: true), Does.Contain("No ship in this fleet has a jump drive"));
    }
}
