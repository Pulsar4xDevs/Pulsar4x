using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// What a solar panel makes of a star's light: the star's triangle times the panel's trapezium, integrated. The same in the
/// game, the designer's figures and its graph; and how the basemod panels grow with tech.
/// </summary>
[TestFixture]
public class SolarSpectrumTests
{
    static List<EMData> Light(double min, double peak, double max, double magnitude = 1000)
        => new() { new() { WaveForm = new EMWaveForm(min, peak, max), Magnitude = magnitude } };

    static double Absorbed(EnergySolarGenerationAtb panel, List<EMData> light) => EnergyGenHotloopProcessor.AbsorbedPower(panel, light);

    // 1,000 W/m² of light between 400 and 600 nm, peaked at 500, on 1 m² of a panel of 40 % at best and 20 % at worst.
    [TestCase(400, 1, 400)] // flat over all the light: 40 % of it
    [TestCase(200, 0, 1000 * (0.2 + 0.2 * 2 / 3.0))] // a triangle as wide as the light: ∫ of (1-x)(0.2 + 0.2(1-x)) twice, x from 0 to 1
    [TestCase(200, 0.5, 1000 * (0.2 + 0.2 * (1 - 1 / 12.0)))] // flat to half way, then falling: 1/12 of the best-over-worst is lost
    [TestCase(100, 1, 1000 * 0.4 * 0.75)] // the middle half of the band holds 3/4 of the light
    public void AbsorbedPower_IsTheIntegralOfLightTimesEfficiency(double bandwidth, double flatTop, double expected)
        => Assert.That(Absorbed(new EnergySolarGenerationAtb(500, bandwidth, 40, 20, 1, flatTop), Light(400, 500, 600)), Is.EqualTo(expected).Within(1e-9));

    [Test]
    public void AbsorbedPower_ScalesWithAreaAndFlux_AndAddsEmissions()
    {
        var one = new EnergySolarGenerationAtb(550, 300, 30, 15, 1);
        var ten = new EnergySolarGenerationAtb(550, 300, 30, 15, 10);
        double single = Absorbed(one, Light(200, 500, 1100));
        Assert.That(single, Is.GreaterThan(0));
        Assert.That(Absorbed(ten, Light(200, 500, 1100, 2000)), Is.EqualTo(20 * single).Within(1e-9 * single));
        var two = Light(200, 500, 1100);
        two.AddRange(Light(600, 700, 1000));
        Assert.That(Absorbed(one, two), Is.EqualTo(single + Absorbed(one, Light(600, 700, 1000))).Within(1e-9));
    }

    /// <summary>Against a plain sum over small steps, for lopsided light and every way the two can overlap.</summary>
    [Test]
    public void AbsorbedPower_MatchesAFineSum([Values(250, 450, 700, 1050)] double peak, [Values(100, 300, 1200)] double bandwidth, [Values(0, 0.5, 0.9)] double flatTop)
    {
        var panel = new EnergySolarGenerationAtb(peak, bandwidth, 60, 20, 1, flatTop);
        var light = Light(200, 500, 1100);
        double sum = 0;
        for (double nm = 200.005; nm < 1100; nm += 0.01)
            sum += light[0].Magnitude * SensorTools.SpectrumAt(light[0].WaveForm, nm) * panel.EfficiencyAt(nm) * 0.01;
        Assert.That(Absorbed(panel, light), Is.EqualTo(sum).Within(0.05));
    }

    [Test]
    public void DegenerateBands_GiveFiniteAnswers()
    {
        var panel = new EnergySolarGenerationAtb(500, 200, 40, 20, 1, 0.5);
        Assert.That(Absorbed(panel, Light(500, 500, 500)), Is.EqualTo(400).Within(1e-9), "all the light at the ideal wavelength");
        Assert.That(Absorbed(panel, Light(700, 700, 700)), Is.Zero, "all of it outside the band");
        Assert.That(Absorbed(panel, Light(700, 800, 900)), Is.Zero, "no overlap");
        Assert.That(Absorbed(new EnergySolarGenerationAtb(500, 0, 40, 20, 1), Light(400, 500, 600)), Is.Zero, "a panel with no band");
        // One-sided light, highest at its shortest or longest wavelength, all of it on the flat top.
        var flat = new EnergySolarGenerationAtb(500, 400, 40, 20, 1, 1);
        Assert.That(Absorbed(flat, Light(400, 400, 600)), Is.EqualTo(400).Within(1e-9));
        Assert.That(Absorbed(flat, Light(400, 600, 600)), Is.EqualTo(400).Within(1e-9));
    }

    [Test]
    public void ANarrowPanelOnTheStarsTail_MakesMuchLessThanOneAtItsPeak()
    {
        var light = Light(200, 500, 1100);
        double atPeak = Absorbed(new EnergySolarGenerationAtb(500, 100, 40, 20, 1), light);
        double onTail = Absorbed(new EnergySolarGenerationAtb(1050, 100, 40, 20, 1), light);
        Assert.That(onTail, Is.GreaterThan(0).And.LessThan(0.15 * atPeak));
        Assert.That(atPeak, Is.LessThan(0.25 * 400), "and even at the peak a narrow panel takes only its own slice of the light");
    }

    // ---- the game, the designer and its graph ----

