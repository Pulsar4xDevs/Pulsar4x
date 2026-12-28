using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Component "Volume" formulas in basemod are cubic metres at a believable bulk density, so ship and missile
/// parts are drawn and laid out at sizes that make sense next to each other.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("FastCheck")]
public class ComponentVolumeNormalizationTests
{
    const double MinDensity = 10;
    const double MaxDensity = 25000;

    /// <summary>Hollow parts (holds, tanks, bays, living space) and thin panels: their volume is space, not material.</summary>
    static readonly HashSet<string> Hollow = new()
    {
        "general-cargo-hold", "fuel-tank", "ordnance-cargo-hold", "cargo-Shuttlebay", "passenger-hold",
        "crew-quarters", "ship-command", "ship-construction", "solarArray", "salvage-module",
    };

    static ModDataStore _store = null!;
    static Entity _faction = null!;
    static FactionDataStore _data = null!;
    static FactionTechDB _tech = null!;

    [OneTimeSetUp]
    public void Load()
    {
        Built.Clear();
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _faction = FactionFactory.CreateBasicFaction(game, "Volume", "VO", 0);
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _data = factionInfoDB.Data;
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _tech = factionTechDB;
        foreach (var good in _data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            _data.Unlock(good);
    }

    static bool ShipOrMissile(ComponentMountType mount)
        => mount.HasFlag(ComponentMountType.ShipComponent) || mount.HasFlag(ComponentMountType.Missile);

    /// <summary>Each stock design is built once: the faction refuses the same design id twice.</summary>
    static readonly Dictionary<string, ComponentDesign> Built = new();

    static ComponentDesign Stock(string designId)
    {
        if (Built.TryGetValue(designId, out var built))
            return built;
        var blueprint = _store.ComponentDesigns[designId];
        _data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try { return Built[designId] = ComponentDesignFromJson.Create(_faction, _data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    [Test]
    public void EveryShipAndMissileTemplate_HasABelievableDensity_AtItsDefaults()
    {
        var failures = new List<string>();
        ComponentDesigner.StartResearched = true;
        try
        {
            foreach (var (id, template) in _store.ComponentTemplates)
            {
                if (!ShipOrMissile(template.MountType))
                    continue;
                var designer = new ComponentDesigner(template, _data, _tech, "volume-" + id);
                double volume = designer.VolumeM3Value;
                double density = designer.MassValue / volume;
                if (!(volume > 0))
                    failures.Add($"{id}: volume {volume} m^3");
                else if (density > MaxDensity)
                    failures.Add($"{id}: {density:0.##} kg/m^3 is denser than any material");
                else if (density < MinDensity && !Hollow.Contains(id))
                    failures.Add($"{id}: {density:0.##} kg/m^3 is lighter than a solid part ({designer.MassValue} kg in {volume:0.###} m^3)");
            }
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    [Test]
    public void EveryStockShipAndMissileDesign_HasABelievableDensity()
    {
        var failures = new List<string>();
        foreach (var (id, blueprint) in _store.ComponentDesigns)
        {
            if (!_store.ComponentTemplates.TryGetValue(blueprint.TemplateId, out var template) || !ShipOrMissile(template.MountType))
                continue;
            var design = Stock(id);
            double density = design.MassPerUnit / design.VolumePerUnit;
            if (!(design.VolumePerUnit > 0))
                failures.Add($"{id}: volume {design.VolumePerUnit} m^3");
            else if (density > MaxDensity)
                failures.Add($"{id}: {density:0.##} kg/m^3");
            else if (density < MinDensity && !Hollow.Contains(blueprint.TemplateId))
                failures.Add($"{id}: {density:0.##} kg/m^3");
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    [Test]
    public void ReactorAndSolarArray_AreSizedLikeTheEnginesSensorsAndWeaponsBesideThem()
    {
        var reactor = Stock("default-design-reactor-2t");
        var raptor = Stock("default-design-raptor");
        var laser = Stock("default-design-laser-weapon");
        var sensor = Stock("default-design-passive-sensor-s50");
        var solar = Stock("default-design_solarpanel");

        Assert.That(reactor.MassPerUnit, Is.EqualTo(raptor.MassPerUnit), "same mass, so the volumes compare directly");
        Assert.That(reactor.VolumePerUnit / raptor.VolumePerUnit, Is.InRange(0.2, 5), "a 2 t reactor beside a 2 t engine");
        Assert.That(reactor.VolumePerUnit / laser.VolumePerUnit, Is.InRange(0.1, 1), "a 2 t reactor beside a 1.3 t laser");
        Assert.That(solar.VolumePerUnit, Is.GreaterThan(sensor.VolumePerUnit), "a 100 m^2 array stows bigger than a 90 kg sensor");
        Assert.That(solar.VolumePerUnit, Is.LessThan(reactor.VolumePerUnit), "a 20 kg array is smaller than a 2 t reactor");
    }

    [Test]
    public void StockMissileParts_MakeAMissileSizedBody()
    {
        var srb = Stock("default-design-missile-srb");
        var warhead = Stock("default-design-prox-frag-5kg");
        var seeker = Stock("default-design-missle-sensors");
        double volume = srb.VolumePerUnit + warhead.VolumePerUnit + seeker.VolumePerUnit;

        Assert.That(volume, Is.InRange(0.005, 0.1), "25 kg of missile parts is tens of litres, not tens of cubic metres");
        Assert.That(Pulsar4X.Weapons.MissileBody.BodyRadius_m(volume), Is.InRange(0.03, 0.3));
    }
}
