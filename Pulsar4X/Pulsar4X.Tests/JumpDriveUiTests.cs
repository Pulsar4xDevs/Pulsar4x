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

    static readonly JumpDriveView Drive = new(100_000, 15_000, "electricity", 1_200_000);

    static ShipSnapshot Ship(JumpRefusalReason refusal, string text = "", string name = "Ship")
        => new(1, name, "sys")
        {
            CanJump = refusal != JumpRefusalReason.NoDrive,
            JumpDrive = refusal == JumpRefusalReason.NoDrive ? null : Drive,
            JumpRefusal = refusal,
            JumpRefusalText = text,
        };

    [Test]
    public void ShipJump_NoDrive_IsGreyed_WithNoJumpDrive()
    {
        var ship = Ship(JumpRefusalReason.NoDrive, "no jump drive");
        Assert.That(JumpDriveGate.Refusal(ship), Does.Contain("no jump drive"));
        Assert.That(JumpDriveGate.Note(ship), Is.Null);
    }

    [Test]
    public void ShipJump_HullTooHeavy_IsGreyed_WithTheServersText()
    {
        var ship = Ship(JumpRefusalReason.HullTooHeavy, "the hull is too heavy for its jump drive");
        Assert.That(JumpDriveGate.Refusal(ship), Is.EqualTo("This ship cannot jump: the hull is too heavy for its jump drive."));
        Assert.That(JumpDriveGate.Note(ship), Is.Null);
    }

    [Test]
    public void ShipJump_BatteriesTooSmall_IsGreyed_WithTheServersText()
    {
        var ship = Ship(JumpRefusalReason.BatteriesTooSmall, "the ship cannot store the energy a jump takes");
        Assert.That(JumpDriveGate.Refusal(ship), Is.EqualTo("This ship cannot jump: the ship cannot store the energy a jump takes."));
        Assert.That(JumpDriveGate.Note(ship), Is.Null);
    }

    [Test]
    public void ShipJump_WithoutServerText_FallsBackToTheReason()
    {
        Assert.That(JumpDriveGate.Refusal(Ship(JumpRefusalReason.HullTooHeavy)), Does.Contain("too heavy"));
        Assert.That(JumpDriveGate.Refusal(Ship(JumpRefusalReason.BatteriesTooSmall)), Does.Contain("cannot store"));
    }

    [Test]
    public void ShipJump_StillCharging_StaysEnabled_WithANote()
    {
        var ship = Ship(JumpRefusalReason.StillCharging, "charging the jump drive");
        Assert.That(JumpDriveGate.Refusal(ship), Is.Null, "a jump order waits for the charge");
        Assert.That(JumpDriveGate.Note(ship), Does.Contain("charging the jump drive").And.Contain("waits"));
    }

    [Test]
    public void ShipJump_Ready_HasNoRefusalOrNote()
    {
        var ship = Ship(JumpRefusalReason.None);
        Assert.That(JumpDriveGate.Refusal(ship), Is.Null);
        Assert.That(JumpDriveGate.Note(ship), Is.Null);
    }

    static FleetSnapshot Fleet(bool anyShipCanJump, params ShipSnapshot[] ships)
        => new()
        {
            Name = "Fleet",
            CanJump = ships.Any(s => s.CanJump),
            AnyShipCanJump = anyShipCanJump,
            Ships = ships,
        };

    [Test]
    public void FleetJump_FollowsAnyShipCanJump_NotCanJump()
    {
        var heavy = Ship(JumpRefusalReason.HullTooHeavy, "the hull is too heavy for its jump drive", "Brick");
        var fleet = Fleet(false, Ship(JumpRefusalReason.NoDrive, "no jump drive"), heavy);
        Assert.That(fleet.CanJump, Is.True, "a drive is aboard");
        Assert.That(JumpDriveGate.Refusal(fleet),
            Is.EqualTo("No ship in this fleet can jump now. Brick: the hull is too heavy for its jump drive."));

        var ready = Fleet(true, heavy, Ship(JumpRefusalReason.None));
        Assert.That(JumpDriveGate.Refusal(ready), Is.Null);
        Assert.That(JumpDriveGate.Note(ready), Is.Null);
    }

    [Test]
    public void FleetJump_NoDriveAboard_SaysSo()
    {
        var fleet = Fleet(false, Ship(JumpRefusalReason.NoDrive, "no jump drive"));
        Assert.That(JumpDriveGate.Refusal(fleet), Does.Contain("No ship in this fleet has a jump drive"));
    }

    [Test]
    public void FleetJump_OnlyCharging_StaysEnabled_WithANote()
    {
        var inner = new FleetSnapshot { CanJump = true, AnyShipCanJump = true,
            Ships = new[] { Ship(JumpRefusalReason.StillCharging, "charging the jump drive") } };
        var fleet = new FleetSnapshot { CanJump = true, AnyShipCanJump = true, SubFleets = new[] { inner } };
        Assert.That(JumpDriveGate.Refusal(fleet), Is.Null);
        Assert.That(JumpDriveGate.Note(fleet), Does.Contain("charging"));
    }

    [Test]
    public void ShipSnapshotStats_ListTheDrive_AndFlagTheRefusal()
    {
        var rows = JumpDriveSnapshotStats.ForShip(Ship(JumpRefusalReason.None));
        Assert.That(rows.Select(r => r.Label),
            Is.EqualTo(new[] { "Max hull mass", "Jump energy per tonne", "Energy per jump" }));
        Assert.That(rows[0].Value, Is.EqualTo(Stringify.Mass(100_000)));
        Assert.That(rows[1].Value, Is.EqualTo(Stringify.Energy(15_000) + "/t"));
        Assert.That(rows[2].Value, Is.EqualTo(Stringify.Energy(1_200_000)));
        Assert.That(rows.Any(r => r.Short), Is.False);

        Assert.That(JumpDriveSnapshotStats.ForShip(Ship(JumpRefusalReason.HullTooHeavy))[0].Short, Is.True);
        Assert.That(JumpDriveSnapshotStats.ForShip(Ship(JumpRefusalReason.BatteriesTooSmall))[2].Short, Is.True);
        Assert.That(JumpDriveSnapshotStats.ForShip(Ship(JumpRefusalReason.NoDrive)), Is.Empty);
    }

    [Test]
    public void ShipSnapshotStats_OlderSaveDrive_HasNoLimit()
    {
        var ship = Ship(JumpRefusalReason.None) with { JumpDrive = Drive with { MaxJumpMassKg = double.MaxValue } };
        Assert.That(JumpDriveSnapshotStats.ForShip(ship)[0].Value, Is.EqualTo("no limit"));
    }
}
