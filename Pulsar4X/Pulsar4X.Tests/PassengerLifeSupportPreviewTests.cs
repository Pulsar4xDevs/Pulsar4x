using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Client.Host;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Overlap audit M2: the designer's life-support preview and the design warp warnings count passenger berths, as play does.</summary>
[TestFixture]
public class PassengerLifeSupportPreviewTests
{
    static (Game game, Entity player) Start()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        return (created.Value.game, created.Value.faction);
    }

    [Test]
    public void StockFreighter_CountsItsPassengerBerths_AndTheWarpWarningShowsWithoutSolar()
    {
        var (_, player) = Start();
        var info = player.GetDataBlob<FactionInfoDB>();
        var freighter = info.ShipDesigns.Values.Single(d => d.UniqueID == "default-ship-design-freighter");
        var parts = freighter.Components;

        var split = ShipCrew.Split(parts);
        long passengers = ShipCrew.PassengerBerths(parts);
        long people = ShipCrew.DesignLifeSupportPeople(parts);
        double perCrew = Pulsar4X.Engine.GameSettings.DefaultShipLifeSupport_kWPerCrew * CrewTech.LifeSupportFactor(info.Data);
        double reactors = parts.Where(p => p.design.HasAttribute<Pulsar4X.Energy.EnergyGenerationAtb>())
            .Sum(p => p.design.GetAttribute<Pulsar4X.Energy.EnergyGenerationAtb>().PowerOutputMax * p.count);
        double sustain = parts.Where(p => p.design.HasAttribute<WarpDriveAtb>())
            .Sum(p => p.design.GetAttribute<WarpDriveAtb>().BubbleSustainCost * p.count);
        TestContext.Out.WriteLine($"Freighter: crew capacity {split.Capacity}, officer slots {split.OfficerSlots}, passenger berths {passengers}, "
            + $"life-support people {people}, per person {perCrew} kW, life support {people * perCrew} kW, reactors {reactors} kW, sustain {sustain} kW");

        Assert.That(passengers, Is.EqualTo(100), "Passenger Quarters 100");
        Assert.That(people, Is.EqualTo(split.Capacity + (split.OfficerSlots >= 1 ? 1 : 0) + passengers));

        // The designer's life-support row: the same people count times the same rate.
        var volume = StorageSpaceProcessor.CalculatedMaxStorage(freighter);
        var full = ShipDesignUi.FullLifeSupportLoad(split.Capacity + (split.OfficerSlots >= 1 ? 1 : 0),
            volume.TryGetValue(SpeciesCargo.CargoType, out var v) ? v : 0, SpeciesCargo.VolumePerPerson, perCrew);
        Assert.That(full.Passengers, Is.EqualTo(passengers), "designer passenger count matches the engine");

        var warnings = WarpMath.DesignWarpWarnings(parts, CrewTech.LifeSupportFactor(info.Data), Pulsar4X.Engine.GameSettings.DefaultShipLifeSupport_kWPerCrew, info.Data.CargoGoods);
        foreach (var w in warnings) TestContext.Out.WriteLine("warning: " + w);
        // Item 73: refit with the 10 t reactor and two solar arrays; on its plant alone it is still short.
        Assert.That(warnings.Any(w => w.StartsWith("Can't warp") && w.Contains("Life support")), Is.True, "the plant alone cannot power warp plus full life support");
    }

    [Test]
    public void DesignWithoutPassengerQuarters_CountsCrewAndCaptainOnly()
    {
        var (_, player) = Start();
        var info = player.GetDataBlob<FactionInfoDB>();
        foreach (var design in info.ShipDesigns.Values)
        {
            if (ShipCrew.PassengerBerths(design.Components) != 0)
                continue;
            var split = ShipCrew.Split(design.Components);
            long expected = split.Automated ? 0 : split.Capacity + (split.OfficerSlots >= 1 ? 1 : 0);
            Assert.That(ShipCrew.DesignLifeSupportPeople(design.Components), Is.EqualTo(expected), design.Name);
        }
    }
}
