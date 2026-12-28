using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Infrastructure has a temperature window (°C) beside its gravity and pressure windows. The level-0 track and window
/// cover both Luna and Earth, so a vacuum Luna colony needs no temperature or pressure research; the temperature techs
/// open the track and widen the window; a window wider than 70 °C or reaching outside -20..+50 °C draws power.
/// </summary>
[TestFixture]
[NonParallelizable]
public class InfrastructureTemperatureTests
{
    const string BaseMod = "Pulsar4x";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    static (Game game, Entity faction) Start(string? scenarioId)
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == BaseMod).Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenarioId);
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return (result!.Value.game, result.Value.faction);
    }

    static Entity Body(Game game, string name)
        => NameLookup.GetFirstEntityWithName(game.Systems.Single(s => s.ID == "system-sol"), name);

    static ComponentDesigner Prefab(Entity faction, string id)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return new ComponentDesigner(data.ComponentTemplates["infrastructure"], data, factionTechDB, id);
    }

    static (double Min, double Max, double Width) Track(ComponentDesigner designer)
    {
        var min = designer.ComponentDesignProperties["Min Temperature"];
        min.SetMin();
        min.SetMax();
        min.SetMaxRange();
        return (min.MinValue, min.MaxValue, min.MaxRangeValue);
    }

    static double Draw(ComponentDesigner designer, double minC, double maxC)
    {
        designer.ComponentDesignProperties["Min Temperature"].SetValueFromInput(minC, clampToTrack: false);
        designer.ComponentDesignProperties["Max Temperature"].SetValueFromInput(maxC, clampToTrack: false);
        return designer.ComponentDesignProperties["Power Draw"].Value;
    }

    [Test]
    public void DayOne_PrefabReachesVacuum_AndItsTemperatureWindowCoversLunaAndEarth()
    {
        var (game, faction) = Start(EarlyTech);
        double luna = TemperatureToleranceAtb.BodyTemperature(Body(game, "Luna"));
        double earth = TemperatureToleranceAtb.BodyTemperature(Body(game, "Earth"));
        TestContext.Progress.WriteLine($"Luna {luna:0.00} °C, Earth {earth:0.00} °C");
        Assert.That(luna, Is.InRange(-20.0, 20.0), "Luna is at Earth's blackbody temperature");

        var designer = Prefab(faction, "day-one");
        var minPressure = designer.ComponentDesignProperties["Min Pressure"];
        minPressure.SetMin();
        Assert.That(minPressure.MinValue, Is.EqualTo(0.0).Within(1e-9), "vacuum is on the prefab pressure track from the start");

        var (floor, ceiling, width) = Track(designer);
        Assert.That(floor, Is.EqualTo(-50).Within(1e-9));
        Assert.That(ceiling, Is.EqualTo(60).Within(1e-9));
        Assert.That(width, Is.EqualTo(70).Within(1e-9));
        Assert.That(floor, Is.LessThan(luna));
        Assert.That(ceiling, Is.GreaterThan(earth));
        Assert.That(width, Is.GreaterThan(earth - luna));

        // The default window covers both, and a vacuum design built on day 1 supports Luna on pressure and temperature.
        designer.ComponentDesignProperties["Min Pressure"].SetValueFromInput(0.0);
        designer.ComponentDesignProperties["Max Pressure"].SetValueFromInput(0.2);
        var design = designer.CreateDesign(faction);
        var window = design.GetAttribute<TemperatureToleranceAtb>();
        Assert.That(window.MinTemperature, Is.EqualTo(-20).Within(1e-9));
        Assert.That(window.MaxTemperature, Is.EqualTo(50).Within(1e-9));
        Assert.That(window.SupportsBodyTemperature(luna), Is.True);
        Assert.That(window.SupportsBodyTemperature(earth), Is.True);
        Assert.That(design.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0), Is.True);
        Assert.That(design.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(0).Within(1e-9), "the default window needs no heating or cooling");
    }

    [Test]
    public void TemperatureTechs_OpenTheTrack_AndWidenTheWindow()
    {
        var (_, faction) = Start(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        var before = Track(Prefab(faction, "before"));

        data.IncrementTechLevel("tech-life-sciences");
        foreach (var id in new[] { "tech-infra-temperature-range", "tech-infra-temperature-min-extension", "tech-infra-temperature-max-extension" })
        {
            Assert.That(data.IsResearchable(id), Is.True, id + " opens with Life Sciences");
            data.IncrementTechLevel(id);
        }
        var after = Track(Prefab(faction, "after"));

        Assert.That(after.Min, Is.EqualTo(-90).Within(1e-9), "a level of Cryogenic Habitat Engineering lowers the floor 40 °C");
        Assert.That(after.Max, Is.EqualTo(80).Within(1e-9), "a level of Heat-Shielded Habitat Engineering raises the ceiling 20 °C");
        Assert.That(after.Width, Is.EqualTo(110).Within(1e-9), "a level of Habitat Thermal Tolerance widens the window 40 °C");
        Assert.That(after.Min, Is.LessThan(before.Min));
        Assert.That(after.Max, Is.GreaterThan(before.Max));
        Assert.That(after.Width, Is.GreaterThan(before.Width));
    }

    [Test]
    public void AWiderOrHarsherWindow_DrawsMorePower()
    {
        var (_, faction) = Start(EarlyTech);
        var prefab = Prefab(faction, "power");
        double comfortable = Draw(prefab, -20, 50);
        double wider = Draw(prefab, -40, 70);
        double colder = Draw(prefab, -90, -20);
        double colderStill = Draw(prefab, -140, -70);
        double hotter = Draw(prefab, 40, 110);

        Assert.That(comfortable, Is.EqualTo(0).Within(1e-9));
        Assert.That(wider, Is.EqualTo(0.05 * (40 + 20 + 20)).Within(1e-9));
        Assert.That(colder, Is.EqualTo(0.05 * 70).Within(1e-9));
        Assert.That(colderStill, Is.GreaterThan(colder));
        Assert.That(hotter, Is.EqualTo(0.05 * 60).Within(1e-9));
        Assert.That(prefab.CreateDesign(faction).GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(hotter).Within(1e-9));
        Assert.That(colderStill, Is.LessThan(prefab.ComponentDesignProperties["Power Output"].Value),
            "the built-in 10 kW source covers a Ceres window");

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var site = new ComponentDesigner(data.ComponentTemplates["infrastructure-site"], data, factionFactionTechDB, "site-power");
        Assert.That(Draw(site, -20, 50), Is.EqualTo(0).Within(1e-9));
        Assert.That(Draw(site, -90, -20), Is.EqualTo(20 * colder).Within(1e-9), "a site supports 20 times a prefab and draws 20 times as much");
    }

    [Test]
    public void ABodyOutsideTheWindow_GetsNoSupport()
    {
        var (game, faction) = Start(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var luna = Body(game, "Luna");

        var hot = Prefab(faction, "hot-only");
        hot.ComponentDesignProperties["Min Pressure"].SetValueFromInput(0.0);
        hot.ComponentDesignProperties["Max Pressure"].SetValueFromInput(0.2);
        hot.ComponentDesignProperties["Min Gravity"].SetValueFromInput(1.4, clampToTrack: false);
        hot.ComponentDesignProperties["Max Gravity"].SetValueFromInput(1.8, clampToTrack: false);
        hot.ComponentDesignProperties["Min Temperature"].SetValueFromInput(30);
        hot.ComponentDesignProperties["Max Temperature"].SetValueFromInput(60);
        var hotDesign = hot.CreateDesign(faction);
        Assert.That(hotDesign.GetAttribute<TemperatureToleranceAtb>().SupportsBodyTemperature(TemperatureToleranceAtb.BodyTemperature(luna)), Is.False);

        var colony = ColonyFactory.CreateColony(faction, info.Species.First(), luna, 0);
        colony.AddComponent(hotDesign);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.GetPopulationSupportValue(luna), Is.EqualTo(0),
            "Luna is inside the gravity and pressure windows but too cold for this one");

        var fits = Prefab(faction, "luna-fit");
        fits.ComponentDesignProperties["Min Pressure"].SetValueFromInput(0.0);
        fits.ComponentDesignProperties["Max Pressure"].SetValueFromInput(0.2);
        fits.ComponentDesignProperties["Min Gravity"].SetValueFromInput(1.4, clampToTrack: false);
        fits.ComponentDesignProperties["Max Gravity"].SetValueFromInput(1.8, clampToTrack: false);
        colony.AddComponent(fits.CreateDesign(faction));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(colonyComponentInstancesDB.GetPopulationSupportValue(luna), Is.EqualTo(200));
    }

    [Test]
    public void DefaultStart_StockColoniesAreSupported_OnLunaMarsAndCeres()
    {
        var (game, _) = Start("Pulsar4x.Scenario.WarpTechStart");
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        foreach (var name in new[] { "Earth", "Luna", "Mars", "Ceres" })
        {
            var body = Body(game, name);
            var colonies = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
                .Where(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == body)
                .ToList();
            Assert.That(colonies, Is.Not.Empty, name);
            long support = colonies.Max(c => c.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                ? instances.GetPopulationSupportValue(body) : 0);
            Assert.That(support, Is.GreaterThan(0), $"the stock infrastructure on {name} at {TemperatureToleranceAtb.BodyTemperature(body):0.0} °C");
        }
    }
}
