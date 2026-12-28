using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Colony batteries before fuel plants (28 Dec 2026): in the daily pass the grid batteries cover the shortfall of the
/// tiers below Battery discharge before fuel plants run, fuel is never burnt to charge the batteries, and each fuel
/// plant records its average output over the pass.
/// </summary>
[TestFixture]
public class ColonyBatteryBeforeFuelTests
{
    ModDataStore _store = null!;
    Game _game = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    Entity _species = null!;
    Entity _earthBody = null!;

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
        _game.LocalHumanFactionId = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _species = SpeciesFactory.CreateFromBlueprint(_sol, _store.Species["species-human"]);
        _species.FactionOwnerID = _player.Id;
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(_species);
        _earthBody = NameLookup.GetFirstEntityWithName(_sol, "Earth");
    }

    /// <summary>(a) At night, charged batteries carry the demand and the thermal plant burns nothing.</summary>
    [Test]
    public void Night_ChargedBatteries_CarryTheDemand_AndTheThermalPlantBurnsNothing()
    {
        var (colony, power, plant) = Colony(demandShareOfPeak: 0.3, packs: 2, thermal: true);
        ColonyPowerProcessor.FillBatteries(colony);
        AtHourAngle(colony, 180);
        Assert.That(power.SunUp, Is.False);

        ColonyPowerProcessor.RunDay(colony, 3600);

        Assert.That(Burnt(power), Is.EqualTo(0).Within(1e-9), "the batteries cover the night");
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(power.Demand_kW).Within(1e-6));
        Assert.That(power.Dispatched_kW, Is.EqualTo(0).Within(1e-9));
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(Line(power, plant).ActualOutput_kW, Is.EqualTo(0));
    }

    /// <summary>(b) When the batteries can give only part of the demand, the fuel plant makes up just the rest.</summary>
    [Test]
    public void Night_BatteriesRunShort_FuelPlantCoversOnlyTheRemainder()
    {
        var (colony, power, plant) = Colony(demandShareOfPeak: 0.3, packs: 2, thermal: true);
        AtHourAngle(colony, 180);
        double seconds = 3600;
        // Enough charge for half the demand over the hour.
        power.Stored_kJ = power.Demand_kW * seconds / 2;
        double stored = power.Stored_kJ;
        double supply = ColonyPowerProcessor.BatterySupply_kW(power, seconds);
        Assert.That(supply, Is.EqualTo(power.Demand_kW / 2).Within(1e-6), "the charge, not the discharge rate, limits the packs");

        ColonyPowerProcessor.RunDay(colony, seconds);

        double expectedFuelDelivered = power.Demand_kW - supply;
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(supply).Within(1e-6), "the packs give all they hold");
        Assert.That(power.Stored_kJ, Is.EqualTo(0).Within(1e-3));
        Assert.That(stored, Is.GreaterThan(0));
        Assert.That(power.Dispatched_kW * power.GridEfficiency, Is.EqualTo(expectedFuelDelivered).Within(1e-6), "fuel covers only the rest");
        Assert.That(Burnt(power), Is.GreaterThan(0));
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        double actual = Line(power, plant).ActualOutput_kW!.Value;
        Assert.That(actual, Is.EqualTo(expectedFuelDelivered / power.GridEfficiency).Within(1e-6));
        Assert.That(actual, Is.LessThan(Line(power, plant).Output_kW), "well under its capacity");
    }

    /// <summary>(c) With no sun and empty batteries, the fuel plant runs the colony but does not charge the batteries.</summary>
    [Test]
    public void Night_FuelPlant_RunsTheDemand_ButDoesNotChargeTheBatteries()
    {
        var (colony, power, plant) = Colony(demandShareOfPeak: 0.3, packs: 2, thermal: true);
        AtHourAngle(colony, 180);
        power.Stored_kJ = 0;

        ColonyPowerProcessor.RunDay(colony, 3600);

        Assert.That(power.Dispatched_kW * power.GridEfficiency, Is.EqualTo(power.Demand_kW).Within(1e-6), "fuel runs the demand only");
        Assert.That(power.BatteryCharge_kW, Is.EqualTo(0).Within(1e-9), "no fuel goes into the batteries");
        Assert.That(power.Stored_kJ, Is.EqualTo(0).Within(1e-6));
        Assert.That(Burnt(power), Is.GreaterThan(0));
        Assert.That(Line(power, plant).ActualOutput_kW, Is.EqualTo(power.Demand_kW / power.GridEfficiency).Within(1e-6));
    }

    /// <summary>(c) By day, spare solar still charges the batteries, and the fuel plant stays off.</summary>
    [Test]
    public void Day_SpareSolar_StillChargesTheBatteries_WithoutFuel()
    {
        var (colony, power, _) = Colony(demandShareOfPeak: 0.3, packs: 2, thermal: true);
        AtHourAngle(colony, 0);
        power.Stored_kJ = 0;

        ColonyPowerProcessor.RunDay(colony, 3600);

        Assert.That(power.BatteryCharge_kW, Is.GreaterThan(0), "spare solar charges the packs");
        Assert.That(power.Stored_kJ, Is.GreaterThan(0));
        Assert.That(Burnt(power), Is.EqualTo(0).Within(1e-9));
    }

    /// <summary>
    /// (d) A tier put above Battery discharge gets grid power only: at night the fuel plant runs for it, and the
    /// batteries are kept for the tiers below Battery discharge.
    /// </summary>
    [Test]
    public void CustomOrder_TierAboveBatteryDischarge_IsCoveredByFuel_BeforeTheBatteriesDischarge()
    {
        var (colony, power, plant) = Colony(demandShareOfPeak: 0.3, packs: 2, thermal: true);
        power.PriorityOrder = new List<PowerPriority>
        {
            PowerPriority.LifeSupport,
            PowerPriority.BatteryDischarge,
            PowerPriority.Control,
            PowerPriority.Storage,
            PowerPriority.Industry,
            PowerPriority.Mining,
            PowerPriority.Research,
            PowerPriority.BatteryCharge,
        };
        ColonyPowerProcessor.FillBatteries(colony);
        double stored = power.Stored_kJ;
        AtHourAngle(colony, 180);

        ColonyPowerProcessor.RunDay(colony, 3600);

        Assert.That(power.Dispatched_kW * power.GridEfficiency, Is.EqualTo(power.Demand_kW).Within(1e-6), "fuel runs life support");
        Assert.That(Burnt(power), Is.GreaterThan(0));
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(0).Within(1e-9), "life support is above Battery discharge");
        Assert.That(power.Stored_kJ, Is.EqualTo(stored).Within(1e-6));
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(Line(power, plant).ActualOutput_kW, Is.EqualTo(power.Demand_kW / power.GridEfficiency).Within(1e-6));
    }

    /// <summary>(e) The average output is the time-weighted output over the pass, survives a recalc, and reaches the view.</summary>
    [Test]
    public void FuelPlant_RecordsItsAverageOutputOverTheDay_AndTheViewShowsIt()
    {
        var (colony, power, plant) = Colony(demandShareOfPeak: 0.3, packs: 0, thermal: true);
        var view0 = View(colony).Plants.Single(p => p.DesignId == plant.UniqueID);
        Assert.That(view0.ActualOutput_kW, Is.Null, "no daily pass yet");

        // Noon to noon: the sun is up about half the day and carries the demand then; the plant runs the night.
        AtHourAngle(colony, 0);
        ColonyPowerProcessor.RunDay(colony);

        var line = Line(power, plant);
        double avg = line.ActualOutput_kW!.Value;
        Assert.That(avg, Is.GreaterThan(0));
        Assert.That(avg, Is.LessThan(line.Output_kW * 0.75), "idle while the sun is up");
        double kgPerKJ = line.FuelKgPerKJ;
        Assert.That(Burnt(power), Is.EqualTo(avg * kgPerKJ * 86400).Within(1e-3), "burn matches the average output");

        ColonyPowerProcessor.Recalc(colony);
        Assert.That(Line(power, plant).ActualOutput_kW, Is.EqualTo(avg).Within(1e-9), "a recalc keeps the last day's average");

        var view = View(colony).Plants.Single(p => p.DesignId == plant.UniqueID);
        Assert.That(view.ActualOutput_kW, Is.EqualTo(avg).Within(1e-9));
        Assert.That(view.Output_kW, Is.EqualTo(line.Output_kW), "capacity is still reported");
    }

    // ---- helpers ----

    static double Burnt(ColonyPowerDB power) => power.FuelBurnt_kgLastDay.Values.Sum();

    static ColonyPowerPlant Line(ColonyPowerDB power, ComponentDesign plant) => power.Plants.Single(p => p.DesignId == plant.UniqueID);

    ColonyPowerView View(Entity colony) => new GameProjector(_game).ProjectEntity(colony, _player.Id).GetView<ColonyPowerView>()!;

    /// <summary>
    /// An equatorial Earth colony with every installation taken out, then a solar farm, <paramref name="packs"/> 100 t grid
    /// packs and optionally a thermal plant with fuel and a tank, its life support set to
    /// <paramref name="demandShareOfPeak"/> of the farm's full output.
    /// </summary>
    (Entity colony, ColonyPowerDB power, ComponentDesign plant) Colony(double demandShareOfPeak, int packs, bool thermal)
    {
        var colony = ColonyFactory.CreateFromBlueprint(_game, _player, _species, _sol, _earthBody, _store.Colonies["colony-earth"]);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var (design, _) in instances.DesignsAndComponentCount.ToList())
            foreach (var c in instances.GetComponentsBySpecificDesign(design.UniqueID).ToList())
                colony.RemoveComponent(c);
        colony.AddComponent(TemplateDesign("solar-farm"));
        if (packs > 0)
            colony.AddComponent(TemplateDesign("grid-battery", ("Mass", 100000)), packs);
        var plant = TemplateDesign("thermal-plant", ("Size", 10));
        if (thermal)
        {
            colony.AddComponent(plant);
            colony.AddComponent(FactionDesign("default-design-fuel-tank-3000"));
            if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Pulsar4X.Storage.CargoTransferProcessor.AddRemoveCargoMass(colony, factionInfo.Data.CargoGoods.GetAny("hydrocarbons")!, 1_000_000);
        }
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        info.SiteLatitudeDeg = 0;
        info.Population[_species.Id] = 1000;
        ColonyPowerProcessor.Recalc(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double perPerson = power.LifeSupport_kW / power.LifeSupportColonists;
        long others = power.LifeSupportColonists - 1000;
        info.Population[_species.Id] = Math.Max(1, (long)(demandShareOfPeak * power.SolarPeak_kW / perPerson) - others);
        ColonyPowerProcessor.Recalc(colony);
        Assert.That(power.Demand_kW, Is.EqualTo(power.LifeSupport_kW), "life support is the only load");
        if (thermal)
        {
            var line = Line(power, plant);
            Assert.That(line.Output_kW, Is.GreaterThan(power.Demand_kW / power.GridEfficiency), "the plant can run the colony alone");
            Assert.That(line.Note, Is.Null, "fuelled and with air");
        }
        return (colony, power, plant);
    }

    static void AtHourAngle(Entity colony, double hourAngleDeg)
    {
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!info.PlanetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var body)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        double day = body.LengthOfDay.TotalSeconds;
        info.SiteLongitudeDeg = BodySpin.SubStellarLongitude(colony.StarSysDateTime, day) * 180 / Math.PI + hourAngleDeg;
        ColonyPowerProcessor.Recalc(colony);
    }

    ComponentDesign TemplateDesign(string templateId, params (string key, double value)[] properties)
    {
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = playerFactionInfoDB.Data;
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-bat-" + string.Join("-", properties.Select(p => p.value)) + "-" + Guid.NewGuid().ToString("N")[..6],
            Name = templateId + " " + string.Join(" ", properties.Select(p => p.value)),
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property
            {
                Key = p.key,
                Value = new Newtonsoft.Json.Linq.JValue(p.value),
            }).ToList(),
        };
        return ComponentDesignFromJson.Create(_player, data, blueprint);
    }

    ComponentDesign FactionDesign(string id)
    {
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return (ComponentDesign)factionInfoDB.IndustryDesigns[id];
    }
}
