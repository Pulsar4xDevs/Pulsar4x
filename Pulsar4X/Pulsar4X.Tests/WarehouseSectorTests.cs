using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Warehouse filter categories follow the industry sector that produces each good (backlog 33, Jon 2026-12-06:
/// plastic belongs with its refinery, not with consumer goods). The client reads the sector from the faction's
/// production lines; the engine's IndustryTypeID is the truth it is checked against here.
/// </summary>
[TestFixture]
public class WarehouseSectorTests
{
    static ConstructibleItemView Item(string id, bool material = false, bool ship = false, ComponentMountFlags mount = 0)
        => new(id, id, 1, 1, false) { IsMaterial = material, IsShipDesign = ship, MountFlags = mount };

    static ProductionLineView Line(string facility, params ConstructibleItemView[] items)
        => new(facility + "-line", facility + " #1", 0) { FacilityDesignName = facility, Constructibles = items };

    [Test]
    public void Producers_SplitTheFactory_AndNameMaterialOnlyLinesAfterTheirFacility()
    {
        var industries = new[]
        {
            new IndustryView(new[]
            {
                Line("Factory",
                    Item("engine", mount: ComponentMountFlags.ShipComponent),
                    Item("sensor", mount: ComponentMountFlags.ShipComponent | ComponentMountFlags.PlanetInstallation),
                    Item("missile"),
                    Item("mine", mount: ComponentMountFlags.PlanetInstallation | ComponentMountFlags.ShipCargo),
                    Item("consumer-goods", material: true)),
                Line("Prefab Refinery", Item("plastic", material: true)),
                Line("Ship Yard", Item("freighter", ship: true)),
            }),
            new IndustryView(new[]
            {
                Line("Refinery", Item("plastic", material: true), Item("rp-1", material: true)),
                Line("Farm", Item("food", material: true)),
            }),
        };

        var producers = WarehouseSectors.Producers(industries);

        Assert.That(producers["engine"], Is.EqualTo(WarehouseSectors.ShipComponents));
        Assert.That(producers["sensor"], Is.EqualTo(WarehouseSectors.ShipComponents));
        Assert.That(producers["missile"], Is.EqualTo(WarehouseSectors.ShipComponents));
        Assert.That(producers["mine"], Is.EqualTo(WarehouseSectors.ColonyFacilities));
        Assert.That(producers["consumer-goods"], Is.EqualTo(WarehouseSectors.OtherGoods));
        Assert.That(producers["freighter"], Is.EqualTo(WarehouseSectors.Shipyard));
        // The shorter facility name labels a sector, whichever colony is read first.
        Assert.That(producers["plastic"], Is.EqualTo("Refinery"));
        Assert.That(producers["rp-1"], Is.EqualTo("Refinery"));
        Assert.That(producers["food"], Is.EqualTo("Farm"));
    }

    [Test]
    public void SectorOf_FallsBackToMiningForMinerals_ThenNoProducer()
    {
        var producers = new Dictionary<string, string> { ["plastic"] = "Refinery" };
        var plastic = new WarehouseStockRow("plastic", "Plastic", null, null, 0, 0, false) { ItemKind = "Processed Material" };
        var iron = new WarehouseStockRow("iron", "Iron", null, null, 0, 0, false) { ItemKind = "Mineral" };
        var odd = new WarehouseStockRow("odd", "Odd", null, null, 0, 0, false);

        Assert.That(WarehouseSectors.SectorOf(plastic, producers), Is.EqualTo("Refinery"));
        Assert.That(WarehouseSectors.SectorOf(iron, producers), Is.EqualTo(WarehouseSectors.Mining));
        Assert.That(WarehouseSectors.SectorOf(odd, producers), Is.EqualTo(WarehouseSectors.NoProducer));

        var rows = new[] { plastic, iron, odd };
        Assert.That(WarehouseStockFilter.Sectors(rows, producers),
            Is.EqualTo(new[] { "Mining", "No producer", "Refinery" }));
        Assert.That(WarehouseStockFilter.ApplySector(rows, null, "Refinery", producers).Select(r => r.CargoId),
            Is.EqualTo(new[] { "plastic" }));
        Assert.That(WarehouseStockFilter.ApplySector(rows, "ir", "", producers).Select(r => r.CargoId),
            Is.EqualTo(new[] { "iron" }));
    }

    [Test]
    public void EveryGood_LandsInItsProducingSector_InALoadedGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;

        // Earth has the refinery, factory and yard; a farm is added so agriculture has a line too.
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol,
            NameLookup.GetFirstEntityWithName(sol, "Earth"), store.Colonies["colony-earth"]);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        earth.AddComponent(info.ComponentDesigns["default-design-farm-site"]);
        earth.AddComponent(info.ComponentDesigns["default-design-recycler"]);

        var earthView = new GameProjector(game).ProjectEntity(earth, player.Id);
        var producers = WarehouseSectors.Producers(new[] { earthView.GetView<IndustryView>() });

        var designs = info.IndustryDesigns;
        string refinery = producers["plastic"];
        string farm = producers["food"];
        Assert.That(new[] { refinery, farm }, Has.None.EqualTo(WarehouseSectors.OtherGoods)
            .And.None.EqualTo(WarehouseSectors.ShipComponents)
            .And.None.EqualTo(WarehouseSectors.ColonyFacilities));
        Assert.That(refinery, Is.Not.EqualTo(farm));
        Assert.That(refinery, Is.EqualTo("Refinery"));
        Assert.That(farm, Is.EqualTo("Farm"));

        // The engine's industry type is the truth for the sector. Factory output (component, installation and
        // ordnance construction) is split by where the design mounts: planet-only is a colony facility,
        // anything a ship can mount (and ordnance) a ship component.
        string Expected(IConstructableDesign design)
        {
            switch (design.IndustryTypeID)
            {
                case "refining": return refinery;
                case "agriculture": return farm;
                case "recycling": return "Recycler";
                case "manufacturing": return WarehouseSectors.OtherGoods;
                case "ship-assembly": return WarehouseSectors.Shipyard;
                case "component-construction":
                case "installation-construction":
                case "ordnance-construction":
                    return design is ComponentDesign component
                           && component.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation)
                           && !component.ComponentMountType.HasFlag(ComponentMountType.ShipComponent)
                        ? WarehouseSectors.ColonyFacilities
                        : WarehouseSectors.ShipComponents;
                default:
                    Assert.Fail($"{design.UniqueID}: unexpected industry type {design.IndustryTypeID}");
                    return "";
            }
        }

        var wrong = new List<string>();
        foreach (var (id, design) in designs)
        {
            string expected = Expected(design);
            string actual = producers.TryGetValue(id, out var sector) ? sector : "(none)";
            if (actual != expected)
                wrong.Add($"{design.Name} ({id}, {design.IndustryTypeID}): {actual}, expected {expected}");
        }
        Assert.That(wrong, Is.Empty);
        Assert.That(designs.Values.Select(d => d.IndustryTypeID).Distinct(), Does.Contain("refining")
            .And.Contain("manufacturing").And.Contain("agriculture").And.Contain("installation-construction")
            .And.Contain("component-construction"));

        // Plastic sits with the rest of the refinery's output, not with the factory's consumer goods.
        foreach (var refined in new[] { "stainless-steel", "rp-1", "space-crete" })
            Assert.That(producers[refined], Is.EqualTo(producers["plastic"]), refined);
        foreach (var made in new[] { "consumer-goods", "medical-supplies", "luxury-goods" })
            Assert.That(producers[made], Is.EqualTo(WarehouseSectors.OtherGoods), made);

        // Earth's actual warehouse rows: every one lands in its producer's sector (minerals in Mining).
        var rows = WarehouseStockUi.Rows(earthView.GetView<CargoStorageView>());
        Assert.That(rows, Is.Not.Empty);
        foreach (var row in rows)
        {
            string sector = WarehouseSectors.SectorOf(row, producers);
            if (designs.TryGetValue(row.CargoId, out var design))
                Assert.That(sector, Is.EqualTo(Expected(design)), row.Name);
            else if (row.ItemKind == "Mineral")
                Assert.That(sector, Is.EqualTo(WarehouseSectors.Mining), row.Name);
            else
                Assert.Fail($"{row.Name} ({row.CargoId}, kind '{row.ItemKind}') is neither a faction design nor a mineral");
        }
    }
}