    static (Game Game, Entity Star, FactionInfoDB Faction, FactionTechDB Techs, int FactionId) WarpStart()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345).Game;
        game.Settings.EnforceSingleThread = true;
        var faction = game.Factions.Values.First(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.ComponentDesigns.ContainsKey("default-design_solarpanel"));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return (game, SolarAt1AU.MainStar(game.Systems.Single(s => s.ID == "system-sol"))!, info, techs, faction.Id);
    }

    [Test]
    public void TheGame_TheDesigner_AndItsGraph_Agree()
    {
        var (_, star, info, _, factionId) = WarpStart();
        var design = info.ComponentDesigns["default-design_solarpanel"];
        var panel = design.GetAttribute<EnergySolarGenerationAtb>();
        if (!star.TryGetDataBlob<PositionDB>(out var at)) throw new KeyNotFoundException(nameof(PositionDB));
        double au = UniversalConstants.Units.MetersPerAu;

        double game = EnergyGenHotloopProcessor.SolarAt(star.Manager!, at.AbsolutePosition + new Vector3(au, 0, 0), new[] { panel });
        var solar = new SolarAt1AU();
        solar.Refresh((StarSystem)star.Manager!, info, factionId, new[] { (design, 1) }, force: true);
        Assert.That(solar.Output, Is.EqualTo(game).Within(1e-6 * game));

        var graph = solar.Spectrum(panel, null);
        Assert.That(graph.StarName, Is.EqualTo(solar.StarName));
        Assert.That(graph.Flux_Wm2, Is.EqualTo(1361).Within(30));
        Assert.That(graph.Absorbed_Wm2 * panel.Area_m2 / 1000, Is.EqualTo(game).Within(1e-6 * game));
        // The shaded area is the figure beside it.
        double shaded = 0;
        for (double nm = graph.Min_nm + 0.05; nm < graph.Max_nm; nm += 0.1)
            shaded += graph.AbsorbedAt(nm) * 0.1;
        Assert.That(shaded, Is.EqualTo(graph.Absorbed_Wm2).Within(1e-3 * shaded));
    }

    [Test]
    public void TheGraph_ShowsThePickedLight_OrTheSunWhenThereIsNoStar()
    {
        var panel = new EnergySolarGenerationAtb(550, 300, 30, 15, 100);
        var nowhere = new SolarAt1AU();
        Assert.That(nowhere.Spectrum(panel, null).StarName, Is.EqualTo("Sun-like G2"));
        var dwarf = SensorDesignPreview.Presets[1];
        Assert.That(nowhere.Spectrum(panel, dwarf).StarName, Is.EqualTo(dwarf.Name));
        Assert.That(nowhere.Spectrum(panel, dwarf).Absorbed_Wm2, Is.LessThan(nowhere.Spectrum(panel, null).Absorbed_Wm2), "a red dwarf shines past the band");
    }

    // ---- the basemod panels ----

    /// <summary>
    /// The stock designs make what they did when a panel took the whole flux: 15 % of the Sun's light for an array and 7.5 %
    /// for a farm or prefab at tech level 1 (Warp Tech), 8 % and 4 % at level 0 (Early Tech). Each later level makes more, and
    /// widens the flat top, 0.5 to 0.9.
    /// </summary>
    [Test]
    public void BasemodPanels_KeepTheirOutputInSol_AndGrowWithEveryTechLevel()
    {
        var (_, star, info, techs, _) = WarpStart();
        var levels = info.Data.Techs;

        EnergySolarGenerationAtb Panel(string template, double? peak = null, double? bandwidth = null)
        {
            var designer = new ComponentDesigner(info.Data.ComponentTemplates[template], info.Data, techs);
            if (peak != null) designer.ComponentDesignProperties["Ideal Absorption Wavelength"].SetValueFromInput(peak.Value);
            if (bandwidth != null) designer.ComponentDesignProperties["Bandwidth"].SetValueFromInput(bandwidth.Value);
            return SolarAt1AU.LivePanel(designer)!;
        }
        double Share(EnergySolarGenerationAtb panel)
        {
            var design = new ComponentDesign();
            design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
            double kW = SolarAt1AU.AtDistance(star, UniversalConstants.Units.MetersPerAu, new[] { (design, 1) });
            return kW * 1000 / panel.Area_m2 / 1361;
        }

        foreach (var (level, array, field) in new[] { (0, 0.08, 0.04), (1, 0.15, 0.075) })
        {
            levels["tech-panel-efficiency"].Level = levels["tech-panel-bandwidth"].Level = level;
            Assert.That(Share(Panel("solarArray", 479, 150)), Is.EqualTo(array).Within(0.05 * array), $"stock array, level {level}");
            foreach (var template in new[] { "solar-farm", "prefab-power", "local-construction" })
                Assert.That(Share(Panel(template)), Is.EqualTo(field).Within(0.05 * field), $"{template}, level {level}");
        }

        levels["tech-panel-bandwidth"].Level = 1;
        double last = 0;
        for (int level = 0; level <= 25; level++)
        {
            levels["tech-panel-efficiency"].Level = level;
            foreach (var template in new[] { "solarArray", "solar-farm", "prefab-power", "local-construction" })
            {
                var panel = Panel(template);
                Assert.That(panel.FlatTop, Is.EqualTo(0.5 + 0.016 * level).Within(1e-9), $"{template}, level {level}");
                Assert.That(panel.BestEfficiency, Is.LessThanOrEqualTo(100), $"{template}, level {level}");
            }
            double share = Share(Panel("solarArray"));
            Assert.That(share, Is.GreaterThan(last), $"level {level}");
            last = share;
        }
        Assert.That(Panel("solarArray").FlatTop, Is.EqualTo(0.9).Within(1e-9));
    }
}
