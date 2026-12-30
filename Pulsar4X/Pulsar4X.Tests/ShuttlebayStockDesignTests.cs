using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Shuttlebay rework 1219, stock designs (Jon's decision): Freighter and Tanker carry 6 Standard shuttles, the Colony Ship 4 Standard,
/// both Starships and the Cargo Courier 1 Light (19 Dec playtest: the smallest stock bay carries a single shuttle); their crew fits their bunks, and their delta-v is measured (dry mass and the
/// rocket equation on full tanks, as the ship designer shows it).
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ShuttlebayStockDesignTests
{
    const string BaseMod = "Pulsar4x";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTech = "Pulsar4x.Scenario.WarpTechStart";

    static readonly Dictionary<string, (Game Game, Entity Faction)> Starts = new();

    static (Game game, Entity faction) Start(string scenarioId)
    {
        if (Starts.TryGetValue(scenarioId, out var cached))
            return cached;
        ModsState.RefreshModsList("Data");
        var paths = new List<string> { ModsState.AvailableMods.Single(m => m.Mod.ModName == BaseMod).Path };
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenarioId);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(paths, "Bay Corp", "BAY", catalog.Species.First().Id, catalog.Colonies.First().Id,
            systems.First().Id, systems.First().StartingBodies.First().Id, systems.Select(s => s.Id).ToList(), 10, 12345678,
            100_000_000, true, "", "");
        var result = GameLifecycle.CreateGameCore(store, request)!.Value;
        Starts[scenarioId] = (result.game, result.faction);
        return Starts[scenarioId];
    }

    /// <summary>Dry mass (kg), delta-v on full tanks (m/s), crew and bunks of a design.</summary>
    internal static (double DryKg, double DvMps, int Crew, int Berths, double RateKgS, double RangeMps, int Shuttles, string Bay) Measure(ShipDesign design, FactionInfoDB info)
    {
        double dry = design.MassPerUnit;
        var engine = design.Components.Select(c => c.design).FirstOrDefault(d => d.HasAttribute<NewtonionThrustAtb>());
        double dv = 0;
        if (engine != null)
        {
            var thrust = engine.GetAttribute<NewtonionThrustAtb>();
            var fuel = info.Data.CargoGoods.GetAny(thrust.FuelType);
            var stores = StorageSpaceProcessor.CalculatedMaxStorage(design);
            double fuelKg = fuel != null && stores.TryGetValue(fuel.CargoTypeID, out var volume) ? volume * fuel.MassPerUnit / fuel.VolumePerUnit : 0;
            dv = OrbitMath.TsiolkovskyRocketEquation(dry + fuelKg, dry, thrust.ExhaustVelocity);
        }
        var (rate, range) = StorageSpaceProcessor.CalcRateAndRange(design);
        var bay = design.Components.Where(c => c.design.HasAttribute<CargoTransferAtb>()).ToList();
        int shuttles = bay.Sum(c => (int)Math.Round(c.design.DisplayProperties.GetValueOrDefault("Rows") > 0
            ? Convert.ToDouble(c.design.TemplatePropertyValues.First(p => p.propName == "Shuttle Count").propValue) * c.count : 0));
        return (dry, dv, ShipCrew.PartCrew(design.Components), ShipCrew.Berths(design.Components), rate, range, shuttles,
            string.Join(",", bay.Select(c => c.design.UniqueID)));
    }

    [TestCase(WarpTech, "default-ship-design-freighter", "default-design-shuttlebay", 6, 16.667)]
    [TestCase(WarpTech, "default-ship-design-tanker", "default-design-shuttlebay", 6, 16.667)]
    [TestCase(WarpTech, "default-ship-design-colony-ship", "default-design-shuttlebay-standard-4", 4, 11.111)]
    [TestCase(WarpTech, "default-ship-design-starship", "default-design-shuttlebay-light-1", 1, 0.833)]
    [TestCase(WarpTech, "default-ship-design-courier", "default-design-shuttlebay-light-1", 1, 0.833)]
    public void StockShip_CarriesItsShuttlebay_AndItsCrewFits(string scenario, string designId, string bayId, int shuttles, double rate)
    {
        var (_, faction) = Start(scenario);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.ShipDesigns.ContainsKey(designId), designId);
        var design = info.ShipDesigns[designId];
        var m = Measure(design, info);
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"{scenario} {design.Name}: dry {m.DryKg / 1000:0.0} t, dv {m.DvMps:0} m/s, crew {m.Crew}/{m.Berths} bunks, {m.Shuttles} shuttles {m.RateKgS:0.###} kg/s at {m.RangeMps:0} m/s ({m.Bay})"));
        Assert.That(m.Bay, Is.EqualTo(bayId));
        Assert.That(m.Shuttles, Is.EqualTo(shuttles));
        Assert.That(m.RateKgS, Is.EqualTo(rate).Within(0.01));
        Assert.That(m.Crew, Is.LessThanOrEqualTo(m.Berths), "the crew fits the bunks");
        Assert.That(ShipCrew.DesignCrewWarnings(design.Components), Is.Empty);
    }

    [TestCase(WarpTech, "default-ship-design-miner")]
    [TestCase(WarpTech, "default-ship-design-gunship")]
    [TestCase(WarpTech, "default-ship-design-surveyor")]
    // Early Tech tutorial 1219: the Starship starts with no bay; the tutorial has the player design one in.
    [TestCase(EarlyTech, "early-ship-design-starship")]
    public void OtherStockShips_HaveNoShuttlebay(string scenario, string designId)
    {
        var (_, faction) = Start(scenario);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!info.ShipDesigns.TryGetValue(designId, out var design))
            Assert.Ignore(designId + " is not in this start");
        Assert.That(design.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()), Is.False);
    }

    /// <summary>19 Dec 2026 playtest: the smallest stock bay carries a single Light shuttle, and the designer allows one.</summary>
    [TestCase(WarpTech)]
    [TestCase(EarlyTech)]
    public void TheSmallestStockBay_CarriesOneLightShuttle_WithinTheTemplate(string scenario)
    {
        var (_, faction) = Start(scenario);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var bays = info.ComponentDesigns.Values.Where(d => d.TemplateID == "cargo-Shuttlebay").ToList();
        double Count(ComponentDesign d) => Convert.ToDouble(d.TemplatePropertyValues.First(p => p.propName == "Shuttle Count").propValue);
        double Class(ComponentDesign d) => Convert.ToDouble(d.TemplatePropertyValues.First(p => p.propName == "Shuttle Class").propValue);
        var smallest = bays.OrderBy(Count).First();
        Assert.That(smallest.UniqueID, Is.EqualTo("default-design-shuttlebay-light-1"));
        Assert.That(smallest.Name, Is.EqualTo("Cargo Shuttlebay 1 Light I"));
        Assert.That(Count(smallest), Is.EqualTo(1));
        Assert.That(Class(smallest), Is.EqualTo(1), "Light");
        Assert.That(bays.Any(d => d.UniqueID == "default-design-shuttlebay-light-2"), Is.False, "the old two-shuttle id is gone");

        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(info.Data.ComponentTemplates["cargo-Shuttlebay"], info.Data, factionTechDB, "bay-check");
        var count = designer.ComponentDesignProperties["Shuttle Count"];
        count.SetMin(); count.SetMax();
        Assert.That(count.MinValue, Is.LessThanOrEqualTo(1));
        Assert.That(count.MaxValue, Is.GreaterThanOrEqualTo(1));
        count.SetValueFromInput(1);
        Assert.That(count.Value, Is.EqualTo(1), "the designer keeps one shuttle");
    }

    [Test]
    public void TheRetired2500Bay_IsGone()
    {
        var (_, faction) = Start(WarpTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.ComponentDesigns.ContainsKey("default-design-shuttlebay-2500"), Is.False);
    }
}
