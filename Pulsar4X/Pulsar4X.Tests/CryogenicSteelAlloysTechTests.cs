using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Cryogenic Steel Alloys (Industrial Base, 4 levels) sets the stainless steel fuel tank shell: minimum gauge 4.0, 3.8,
/// 3.6, 3.3, 3.0 mm and strength 900 MPa + 100 MPa a level. Level 0 is the day-1 tank.
/// </summary>
[TestFixture]
public class CryogenicSteelAlloysTechTests
{
    const string Tech = "tech-cryogenic-steel-alloys";
    const string Template = "fuel-tank";

    static (Entity faction, FactionDataStore data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(Template);
        data.Unlock(Tech);
        return (faction, data);
    }

    static ComponentDesign StainlessTank(Entity faction, FactionDataStore data, double volume)
    {
        string id = "steel-" + volume + "-level-" + data.Techs[Tech].Level;
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = Template,
            Properties = new()
            {
                new ComponentDesignBlueprint.Property { Key = "Shell Material", Value = new JValue("stainless-steel") },
                new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new JValue(volume) },
            },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    // The template's sphere: wall = Max(gauge, 0.3 MPa * r / (2 * strength / 2)), shell + 50 kg fittings.
    static long Expected(double volume, double strength, double gauge)
    {
        double r = Math.Pow(3 * (volume / (4 * Math.PI)), 1.0 / 3);
        double t = Math.Max(gauge, 0.3 * r / (2 * strength / 2));
        return (long)(1.333 * Math.PI * (Math.Pow(r + t, 3) - Math.Pow(r, 3)) * 8000 + 50); // all-in-3d phase B: the shell round the inner radius
    }

    [Test]
    public void TheTech_IsAConstructionTech_OpenedByIndustrialBase_WithFourLevels()
    {
        var (_, data) = Faction();
        var industrialBase = data.LockedTechs.TryGetValue("tech-industry-basics", out var locked) && locked != null
            ? locked : data.Techs["tech-industry-basics"];
        Assert.That(industrialBase.Unlocks[1], Does.Contain(Tech).And.Contain("tech-composite-materials"));
        var tech = data.Techs[Tech];
        Assert.That(tech.MaxLevel, Is.EqualTo(4));
        Assert.That(tech.Category, Is.EqualTo("tech-category-construction-production"));
        Assert.That(tech.ResearchCost, Is.EqualTo(1000));
    }

    [Test]
    public void EachLevel_SetsTheStainlessGaugeAndStrength()
    {
        var (faction, data) = Faction();
        double[] gauges = { 0.004, 0.0038, 0.0036, 0.0033, 0.003 };
        for (int level = 0; level <= 4; level++)
        {
            if (level > 0)
                data.IncrementTechLevel(Tech);
            var tank = StainlessTank(faction, data, 1000);
            Assert.That(tank.DisplayProperties["Minimum Gauge"], Is.EqualTo(gauges[level]), "level " + level);
            Assert.That(tank.DisplayProperties["Shell Strength"], Is.EqualTo(900 + 100 * level), "level " + level);
        }
    }

    // 1,000 m^3 (r 6.2 m) sits on the gauge at both levels; 100,000 m^3 (r 28.8 m) is held by the pressure.
    [TestCase(1000.0, 15531, false)]
    [TestCase(100000.0, 0, true)]
    public void Level4_MakesAStainlessTankLighter_ThanLevel0(double volume, long levelZeroMass, bool pressureLimited)
    {
        var (faction, data) = Faction();
        var level0 = StainlessTank(faction, data, volume);
        for (int i = 0; i < 4; i++)
            data.IncrementTechLevel(Tech);
        var level4 = StainlessTank(faction, data, volume);

        Assert.That(level0.MassPerUnit, Is.EqualTo(Expected(volume, 900, 0.004)).Within(1));
        Assert.That(level4.MassPerUnit, Is.EqualTo(Expected(volume, 1300, 0.003)).Within(1));
        if (levelZeroMass > 0)
            Assert.That(level0.MassPerUnit, Is.EqualTo(levelZeroMass), "the day-1 tank is unchanged by the tech");
        Assert.That(level4.MassPerUnit, Is.LessThan(level0.MassPerUnit));

        double r = Math.Pow(3 * (volume / (4 * Math.PI)), 1.0 / 3);
        double pressureWall0 = 0.3 * r / 900;
        double pressureWall4 = 0.3 * r / 1300;
        if (pressureLimited)
        {
            Assert.That(level0.DisplayProperties["Shell Thickness"], Is.EqualTo(pressureWall0).Within(1e-12));
            Assert.That(level4.DisplayProperties["Shell Thickness"], Is.EqualTo(pressureWall4).Within(1e-12));
            Assert.That(pressureWall4, Is.GreaterThan(0.003));
        }
        else
        {
            Assert.That(level0.DisplayProperties["Shell Thickness"], Is.EqualTo(0.004));
            Assert.That(level4.DisplayProperties["Shell Thickness"], Is.EqualTo(0.003));
            Assert.That(pressureWall0, Is.LessThan(0.003));
        }
    }
}
