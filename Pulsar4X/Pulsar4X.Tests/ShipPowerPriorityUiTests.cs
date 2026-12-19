using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Energy;
using ShipPowerPriority = Pulsar4X.Client.Interface.Widgets.ShipPowerPriority;

namespace Pulsar4X.Tests;

/// <summary>
/// The ship Power tab's priority list (<see cref="ShipPowerPriority"/>): the order shown, drag-and-drop moves with
/// the must-run row pinned first, the load groups per entry, and the <see cref="SetShipPowerPriorityCommand"/> a move sends.
/// </summary>
public class ShipPowerPriorityUiTests
{
    static readonly ShipPowerPriorityEntry[] DefaultOrder =
    {
        ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.BatteryDischarge, ShipPowerPriorityEntry.BatteryCharge, ShipPowerPriorityEntry.Loads,
    };

    [Test]
    public void Default_IsTodaysOrder_AndMatchesTheEngine()
    {
        Assert.That(ShipPowerPriority.Default, Is.EqualTo(DefaultOrder));
        Assert.That(ShipPowerPriority.Default.Select(e => (int)e), Is.EqualTo(ShipPowerPriorityOrder.Default.Select(e => (int)e)));
        Assert.That(Enum.GetValues<ShipPowerPriorityEntry>().Select(e => (int)e), Is.EqualTo(Enum.GetValues<Pulsar4X.Energy.ShipPowerPriority>().Select(e => (int)e)));
        Assert.That(ShipPowerPriority.IsDefault(DefaultOrder), Is.True);
    }

    [Test]
    public void Order_IsTheViewsOrder_OrTheDefaultWhenMissingOrInvalid()
    {
        var custom = new[] { ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.BatteryCharge, ShipPowerPriorityEntry.BatteryDischarge };
        Assert.That(ShipPowerPriority.Order(Ship(custom)), Is.EqualTo(custom));
        Assert.That(ShipPowerPriority.Order(Ship()), Is.EqualTo(DefaultOrder), "a view built without the order");
        Assert.That(ShipPowerPriority.Order(Ship(DefaultOrder.Reverse().ToArray())), Is.EqualTo(DefaultOrder), "must-run not first");
    }

    [Test]
    public void Move_SensorsAboveCharging()
    {
        // Sensors (row 3) dropped on Battery charge (row 2): they go above it.
        Assert.That(ShipPowerPriority.Move(DefaultOrder, 3, 2), Is.EqualTo(new[]
        {
            ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.BatteryDischarge, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.BatteryCharge,
        }));
        Assert.That(DefaultOrder[3], Is.EqualTo(ShipPowerPriorityEntry.Loads), "the shown order is not changed in place");
    }

    [Test]
    public void Move_ThePinnedRow_OrAboveIt_OrToItself_IsNothing()
    {
        Assert.That(ShipPowerPriority.Move(DefaultOrder, 0, 2), Is.Null, "life support and engines stay first");
        Assert.That(ShipPowerPriority.Move(DefaultOrder, 3, 0), Is.Null, "nothing goes above them");
        Assert.That(ShipPowerPriority.Move(DefaultOrder, 2, 2), Is.Null);
        Assert.That(ShipPowerPriority.MoveCommand(5, DefaultOrder, 0, 3), Is.Null);
    }

    [Test]
    public void MoveCommand_TargetsTheShip_WithAValidOrder()
    {
        var command = ShipPowerPriority.MoveCommand(42, DefaultOrder, 3, 2);
        Assert.That(command, Is.Not.Null);
        Assert.That(command!.TargetEntityId, Is.EqualTo(42));
        Assert.That(ShipPowerPriorityOrder.IsValid(command.Order.Select(e => (Pulsar4X.Energy.ShipPowerPriority)(int)e).ToList()), Is.True);
        Assert.That(ShipPowerPriority.LoadsBackedByBatteries(command.Order), Is.True, "discharge above, charge below");
        Assert.That(ShipPowerPriority.LoadsBackedByBatteries(DefaultOrder), Is.False);
    }

    [Test]
    public void Groups_MustRunHasLifeSupportAndEngines_LoadsHasSensorsAndOthers_MinersNone()
    {
        var power = Ship(DefaultOrder);
        Assert.That(ShipPowerPriority.Groups(power, ShipPowerPriorityEntry.MustRun).Select(g => g.Kind), Is.EqualTo(new[] { "Life support", "Engines and warp" }));
        Assert.That(ShipPowerPriority.Groups(power, ShipPowerPriorityEntry.Loads).Select(g => g.Kind), Is.EqualTo(new[] { "Sensors", "Other loads" }));
        Assert.That(ShipPowerPriority.Groups(power, ShipPowerPriorityEntry.BatteryCharge), Is.Empty);
        Assert.That(ShipPowerPriority.Name(ShipPowerPriorityEntry.MustRun), Is.EqualTo("Life support and engines"));
        Assert.That(ShipPowerPriority.Name(ShipPowerPriorityEntry.Loads), Is.EqualTo("Sensors and other loads"));
    }

    static ShipPowerView Ship(ShipPowerPriorityEntry[]? order = null)
    {
        var none = Array.Empty<ShipPowerLoadRow>();
        return new ShipPowerView(100, 15, 500, 1000, true)
        {
            LoadGroups = new[]
            {
                new ShipPowerLoadGroup("Life support", 5, 5, 1, "Powered", none),
                new ShipPowerLoadGroup("Engines and warp", 15, 15, 1, "Powered", none),
                new ShipPowerLoadGroup("Sensors", 12, 6, 0.5, "Partial", none),
                new ShipPowerLoadGroup("Other loads", 1, 0.5, 0.5, "Partial", none),
                new ShipPowerLoadGroup("Miners", 0, 0, null, "Idle", none),
            },
            PriorityOrder = order ?? Array.Empty<ShipPowerPriorityEntry>(),
        };
    }
}
