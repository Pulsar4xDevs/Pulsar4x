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
/// Solar day/night (23 Dec 2026): a colony's solar farms give full output while the sun is above its horizon and none
/// below, from its site on its turning body (<see cref="ColonySunlight"/>), and the daily pass runs day and night apart so
/// the batteries carry the night.
/// </summary>
[TestFixture]
public class ColonySolarDayNightTests
{
    const double Day = 86400;
    /// <summary>A 100 t grid battery pack: 5e7 kJ, 0.15 C (2,083 kW), 90 % round trip.</summary>
    const double PackStore_kJ = 100000 * 500;

    ModDataStore _store = null!;
    Game _game = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    Entity _species = null!;
    Entity _earthBody = null!;
    Entity _lunaBody = null!;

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
        _lunaBody = NameLookup.GetFirstEntityWithName(_sol, "Luna");
    }

    // ---- day side and night side ----

    [Test]
    public void DaySide_GivesSolarAndCharges_NightSide_GivesNoneAndDrainsTheBatteries()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 2);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double peak = power.SolarPeak_kW;
        Assert.That(peak, Is.GreaterThan(0));

        AtHourAngle(colony, 0);                                     // local noon
        Assert.That(power.SunUp, Is.True);
        ColonyPowerProcessor.RunDay(colony, 3600);
        Assert.That(power.Dispatched_kW, Is.GreaterThan(power.Demand_kW / power.GridEfficiency), "the farms run the colony and charge the packs");
        Assert.That(power.BatteryCharge_kW, Is.GreaterThan(0));
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(0));
        Assert.That(StatusOf(colony), Does.StartWith("Day, sets in"));

        // Half a turn on: the site is on the night side.
        AtHourAngle(colony, 180);
        Assert.That(power.SunUp, Is.False);
        Assert.That(power.SunlitShare, Is.EqualTo(0.5).Within(0.06), "an equatorial site has the sun up about half of the coming day");
        double before = power.Stored_kJ;
        ColonyPowerProcessor.RunDay(colony, 3600);
        Assert.That(power.Dispatched_kW, Is.EqualTo(0), "no solar at night");
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(power.Demand_kW).Within(1e-6), "the packs carry the whole demand");
        Assert.That(power.Stored_kJ, Is.EqualTo(before - power.Demand_kW * 3600).Within(1e-3));
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(StatusOf(colony), Does.StartWith("Night (occluded), dawn in"));
    }

    [Test]
    public void Batteries_DrainedOvernight_RechargeTheNextDay()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 2);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        ColonyPowerProcessor.FillBatteries(colony);
        double full = power.Stored_kJ;

        AtHourAngle(colony, 180);
        ColonyPowerProcessor.RunDay(colony, 6 * 3600);
        double drained = power.Stored_kJ;
        Assert.That(drained, Is.LessThan(full));

        AtHourAngle(colony, 0);
        ColonyPowerProcessor.RunDay(colony, 3 * 3600);
        Assert.That(power.BatteryCharge_kW, Is.GreaterThan(0));
        Assert.That(power.Stored_kJ, Is.GreaterThan(drained), "the next day tops the packs up");
    }

    [Test]
    public void EarthDay_OneDailyPass_ChargesByDayAndDischargesByNight()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 2);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        power.Stored_kJ = power.StoreMax_kJ / 2;
        AtHourAngle(colony, 0);                                     // noon to noon: half a day, a night, half a day

        ColonyPowerProcessor.RunDay(colony);

        Assert.That(power.BatteryCharge_kW, Is.GreaterThan(0), "by day");
        Assert.That(power.BatteryDischarge_kW, Is.GreaterThan(0), "by night");
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1), "the packs carry the night");
        var view = new GameProjector(_game).ProjectEntity(colony, _player.Id).GetView<ColonyPowerView>()!;
        Assert.That(view.BatteryCharge_kW, Is.EqualTo(power.BatteryCharge_kW));
        Assert.That(view.BatteryDischarge_kW, Is.EqualTo(power.BatteryDischarge_kW));
    }

    // ---- slow rotator ----

    [Test]
    public void Luna_HasNightsOfAboutTwoWeeks_EvenOnOneDayPasses()
    {
        var colony = SolarColony(_lunaBody, demandShareOfPeak: 0.3, packs: 0);
        if (!_lunaBody.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        double lunarDay = systemBodyInfoDB.LengthOfDay.TotalDays;
        Assert.That(lunarDay, Is.EqualTo(27.3).Within(0.1), "the game's Luna turns once in 27.3 days, its day length by the map's convention");

        // Sixty one-day windows: whole days of sun and whole days of dark, not half a day of sun every day.
        var start = colony.StarSysDateTime;
        var shares = Enumerable.Range(0, 60)
            .Select(k => ColonySunlight.At(colony, _lunaBody, start.AddDays(k), Day).SunlitShare)
            .ToList();
        int longestNight = 0, run = 0;
        foreach (var s in shares)
        {
            run = s == 0 ? run + 1 : 0;
            longestNight = Math.Max(longestNight, run);
        }
        Assert.That(longestNight, Is.InRange(12, 14), "about half of a 27.3-day turn in whole dark days");
        Assert.That(shares.Count(s => s == 1), Is.GreaterThanOrEqualTo(24), "and as many whole days of sun");
        Assert.That(shares.Average(), Is.EqualTo(0.5).Within(0.06));

        // A one-day pass at lunar midnight: no solar at all.
        AtHourAngle(colony, 180);
        ColonyPowerProcessor.RunDay(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(power.Dispatched_kW, Is.EqualTo(0));
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(0), "no packs, no sun");
        Assert.That(power.NextSunChange!.Value - colony.StarSysDateTime, Is.GreaterThan(TimeSpan.FromDays(6)), "dawn is a week off");
    }

    // ---- long passes ----

    [Test]
    public void FiveDayPass_OnEarth_IsNeitherAllDayNorAllNight_AndNoPacksMeansNoNightPower()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 0);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        foreach (double hourAngle in new[] { 0.0, 90, 180, 270 })
        {
            AtHourAngle(colony, hourAngle);
            var window = ColonySunlight.At(colony, _earthBody, colony.StarSysDateTime, 5 * Day);
            Assert.That(window.SunlitShare, Is.EqualTo(0.5).Within(0.06), $"hour angle {hourAngle}");
            Assert.That(window.Segments.Count, Is.InRange(10, 11), "five days and five nights");

            ColonyPowerProcessor.RunDay(colony, 5 * Day);
            // The farms give three times the demand by day, but nothing carries the nights.
            Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(window.SunlitShare).Within(1e-6), $"hour angle {hourAngle}");
            Assert.That(power.Dispatched_kW, Is.EqualTo(power.Demand_kW / power.GridEfficiency * window.SunlitShare).Within(1e-6));
        }
    }

    [Test]
    public void FiveDayPass_OnEarth_OnePackCoversOnlyThePartOfEachNightItHolds()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 1);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        AtHourAngle(colony, 0);
        double nightHoursCovered = PackStore_kJ / power.Demand_kW / 3600;
        Assert.That(nightHoursCovered, Is.LessThan(12), "the test wants a pack smaller than a night");

        ColonyPowerProcessor.RunDay(colony, 5 * Day);

        double share = power.TierSatisfaction[PowerTier.LifeSupport];
        Assert.That(share, Is.GreaterThan(0.5), "the pack carries some of each night");
        Assert.That(share, Is.LessThan(0.5 + 5 * nightHoursCovered / 120 + 0.02), "but no more of a night than it holds");
        Assert.That(share, Is.LessThan(1));
    }

    // ---- bodies that do not turn ----

    [Test]
    public void NonRotatingBody_FacingSideIsAlwaysLit_FarSideAlwaysDark()
    {
        var colony = SolarColony(_lunaBody, demandShareOfPeak: 0.3, packs: 0);
        if (!_lunaBody.TryGetDataBlob<SystemBodyInfoDB>(out var lunaBodySystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        lunaBodySystemBodyInfoDB.LengthOfDay = TimeSpan.Zero;
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        info.SiteLatitudeDeg = 0;
        var now = colony.StarSysDateTime;
        var star = BodyOrientation.StarDirection(_lunaBody, now.AddDays(0.5));
        // The longitude facing the star (with no spin the body frame is fixed).
        var (bx, by, _) = BodySpin.SystemToBody(star.X, star.Y, star.Z, 0, BodyOrientation.Obliquity(_lunaBody), BodyOrientation.PoleAzimuth(_lunaBody));
        double facing = Math.Atan2(by, bx) * 180 / Math.PI;

        info.SiteLongitudeDeg = facing;
        var lit = ColonySunlight.At(colony, _lunaBody, now, 5 * Day);
        Assert.That(lit.UpNow, Is.True);
        Assert.That(lit.SunlitShare, Is.EqualTo(1));
        Assert.That(lit.NextChange, Is.Null);
        ColonyPowerProcessor.RunDay(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyPowerDB.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(StatusOf(colony), Is.EqualTo("Day (sun never sets)"));

        info.SiteLongitudeDeg = facing + 180;
        var dark = ColonySunlight.At(colony, _lunaBody, now, 5 * Day);
        Assert.That(dark.UpNow, Is.False);
        Assert.That(dark.SunlitShare, Is.EqualTo(0));
        ColonyPowerProcessor.RunDay(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var colonyColonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyColonyPowerDB.Dispatched_kW, Is.EqualTo(0));
        Assert.That(StatusOf(colony), Is.EqualTo("Night (occluded, no sunrise)"));
    }

    // ---- peak and average ----

    [Test]
    public void SolarFarm_NameplateIsFullSun_OutputIsTheDayAverage_AboutHalf()
    {
        var colony = SolarColony(_earthBody, demandShareOfPeak: 0.3, packs: 0);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var farm = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Solar);
        Assert.That(farm.Nameplate_kW, Is.EqualTo(power.SolarPeak_kW).Within(1e-6), "an undamaged farm: full sun");
        Assert.That(farm.Output_kW, Is.EqualTo(power.SolarPeak_kW * power.SunlitShare).Within(1e-6));
        Assert.That(farm.Output_kW / farm.Nameplate_kW, Is.EqualTo(ColonyPowerProcessor.SolarDayFraction).Within(0.06),
            "the day average is the old half-day figure");
    }

    // ---- helpers ----

    /// <summary>
    /// A colony on <paramref name="body"/> with every installation taken out, then one solar farm and
    /// <paramref name="packs"/> 100 t grid packs, at the equator, its population set so its life support is
    /// <paramref name="demandShareOfPeak"/> of the farm's full output.
    /// </summary>
    Entity SolarColony(Entity body, double demandShareOfPeak, int packs)
    {
        var colony = ColonyFactory.CreateFromBlueprint(_game, _player, _species, _sol, body, _store.Colonies["colony-earth"]);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var (design, _) in instances.DesignsAndComponentCount.ToList())
            foreach (var c in instances.GetComponentsBySpecificDesign(design.UniqueID).ToList())
                colony.RemoveComponent(c);
        colony.AddComponent(TemplateDesign("solar-farm"));
        if (packs > 0)
            colony.AddComponent(TemplateDesign("grid-battery", ("Mass", 100000)), packs);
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
        return colony;
    }

    /// <summary>Moves the colony's site to <paramref name="hourAngleDeg"/> from local noon now (0 noon, 180 midnight) and recalcs.</summary>
    static void AtHourAngle(Entity colony, double hourAngleDeg)
    {
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!info.PlanetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var planetEntitySystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        double day = planetEntitySystemBodyInfoDB.LengthOfDay.TotalSeconds;
        info.SiteLongitudeDeg = BodySpin.SubStellarLongitude(colony.StarSysDateTime, day) * 180 / Math.PI + hourAngleDeg;
        ColonyPowerProcessor.Recalc(colony);
    }

    string StatusOf(Entity colony)
        => new GameProjector(_game).ProjectEntity(colony, _player.Id).GetView<ColonyPowerView>()!
            .Plants.Single(p => p.Kind == "Solar").Status!;

    ComponentDesign TemplateDesign(string templateId, params (string key, double value)[] properties)
    {
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = playerFactionInfoDB.Data;
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-sun-" + string.Join("-", properties.Select(p => p.value)) + "-" + Guid.NewGuid().ToString("N")[..6],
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
}
