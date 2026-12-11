using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Energy;

namespace Pulsar4X.Tests;

/// <summary>
/// The Power tab's priority list (<see cref="ColonyPowerPriority"/>): the order shown, drag-and-drop moves,
/// rows grouped in the priority order, and the <see cref="SetPowerPriorityCommand"/> a move sends.
/// </summary>
public class PowerPriorityUiTests
{
    static readonly PowerPriorityEntry[] DefaultOrder =
    {
        PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Control, PowerPriorityEntry.Storage,
        PowerPriorityEntry.Industry, PowerPriorityEntry.Mining, PowerPriorityEntry.Research, PowerPriorityEntry.BatteryCharge,
    };

    [Test]
    public void Default_IsTodaysOrder_AndMatchesTheEngine()
    {
        Assert.That(ColonyPowerPriority.Default, Is.EqualTo(DefaultOrder));
        Assert.That(ColonyPowerPriority.Default.Select(e => (int)e), Is.EqualTo(PowerPriorityOrder.Default.Select(e => (int)e)));
        Assert.That(ColonyPowerPriority.IsDefault(DefaultOrder), Is.True);
    }

    [Test]
    public void Order_IsTheViewsOrder_OrTheDefaultWhenMissingOrInvalid()
    {
        var custom = DefaultOrder.Reverse().ToArray();
        Assert.That(ColonyPowerPriority.Order(Colony(custom)), Is.EqualTo(custom));
        Assert.That(ColonyPowerPriority.Order(Colony()), Is.EqualTo(DefaultOrder), "a view built without the order");
        var duplicate = DefaultOrder.ToArray();
        duplicate[2] = PowerPriorityEntry.Research;
        Assert.That(ColonyPowerPriority.Order(Colony(duplicate)), Is.EqualTo(DefaultOrder));
    }

    [Test]
    public void Move_DownAndUp_InsertsAtTheTargetRow()
    {
        // Research (row 6) dropped on Life support (row 1): it goes above life support.
        Assert.That(ColonyPowerPriority.Move(DefaultOrder, 6, 1), Is.EqualTo(new[]
        {
            PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.Research, PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Control,
            PowerPriorityEntry.Storage, PowerPriorityEntry.Industry, PowerPriorityEntry.Mining, PowerPriorityEntry.BatteryCharge,
        }));
        // Battery discharge (row 0) dropped on Industry (row 4): only industry and below get battery backup.
        Assert.That(ColonyPowerPriority.Move(DefaultOrder, 0, 4), Is.EqualTo(new[]
        {
            PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Control, PowerPriorityEntry.Storage, PowerPriorityEntry.Industry,
            PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.Mining, PowerPriorityEntry.Research, PowerPriorityEntry.BatteryCharge,
        }));
        Assert.That(DefaultOrder[0], Is.EqualTo(PowerPriorityEntry.BatteryDischarge), "the shown order is not changed in place");
    }

    [Test]
    public void Move_ToItself_OrOutsideTheOrder_IsNothing()
    {
        Assert.That(ColonyPowerPriority.Move(DefaultOrder, 3, 3), Is.Null);
        Assert.That(ColonyPowerPriority.Move(DefaultOrder, 8, 2), Is.Null, "the reserved Charging row after the order");
        Assert.That(ColonyPowerPriority.Move(DefaultOrder, 2, 8), Is.Null);
        Assert.That(ColonyPowerPriority.MoveCommand(5, DefaultOrder, 3, 3), Is.Null);
    }

    [Test]
    public void MoveCommand_TargetsTheColony_WithTheNewOrder()
    {
        // Battery charge (row 7) dropped on Industry (row 4): batteries charge before industry runs.
        var command = ColonyPowerPriority.MoveCommand(42, DefaultOrder, 7, 4);
        Assert.That(command, Is.Not.Null);
        Assert.That(command!.TargetEntityId, Is.EqualTo(42));
        Assert.That(command.Order, Is.EqualTo(new[]
        {
            PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Control, PowerPriorityEntry.Storage,
            PowerPriorityEntry.BatteryCharge, PowerPriorityEntry.Industry, PowerPriorityEntry.Mining, PowerPriorityEntry.Research,
        }));
        Assert.That(PowerPriorityOrder.IsValid(command.Order.Select(e => (PowerPriority)(int)e).ToList()), Is.True);
    }

