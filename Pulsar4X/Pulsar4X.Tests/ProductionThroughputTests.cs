using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Power balance (5 Dec 2026): installed loads are split from process capacity, so line throughput must not move.
/// </summary>
[TestFixture]
public class ProductionThroughputTests
{
    ModDataStore _store = null!;
    Game _game = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    Entity _species = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);

        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);

        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _species = SpeciesFactory.CreateFromBlueprint(_sol, _store.Species["species-human"]);
        _species.FactionOwnerID = _player.Id;
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(_species);

        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, _species, _sol, earth, _store.Colonies["colony-earth"]);
    }

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB) ? playerFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    ColonyPowerDB Power => _earth.TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB) ? colonyPowerDB : throw new KeyNotFoundException(nameof(ColonyPowerDB));


    /// <summary>
    /// Points a single job of each item completes in one day on Earth HQ's refinery, factory and shipyard, and the kWh it
    /// spends, as measured on the tree before the 5 Dec 2026 power balance (80a6aa3fb). That pass raised the installed
    /// loads (Power Draw) of those lines without touching their process capacity, which still caps a day's energy, so
    /// none of these may move: refining throughput is set by the recipe's kWh per point against ~3,000 kWh a day,
    /// not by what the line draws. The order matters a little: a job that follows another on the line can finish a point
    /// more, so the items run in the order the baseline was measured.
    /// </summary>
    static readonly (string design, string item, int points, double energy_kWh)[] BeforePowerBalance =
    {
        ("default-design-refinery-site", "stainless-steel", 501, 1753.5),
        ("default-design-refinery-site", "rp-1", 501, 568.134),
        ("default-design-refinery-site", "methalox", 501, 1751.496),
        ("default-design-refinery-site", "hydrolox", 93, 3491.406),
        ("default-design-refinery-site", "ntp", 129, 3483),
        ("default-design-refinery-site", "plastic", 501, 1202.4),
        ("default-design-refinery-site", "fissile-fuels", 87, 3480),
        ("default-design-refinery-site", "space-crete", 501, 1002),
        ("default-design-factory-site", "consumer-goods", 101, 808),
        ("default-design-factory-site", "medical-supplies", 101, 545.4),
        ("default-design-factory-site", "luxury-goods", 101, 1131.2),
        ("default-design-factory-site", "default-design-farm-site", 101, 1010),
        ("default-design-factory-site", "default-design-farm-small", 101, 1010),
        ("default-design-factory-site", "default-design-ice-mine", 101, 1010),
        ("default-design-shipyard", "default-ship-design-courier", 401, 2005),
        ("default-design-shipyard", "default-ship-design-freighter", 401, 2005),
        ("default-design-shipyard", "default-ship-design-colony-ship", 401, 2005),
        ("default-design-shipyard", "default-ship-design-tanker", 401, 2005),
        // Measured as 400 / 2000 kWh while the stores were too full to hold all their parts; with every part stored
        // they make the day's 401 points like the other ships.
        ("default-design-shipyard", "default-ship-design-gunship", 401, 2005),
        ("default-design-shipyard", "default-ship-design-dropship", 401, 2005)
    };

    [Test]
    public void LineThroughput_IsUnchangedByTheInstalledLoad()
    {
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        string? previous = null;
        foreach (var (designId, itemId, expectedPoints, expectedEnergy) in BeforePowerBalance)
        {
            var line = industry.ProductionLines.First(l => instances.AllComponents.TryGetValue(l.Key, out var c) && c.Design.UniqueID == designId).Value;
            foreach (var l in industry.ProductionLines.Values) l.Jobs.Clear();
            // The last item's unused inputs leave, so the stores have room for all of this one's and each item is
            // measured on a full set of inputs (the gunship and dropship once made 400 on a partial set).
            if (previous != null)
                foreach (var (id, amount) in Info.IndustryDesigns[previous].ResourceCosts)
                {
                    var cargo = Info.Data.CargoGoods.GetAny(id)!;
                    storage.RemoveUnitsByDesign(cargo, Math.Min(amount * 30, storage.GetUnitsStoredByDesign(cargo, false)));
                }
            previous = itemId;
            var job = new IndustryJob(Info, itemId);
            job.InitialiseJob(30, false);
            line.Jobs.Add(job);
            foreach (var (id, amount) in Info.IndustryDesigns[itemId].ResourceCosts) Add(id, amount * 30);
            ColonyPowerProcessor.Recalc(_earth);
            new IndustryProcessor().ProcessEntity(_earth, 0);
            double points = job.NumberCompleted * (double)job.ProductionPointsCost + (job.ProductionPointsCost - job.ProductionPointsLeft);
            Assert.That(points, Is.EqualTo(expectedPoints).Within(0.5), $"{designId} {itemId} points a day");
            Assert.That(job.EnergyUsed, Is.EqualTo(expectedEnergy).Within(0.1), $"{designId} {itemId} kWh a day");
        }
    }

    void Add(string id, long units)
    {
        var cargo = Info.Data.CargoGoods.GetAny(id)!;
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(cargo, units);
    }

}