    [Test]
    public void Groups_FollowTheOrder_WithBatteriesAndConsumersPerTier()
    {
        var order = new[]
        {
            PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Research, PowerPriorityEntry.BatteryCharge, PowerPriorityEntry.Industry,
            PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.Control, PowerPriorityEntry.Storage, PowerPriorityEntry.Mining,
        };
        var power = Colony(order);
        var groups = ColonyPowerPriority.Groups(power, ColonyPowerPriority.Order(power));

        Assert.That(groups.Select(g => g.Entry), Is.EqualTo(order.Cast<PowerPriorityEntry?>()));
        Assert.That(groups.Select(g => g.Name).Take(5),
            Is.EqualTo(new[] { "Life support", "Research", "Battery charge", "Industry", "Battery discharge" }));
        Assert.That(groups[1].Tier!.Demand_kW, Is.EqualTo(30));
        Assert.That(groups[1].Consumers.Select(c => c.DesignId), Is.EqualTo(new[] { "lab" }));
        Assert.That(groups[3].Consumers.Select(c => c.DesignId), Is.EqualTo(new[] { "factory", "refinery" }));
        Assert.That(groups[2].IsBattery && groups[4].IsBattery, Is.True);
        Assert.That(groups[2].Tier, Is.Null);
        Assert.That(groups[2].Consumers, Is.Empty);
        Assert.That(groups[5].Consumers, Is.Empty, "Control: no consumers, still listed so it can be moved");
    }

    [Test]
    public void Groups_ADemandTierOutsideTheOrder_ComesLast()
    {
        // The reserved Charging tier (6) is not an entry; the engine serves it after the whole order.
        var power = Colony(DefaultOrder, new ColonyPowerTierRow("Charging", 6, 5, 1));
        var groups = ColonyPowerPriority.Groups(power, DefaultOrder);
        Assert.That(groups, Has.Count.EqualTo(9));
        Assert.That(groups[8].Entry, Is.Null);
        Assert.That(groups[8].Name, Is.EqualTo("Charging"));

        // With no demand it is left out.
        var idle = Colony(DefaultOrder, new ColonyPowerTierRow("Charging", 6, 0, 1));
        Assert.That(ColonyPowerPriority.Groups(idle, DefaultOrder), Has.Count.EqualTo(8));
    }

    static ColonyPowerView Colony(PowerPriorityEntry[]? order = null, ColonyPowerTierRow? extraTier = null)
    {
        var tiers = new[]
        {
            new ColonyPowerTierRow("Life support", 1, 50, 1),
            new ColonyPowerTierRow("Control", 2, 0, 1),
            new ColonyPowerTierRow("Storage", 3, 0, 1),
            new ColonyPowerTierRow("Industry", 4, 100, 0.5),
            new ColonyPowerTierRow("Mining", 5, 20, 1),
            new ColonyPowerTierRow("Research", 7, 30, 1),
        }.ToList();
        if (extraTier != null)
            tiers.Add(extraTier);
        var consumers = new[]
        {
            new ColonyPowerConsumerRow("life-support", "Life support", "Life support", 1, 1, 50, 50),
            new ColonyPowerConsumerRow("factory", "Factory", "Industry", 4, 2, 60, 100),
            new ColonyPowerConsumerRow("refinery", "Refinery", "Industry", 4, 1, 40, 40),
            new ColonyPowerConsumerRow("mine", "Mine", "Mining", 5, 3, 20, 20),
            new ColonyPowerConsumerRow("lab", "Lab", "Research", 7, 1, 30, 30),
        };
        return new ColonyPowerView("electricity", 200, 150, 140, 0.92, 0, 50, 1000,
            consumers, Array.Empty<ColonyPowerPlantRow>(), tiers, Array.Empty<ColonyPowerFuelRow>())
        {
            PriorityOrder = order ?? Array.Empty<PowerPriorityEntry>(),
        };
    }
}
