using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// What a solar panel makes of a star's light: photons sorted into layers by their cutoffs (docs/design/solar-panels.md). The
/// same in the game, the designer's figures and its graph; and how the basemod panels grow with tech.
/// </summary>
[TestFixture]
public class SolarSpectrumTests
{
    /// <summary>A panel of one layer, for tests that only need a working one.</summary>
    internal static EnergySolarGenerationAtb OneLayer(double cutoff_nm, double quality, double area_m2)
        => new(new SolarCellStack(new[] { new SolarLayer("test", cutoff_nm, quality) }), area_m2);

    static SolarCellStack Stack(params double[] cutoffs) => new(cutoffs.Select((c, i) => new SolarLayer("layer" + i, c, 1)));

    static List<EMData> Triangle(double min, double peak, double max, double magnitude = 1000)
        => new() { new() { WaveForm = new EMWaveForm(min, peak, max), Magnitude = magnitude } };

    static List<EMData> Star(double kelvin, double magnitude = 1000)
        => new() { new() { WaveForm = SensorTools.BlackbodyWaveform(kelvin), Magnitude = magnitude } };

    // ---- the physics ----

    /// <summary>Ideal layers (quality 1) under a red dwarf, a Sun-like and a blue star, from a separate model of Planck's light.</summary>
    [TestCase(new[] { 1150.0 }, 31, 44, 37)]
    [TestCase(new[] { 1275.0 }, 35, 44, 34)]
    [TestCase(new[] { 700.0, 1100, 2000 }, 60, 69, 57)]
    [TestCase(new[] { 1200.0, 1800, 2850 }, 68, 57, 40)]
    [TestCase(new[] { 825.0, 1625 }, 49, 60, 50)]
    public void IdealPanels_MakeTheReferenceEfficiencies(double[] cutoffs, double red, double sun, double blue)
    {
        var cells = Stack(cutoffs);
        Assert.That(cells.Efficiency(3200) * 100, Is.EqualTo(red).Within(1.5), "red dwarf, 3200 K");
        Assert.That(cells.Efficiency(5800) * 100, Is.EqualTo(sun).Within(1.5), "Sun-like, 5800 K");
        Assert.That(cells.Efficiency(10000) * 100, Is.EqualTo(blue).Within(1.5), "blue star, 10000 K");
    }

    /// <summary>Against a plain sum over small steps, for a star's light, lopsided light, and light cut off on one side.</summary>
    [Test]
    public void Power_MatchesAFineSum([Values(0, 1, 2, 3, 4)] int source, [Values] bool converter)
    {
        var light = source switch
        {
            0 => Star(5772), 1 => Star(3050), 2 => Triangle(200, 500, 1100), 3 => Triangle(400, 400, 1300), _ => Triangle(300, 900, 900),
        };
        var cells = new SolarCellStack(new[] { new SolarLayer("a", 800, 0.9), new SolarLayer("b", 1200, 0.5) }, converter);
        double sum = 0;
        for (double nm = 0.05; nm < 1200; nm += 0.1)
            sum += light[0].Magnitude * SolarCellStack.SpectrumAt(light[0].WaveForm, nm) * (cells.EfficiencyAt(0, nm) + cells.EfficiencyAt(1, nm)) * 0.1;
        Assert.That(cells.Power(light), Is.EqualTo(sum).Within(1e-3 * sum));
    }

    [Test]
    public void AStarsSpectrum_KeepsAllItsPower([Values(2500, 5772, 30000)] double kelvin)
    {
        var wave = SensorTools.StarWaveform(SpectralType.G, kelvin - 273.15);
        Assert.That(wave.Blackbody_K, Is.EqualTo(kelvin).Within(1e-6));
        double sum = 0, photons = 0, peak = 2.898e6 / kelvin;
        for (double nm = peak / 2000; nm < peak * 60; nm += peak / 1000)
        {
            sum += SolarCellStack.SpectrumAt(wave, nm) * peak / 1000;
            photons += SolarCellStack.SpectrumAt(wave, nm) * nm * peak / 1000;
        }
        Assert.That(sum, Is.EqualTo(1).Within(1e-3));
        Assert.That(SolarCellStack.PhotonsBelow(wave, peak * 60), Is.EqualTo(photons).Within(1e-3 * photons));
    }

    [Test]
    public void LightThatIsNoStars_KeepsItsShape()
    {
        var cells = Stack(700);
        Assert.That(cells.Power(Triangle(700, 700, 700)), Is.EqualTo(1000).Within(1e-9), "all the light at the cutoff");
        Assert.That(cells.Power(Triangle(350, 350, 350)), Is.EqualTo(500).Within(1e-9), "twice the energy the cell can use");
        Assert.That(cells.Power(Triangle(701, 701, 701)), Is.Zero, "past the cutoff");
        Assert.That(cells.Power(Triangle(800, 900, 1000)), Is.Zero);
        Assert.That(cells.Power(Triangle(400, 500, 600)), Is.EqualTo(1000 * 500 / 700.0).Within(1e-9));
    }

    [Test]
    public void Layers_SortThemselves_BlueOnTop()
    {
        var cells = Stack(2000, 700, 1100);
        Assert.That(cells.Layers.Select(l => l.Cutoff_nm), Is.EqualTo(new[] { 700, 1100, 2000 }));
        Assert.That(cells.Efficiency(5800), Is.EqualTo(Stack(700, 1100, 2000).Efficiency(5800)));
    }

    [Test]
    public void EachLayer_AddsThePowerOfItsOwnCurrent()
    {
        var light = Star(5800);
        foreach (var cutoffs in new[] { new[] { 700.0, 1100, 2000 }, new[] { 1200.0, 1800, 2850 }, new[] { 730.0, 855 } })
        {
            var cells = Stack(cutoffs);
            var currents = Enumerable.Range(0, cutoffs.Length).Select(i => cells.Current(i, light)).ToArray();
            Assert.That(cells.Power(light), Is.EqualTo(currents.Zip(cutoffs, (i, c) => i / c).Sum()).Within(1e-9));
            Assert.That(cells.Power(light), Is.GreaterThan(Stack(cutoffs[..^1]).Power(light)), "another layer adds power");
        }
    }

    /// <summary>Two lights that each feed one layer give the sum of what each gives alone.</summary>
    [Test]
    public void AllTheLightAtAPanel_IsTakenTogether()
    {
        var cells = Stack(700, 1400);
        var visible = Triangle(500, 550, 600);
        var infrared = Triangle(900, 1000, 1100);
        Assert.That(cells.Power(visible), Is.GreaterThan(0));
        Assert.That(cells.Power(infrared), Is.GreaterThan(0));
        Assert.That(cells.Power(visible.Concat(infrared).ToList()), Is.EqualTo(cells.Power(visible) + cells.Power(infrared)).Within(1e-9));
    }

    [Test]
    public void Power_ScalesWithAreaFluxAndQuality()
    {
        double one = EnergyGenHotloopProcessor.AbsorbedPower(OneLayer(1110, 0.3, 1), Star(5772));
        Assert.That(EnergyGenHotloopProcessor.AbsorbedPower(OneLayer(1110, 0.6, 10), Star(5772, 2000)), Is.EqualTo(40 * one).Within(1e-9 * one));
    }

    /// <summary>The converter never gives more energy than it takes, costs some of the light it cannot use, and pays under blue light.</summary>
    [Test]
    public void TheConverter_ConservesEnergy_AndPaysOnlyForBlueLight()
    {
        var without = new SolarCellStack(new[] { new SolarLayer("a", 1100, 1) });
        var with = new SolarCellStack(new[] { new SolarLayer("a", 1100, 1) }, converter: true);
        for (double nm = 1; nm <= 1100; nm++)
            Assert.That(with.EfficiencyAt(0, nm), Is.LessThan(1), $"{nm} nm");
        Assert.That(with.EfficiencyAt(0, 300), Is.GreaterThan(without.EfficiencyAt(0, 300)));
        Assert.That(with.EfficiencyAt(0, 800), Is.LessThan(without.EfficiencyAt(0, 800)));
        Assert.That(with.Efficiency(9600), Is.GreaterThan(1.1 * without.Efficiency(9600)));
        Assert.That(with.Efficiency(3050), Is.LessThan(without.Efficiency(3050)));
    }

    [Test]
    public void APanel_SurvivesASave()
    {
        var panel = new EnergySolarGenerationAtb(new SolarCellStack(new[] { new SolarLayer("b", 1100, 0.5), new SolarLayer("a", 700, 0.4) }, converter: true), 50);
        var loaded = JsonConvert.DeserializeObject<EnergySolarGenerationAtb>(JsonConvert.SerializeObject(panel))!;
        Assert.That(loaded.Area_m2, Is.EqualTo(50));
        Assert.That(loaded.Cells.Layers, Is.EqualTo(panel.Cells.Layers));
        Assert.That(loaded.Cells.Efficiency(5772), Is.EqualTo(panel.Cells.Efficiency(5772)).And.GreaterThan(0));
    }

    // ---- tuning ----

    static SolarCellBlueprint Alloy(string id, double min, double max) => new() { UniqueID = id, MinCutoff_nm = min, MaxCutoff_nm = max, Quality = 1 };

    /// <summary>Tuned alloys stay in their ranges and do as well as the best of a fine sweep.</summary>
    [Test]
    public void Tuning_StaysInRange_AndFindsTheBest([Values("red-dwarf", "sun-like", "blue-star", "all-rounder")] string target, [Values] bool converter)
    {
        var materials = new[] { Alloy("a", 540, 830), Alloy("b", 890, 1650) };
        var stars = SolarCellTuning.Stars(target, 0);
        var tuned = SolarCellTuning.Tune(materials, 1, converter, stars);
        Assert.That(tuned.Layers[0].Cutoff_nm, Is.InRange(540, 830));
        Assert.That(tuned.Layers[1].Cutoff_nm, Is.InRange(890, 1650));
        double best = 0;
        for (double a = 540; a <= 830; a += 5)
            for (double b = 890; b <= 1650; b += 10)
                best = Math.Max(best, stars.Average(new SolarCellStack(new[] { new SolarLayer("a", a, 1), new SolarLayer("b", b, 1) }, converter).Efficiency));
        Assert.That(stars.Average(tuned.Efficiency), Is.GreaterThanOrEqualTo(best - 1e-4));
    }

    [Test]
    public void ADesignTunedForAStar_KeepsItsCutoffsElsewhere_AndDoesBestThere()
    {
        var (_, _, info, techs, _) = WarpStart();
        info.Data.Unlock("solar-cell-ingaas");
        var designer = Designer(info, techs, "solarArray", "solar-cell-ingaas");
        designer.ComponentDesignProperties["Star Temperature"].SetValueFromInput(5000);
        designer.ComponentDesignProperties["Tuned For"].SetValueFromString("this-star");
        var cells = SolarAt1AU.LivePanel(designer)!.Cells;
        double tuned = cells.Layers[0].Cutoff_nm;
        foreach (double cutoff in new[] { tuned - 50, tuned + 50 })
            Assert.That(OneLayer(cutoff, cells.Layers[0].Quality, 1).Cells.Efficiency(5000), Is.LessThan(cells.Efficiency(5000)));
        designer.ComponentDesignProperties["Tuned For"].SetValueFromString("blue-star");
        Assert.That(SolarAt1AU.LivePanel(designer)!.Cells.Layers[0].Cutoff_nm, Is.LessThan(tuned));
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
    public void TheGame_TheDesigner_AndItsGraph_Agree([Values] bool converter)
    {
        var (_, star, info, _, factionId) = WarpStart();
        var panel = new EnergySolarGenerationAtb(new SolarCellStack(new[]
            { new SolarLayer("a", 680, 0.5), new SolarLayer("b", 1110, 0.6), new SolarLayer("c", 1850, 0.4) }, converter), 100);
        var design = new ComponentDesign();
        design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
        if (!star.TryGetDataBlob<PositionDB>(out var at)) throw new KeyNotFoundException(nameof(PositionDB));
        double au = UniversalConstants.Units.MetersPerAu;

        double game = EnergyGenHotloopProcessor.SolarAt(star.Manager!, at.AbsolutePosition + new Vector3(au, 0, 0), new[] { panel });
        Assert.That(EnergyGenHotloopProcessor.SolarAt(star.Manager!, at.AbsolutePosition + new Vector3(au, 0, 0), new[] { panel, panel, OneLayer(1, 1, 1), panel }),
            Is.EqualTo(3 * game).Within(1e-9 * game));
        var solar = new SolarAt1AU();
        solar.Refresh((StarSystem)star.Manager!, info, factionId, new[] { (design, 1) }, force: true);
        Assert.That(solar.Output, Is.EqualTo(game).Within(1e-6 * game));

        var graph = solar.Spectrum(panel, null);
        Assert.That(graph.StarName, Is.EqualTo(solar.StarName));
        Assert.That(graph.StarTemperature_K, Is.EqualTo(SensorDesignPreview.StarFor(Names.NameLookup.GetFirstEntityWithName((StarSystem)star.Manager!, "Earth"), factionId)!.Temperature_K).Within(1e-6));
        Assert.That(graph.Flux_Wm2, Is.EqualTo(1361).Within(30));
        Assert.That(graph.Absorbed_Wm2 * panel.Area_m2 / 1000, Is.EqualTo(game).Within(1e-6 * game));
        // The layers' powers, and the coloured areas, add up to it.
        Assert.That(graph.Power_Wm2.Sum(), Is.EqualTo(graph.Absorbed_Wm2).Within(1e-9 * graph.Absorbed_Wm2));
        for (int i = 0; i < 3; i++)
        {
            double area = 0;
            for (double nm = 0.05; nm < graph.Max_nm; nm += 0.1)
                area += graph.PowerAt(i, nm) * 0.1;
            Assert.That(area, Is.EqualTo(graph.Power_Wm2[i]).Within(1e-3 * area), $"layer {i}");
        }
    }

    [Test]
    public void TheGraph_ShowsThePickedLight_OrTheSunWhenThereIsNoStar()
    {
        var panel = OneLayer(730, 0.2, 100);
        var nowhere = new SolarAt1AU();
        Assert.That(nowhere.Spectrum(panel, null).StarName, Is.EqualTo("Sun-like G2"));
        var dwarf = SensorDesignPreview.Presets[1];
        Assert.That(nowhere.Spectrum(panel, dwarf).StarName, Is.EqualTo(dwarf.Name));
        Assert.That(nowhere.Spectrum(panel, dwarf).StarTemperature_K, Is.EqualTo(3050).Within(1e-6));
        Assert.That(nowhere.Spectrum(panel, dwarf).Absorbed_Wm2, Is.LessThan(nowhere.Spectrum(panel, null).Absorbed_Wm2), "a red dwarf shines past the cutoff");
    }

    // ---- the basemod panels ----

    static readonly string[] CellTemplates = { "solarArray", "solar-farm" };
    static readonly string[] PrefabTemplates = { "prefab-power", "local-construction", "infrastructure" };

    static ComponentDesigner Designer(FactionInfoDB info, FactionTechDB techs, string template, params string[] layers)
    {
        var designer = new ComponentDesigner(info.Data.ComponentTemplates[template], info.Data, techs);
        for (int i = 0; i < layers.Length; i++)
            designer.ComponentDesignProperties[SolarPanelInputs.LayerName(i + 1)].SetValueFromString(layers[i]);
        return designer;
    }

    static EnergySolarGenerationAtb Panel(FactionInfoDB info, FactionTechDB techs, string template, params string[] layers)
        => SolarAt1AU.LivePanel(Designer(info, techs, template, layers))!;

    static void Research(FactionInfoDB info, string tech, int level)
    {
        while (info.Data.Techs[tech].Level < level)
            info.Data.IncrementTechLevel(tech);
    }

    /// <summary>The share of the star's light 1 AU away that the panel turns into power.</summary>
    static double Share(Entity star, EnergySolarGenerationAtb panel)
    {
        var design = new ComponentDesign();
        design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
        double kW = SolarAt1AU.AtDistance(star, UniversalConstants.Units.MetersPerAu, new[] { (design, 1) });
        return kW * 1000 / panel.Area_m2 / 1361;
    }

    /// <summary>
    /// The stock designs, all with the template's own cells, make what they did before cells had materials: 15 % of the Sun's
    /// light for an array and 7.5 % for a farm or prefab at tech level 1 (Warp Tech), 8 % and 4 % at level 0 (Early Tech).
    /// Each later level makes more, and adds less than the one before.
    /// </summary>
    [Test]
    public void BasemodPanels_KeepTheirOutputInSol_AndGrowWithEveryTechLevel()
    {
        var (_, star, info, techs, _) = WarpStart();
        var efficiency = info.Data.Techs["tech-panel-efficiency"];

        Assert.That(Share(star, info.ComponentDesigns["default-design_solarpanel"].GetAttribute<EnergySolarGenerationAtb>()), Is.EqualTo(0.15).Within(0.05 * 0.15));
        foreach (var (level, array, field) in new[] { (0, 0.08, 0.04), (1, 0.15, 0.075) })
        {
            efficiency.Level = level;
            foreach (var template in CellTemplates.Concat(PrefabTemplates))
            {
                double expected = template == "solarArray" ? array : field;
                Assert.That(Share(star, Panel(info, techs, template)), Is.EqualTo(expected).Within(0.05 * expected), $"{template}, level {level}");
            }
        }

        double last = 0, lastGain = double.PositiveInfinity;
        for (int level = 0; level <= efficiency.MaxLevel; level++)
        {
            efficiency.Level = level;
            double share = Panel(info, techs, "solarArray").Cells.Efficiency(5772);
            Assert.That(share - last, Is.GreaterThan(0).And.LessThan(lastGain), $"level {level} adds something, and less than the one before");
            lastGain = share - last;
            last = share;
        }
    }

    /// <summary>Nothing caps the efficiency, so this is the formulas' own doing: the tech nears 95 %, and physics takes much of the rest.</summary>
    [Test]
    public void NoPanel_ReachesFullEfficiency_AtAnyTechLevel()
    {
        var (_, _, info, techs, _) = WarpStart();
        var efficiency = info.Data.Techs["tech-panel-efficiency"];
        Research(info, "tech-solar-materials", 7);
        Research(info, "tech-solar-junctions", 3);
        Assert.That(info.Data.SolarCells.Values.Select(c => c.Quality), Has.All.InRange(0.01, 0.99));

        for (int level = 0; level <= efficiency.MaxLevel; level++)
        {
            efficiency.Level = level;
            Assert.That(efficiency.TechDataFormula(), Is.InRange(0.01, 0.95), $"the tech's own figure, level {level}");
        }
        foreach (double kelvin in new[] { 2000, 3050, 5772, 9600, 40000 })
        {
            var designer = Designer(info, techs, "solarArray", "solar-cell-perovskite", "solar-cell-gaas", "solar-cell-ingaas", "solar-cell-ingaassb");
            designer.ComponentDesignProperties["Star Temperature"].SetValueFromInput(kelvin);
            designer.ComponentDesignProperties["Tuned For"].SetValueFromString("this-star");
            Assert.That(SolarAt1AU.LivePanel(designer)!.Cells.Efficiency(kelvin), Is.InRange(0.01, 0.75), $"{kelvin} K");
        }
    }

    /// <summary>A farm is as good as an array of the same cells: its thin film is what makes it cheap and poor.</summary>
    [Test]
    public void FarmsAndPrefabs_StartWithThinFilm_AndNoOtherLoss()
    {
        var (_, _, info, techs, _) = WarpStart();
        var farm = Panel(info, techs, "solar-farm");
        Assert.That(farm.Cells.Layers.Single().Material, Is.EqualTo("solar-cell-amorphous-silicon"));
        Assert.That(farm.Cells.Layers, Is.EqualTo(Panel(info, techs, "solarArray", "solar-cell-amorphous-silicon").Cells.Layers));
        Assert.That(Panel(info, techs, "solar-farm", "solar-cell-crystalline-silicon").Cells.Layers, Is.EqualTo(Panel(info, techs, "solarArray").Cells.Layers));
        foreach (var template in PrefabTemplates)
            Assert.That(Panel(info, techs, template).Cells.Layers, Is.EqualTo(farm.Cells.Layers), template);
    }

    /// <summary>Prefabs take only amorphous silicon and cadmium telluride. Cadmium telluride alone does better than with amorphous silicon on top, which would take that light at a lower quality.</summary>
    [Test]
    public void Prefabs_ImproveWithMaterialsAndLayers()
    {
        var (_, _, info, techs, _) = WarpStart();
        double Average() => new[] { 3050.0, 5772, 9600 }.Average(Panel(info, techs, "prefab-power").Cells.Efficiency);
        double start = Average(), last = start;
        for (int level = 1; level <= 7; level++)
        {
            Research(info, "tech-solar-materials", level);
            if (level <= 3)
                Research(info, "tech-solar-junctions", level);
            var cells = Panel(info, techs, "prefab-power").Cells;
            Assert.That(cells.Layers, Has.Count.LessThanOrEqualTo(Math.Min(level, 3) + 1));
            Assert.That(cells.Layers.Select(l => l.Material), Is.EqualTo(level == 1
                    ? new[] { "solar-cell-amorphous-silicon" }
                    : new[] { "solar-cell-cdte" }), $"materials {level}");
            Assert.That(Average(), Is.GreaterThanOrEqualTo(last - 1e-9), $"materials {level}");
            last = Average();
        }
        Assert.That(last, Is.GreaterThan(start));
        foreach (var template in PrefabTemplates)
            Assert.That(Panel(info, techs, template).Cells.Layers, Is.EqualTo(Panel(info, techs, "solarArray", "solar-cell-cdte").Cells.Layers), template);
    }

    /// <summary>A prefab with several layers adds the power of each layer's own current, and leaves out what is not a prefab film.</summary>
    [Test]
    public void PrefabLayers_AddTheirOwnPower()
    {
        SolarCellBlueprint Film(string id, double cutoff, bool film = true) => new() { UniqueID = id, MinCutoff_nm = cutoff, MaxCutoff_nm = cutoff, Quality = 0.8, ThinFilm = film };
        var prefab = SolarCellTuning.ForPrefab(new[] { Film("a", 700), Film("b", 1100), Film("c", 2000, false) }, 4, 1);
        Assert.That(prefab.Layers.Select(l => l.Material), Is.EqualTo(new[] { "a", "b" }));
        var light = Star(5772);
        Assert.That(prefab.Power(light), Is.EqualTo(prefab.Current(0, light) / 700 + prefab.Current(1, light) / 1100).Within(1e-9));
    }

    // ---- research ----

    [Test]
    public void Materials_AndLayers_ComeWithResearch()
    {
        var (_, _, info, techs, _) = WarpStart();
        Assert.That(info.Data.SolarCells.Values.Select(c => c.UniqueID), Is.EquivalentTo(new[] { "solar-cell-amorphous-silicon", "solar-cell-crystalline-silicon", "solar-cell-germanium" }), "the Warp Tech start has materials 1");
        Assert.That(SolarPanelInputs.Problem(Designer(info, techs, "solarArray")), Is.Null);
        var telluride = Designer(info, techs, "solarArray", "solar-cell-cdte");
        Assert.That(SolarPanelInputs.Problem(telluride), Does.Contain("Cadmium telluride"));
        var two = Designer(info, techs, "solarArray", "solar-cell-crystalline-silicon", "solar-cell-amorphous-silicon");
        Assert.That(SolarPanelInputs.Problem(two), Does.Contain("2 layers"));
        var converted = Designer(info, techs, "solar-farm");
        converted.ComponentDesignProperties["Down-Shift Converter"].SetValueFromInput(1);
        Assert.That(SolarPanelInputs.Problem(converted), Does.Contain("converter"));
        Assert.That(SolarCellChoices.LayersAllowed(two), Is.EqualTo(1));

        Research(info, "tech-solar-materials", 2);
        Assert.That(SolarPanelInputs.Problem(telluride), Is.Null);
        Research(info, "tech-solar-junctions", 1);
        Assert.That(SolarPanelInputs.Problem(two), Is.Null);
        Assert.That(SolarPanelInputs.Problem(Designer(info, techs, "solarArray", "solar-cell-germanium", "solar-cell-germanium")), Does.Contain("already"));
        Assert.That(SolarPanelInputs.Problem(Designer(info, techs, "solarArray", "none")), Is.Not.Null);
        Research(info, "tech-solar-materials", 7);
        Assert.That(info.Data.LockedSolarCells, Is.Empty);
        Research(info, "tech-solar-converter", 1);
        Assert.That(SolarPanelInputs.Problem(converted), Is.Null);
    }

    [Test]
    public void TheDropdowns_ShowWhatCanBePicked()
    {
        var (_, _, info, techs, _) = WarpStart();
        var data = info.Data;
        var designer = Designer(info, techs, "solarArray");
        Assert.That(SolarCellChoices.Options(designer, data, 1), Is.EquivalentTo(new[] { "Amorphous silicon", "Crystalline silicon", "Germanium" }));
        Assert.That(SolarCellChoices.Options(designer, data, 2), Is.EqualTo(new[] { "None", "Amorphous silicon", "Germanium" }), "without the one in layer 1");
        Assert.That(Enumerable.Range(1, 4).Select(l => SolarCellChoices.IsShown(designer, data, l)), Is.EqualTo(new[] { true, true, false, false }));

        Research(info, "tech-solar-materials", 4);
        Research(info, "tech-solar-junctions", 2);
        Assert.That(SolarCellChoices.IsShown(designer, data, 3), Is.False, "nothing in layer 2 yet");
        designer = Designer(info, techs, "solarArray", "solar-cell-crystalline-silicon", "solar-cell-ingap");
        Assert.That(SolarCellChoices.IsShown(designer, data, 3), Is.True);
        Assert.That(SolarCellChoices.Options(designer, data, 3), Does.Not.Contain("Indium gallium phosphide").And.Not.Contain("Perovskite"));
        designer = Designer(info, techs, "solarArray", "solar-cell-crystalline-silicon", "solar-cell-ingap", "solar-cell-germanium");
        Assert.That(SolarCellChoices.IsShown(designer, data, 4), Is.False, "three layers is all Junctions 2 allows");
    }

    /// <summary>A catalog design, as an NPC or a start builds it, is held to the same rules as a player's.</summary>
    [Test]
    public void ACatalogDesign_WithCellsTheFactionLacks_IsRefused()
    {
        var (game, _, info, _, factionId) = WarpStart();
        var faction = game.Factions[factionId];
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "test-telluride-array", Name = "Telluride", TemplateId = "solarArray",
            Properties = new() { new() { Key = "Layer 1 Material", Value = "Cadmium telluride" } },
        };
        Assert.That(() => ComponentDesignFromJson.Create(faction, info.Data, blueprint), Throws.InvalidOperationException.With.Message.Contain("Cadmium telluride"));
        Research(info, "tech-solar-materials", 2);
        var design = ComponentDesignFromJson.Create(faction, info.Data, blueprint);
        Assert.That(design.GetAttribute<EnergySolarGenerationAtb>().Cells.Layers.Single().Cutoff_nm, Is.EqualTo(855));
    }

    /// <summary>More layers and the converter each weigh and cost more, and pay in what they bring.</summary>
    [Test]
    public void EveryExtra_CostsMore()
    {
        var (_, _, info, techs, _) = WarpStart();
        Research(info, "tech-solar-materials", 3);
        Research(info, "tech-solar-junctions", 1);
        Research(info, "tech-solar-converter", 1);
        var one = Designer(info, techs, "solarArray");
        one.ComponentDesignProperties["Area"].SetValueFromInput(1000);
        var two = Designer(info, techs, "solarArray", "solar-cell-crystalline-silicon", "solar-cell-cdte");
        two.ComponentDesignProperties["Area"].SetValueFromInput(1000);
        var converted = Designer(info, techs, "solarArray");
        converted.ComponentDesignProperties["Area"].SetValueFromInput(1000);
        converted.ComponentDesignProperties["Down-Shift Converter"].SetValueFromInput(1);
        foreach (var (more, less) in new[] { (two, one), (converted, one) })
        {
            Assert.That(more.MassValue, Is.GreaterThan(less.MassValue));
            Assert.That(more.CreditCostValue, Is.GreaterThan(less.CreditCostValue));
            Assert.That(more.IndustryPointCostsValue, Is.GreaterThan(less.IndustryPointCostsValue));
        }
        Assert.That(two.ResourceCostValues.Keys, Does.Contain("rare-earth-elements").And.Contain("copper"));
        Assert.That(one.ResourceCostValues.Keys, Does.Not.Contain("rare-earth-elements"));
        Assert.That(two.ResourceCostValues["power-harness"], Is.EqualTo(one.ResourceCostValues["power-harness"]), "no extra cost for the wires between layers");
        Assert.That(SolarAt1AU.LivePanel(two)!.Cells.Efficiency(5772), Is.GreaterThan(SolarAt1AU.LivePanel(one)!.Cells.Efficiency(5772)));
        Assert.That(SolarAt1AU.LivePanel(converted)!.Cells.Efficiency(9600), Is.GreaterThan(SolarAt1AU.LivePanel(one)!.Cells.Efficiency(9600)));
    }

    /// <summary>The converter adds 10 % to the uncoated panel's credits and build points and 5 % to its mass. Rare earths are 20 % of that added mass.</summary>
    [Test]
    public void TheConverter_AddsAShareOfTheUncoatedPanel([Values("solarArray", "solar-farm")] string template, [Values(1, 2)] int layers)
    {
        var (_, _, info, techs, _) = WarpStart();
        Research(info, "tech-solar-materials", 3);
        Research(info, "tech-solar-junctions", 1);
        Research(info, "tech-solar-converter", 1);
        var materials = new[] { "solar-cell-crystalline-silicon", "solar-cell-cdte" }.Take(layers).ToArray();
        var plain = Designer(info, techs, template, materials);
        var coated = Designer(info, techs, template, materials);
        foreach (var d in new[] { plain, coated })
            d.ComponentDesignProperties["Area"].SetValueFromInput(template == "solarArray" ? 10000 : 100000);
        coated.ComponentDesignProperties["Down-Shift Converter"].SetValueFromInput(1);

        Assert.That((double)coated.MassValue, Is.EqualTo(plain.MassValue * 1.05).Within(1));
        Assert.That((double)coated.CreditCostValue, Is.EqualTo(plain.CreditCostValue * 1.10).Within(2));
        Assert.That((double)coated.IndustryPointCostsValue, Is.EqualTo(plain.IndustryPointCostsValue * 1.10).Within(Math.Max(2, plain.IndustryPointCostsValue * 0.001)));
        double added = (double)coated.MassValue - plain.MassValue;
        double RareEarths(ComponentDesigner d) => d.ResourceCostValues.TryGetValue("rare-earth-elements", out var v) ? v : 0;
        double expected = PlainRareEarths(info, plain) + 0.20 * plain.MassValue * 0.05;
        Assert.That(RareEarths(coated), Is.EqualTo(Math.Floor(expected + 1e-6)).Within(1));
        Assert.That(RareEarths(coated) - RareEarths(plain), Is.GreaterThan(0).And.LessThanOrEqualTo(added));
    }

    static double PlainRareEarths(FactionInfoDB info, ComponentDesigner designer)
        => SolarAt1AU.LivePanel(designer)!.Cells.Layers.Sum(l =>
            info.Data.SolarCell(l.Material).Resources_kgPerM2.TryGetValue("rare-earth-elements", out var kg) ? kg : 0)
           * designer.ComponentDesignProperties["Area"].Value;

    /// <summary>From the lightest high-tech panels to the heaviest, a coating never takes more rare earths than the mass it adds.</summary>
    [TestCase("solarArray", 500, 0)]
    [TestCase("solarArray", 100, 0)]
    [TestCase("solarArray", 100, 10)]
    [TestCase("solarArray", 10000, 10)]
    [TestCase("solar-farm", 1000, 10)]
    [TestCase("solar-farm", 10000000, 10)]
    [TestCase("solar-farm", 10000000, 0)]
    public void TheConvertersRareEarths_FitWithinItsAddedMass(string template, int area, int density)
    {
        var (_, _, info, techs, _) = WarpStart();
        Research(info, "tech-solar-materials", 7);
        Research(info, "tech-solar-converter", 1);
        info.Data.Techs["tech-panel-density"].Level = density;
        string material = template == "solarArray" ? "solar-cell-crystalline-silicon" : "solar-cell-amorphous-silicon";
        var plain = Designer(info, techs, template, material);
        var coated = Designer(info, techs, template, material);
        foreach (var d in new[] { plain, coated })
            d.ComponentDesignProperties["Area"].SetValueFromInput(area);
        coated.ComponentDesignProperties["Down-Shift Converter"].SetValueFromInput(1);

        double Rare(ComponentDesigner d)
        {
            d.ResourceCostFormulas["rare-earth-elements"].Evaluate();
            return d.ResourceCostFormulas["rare-earth-elements"].DResult;
        }
        double added = plain.MassValue * 0.05;
        double rare = Rare(coated) - Rare(plain);
        Assert.That(rare, Is.EqualTo(0.20 * added).Within(Math.Max(1e-6, added * 1e-5)));
        Assert.That(rare, Is.GreaterThan(0).And.LessThanOrEqualTo(added));
        double whole = coated.ResourceCostValues.TryGetValue("rare-earth-elements", out var v) ? v : 0;
        double wholePlain = plain.ResourceCostValues.TryGetValue("rare-earth-elements", out var w) ? w : 0;
        Assert.That(whole - wholePlain, Is.InRange(0, added + 1e-6));
        Assert.That((double)coated.MassValue, Is.EqualTo(plain.MassValue * 1.05).Within(Math.Max(1, added * 0.001)));
        Assert.That((double)coated.CreditCostValue, Is.EqualTo(plain.CreditCostValue * 1.10).Within(Math.Max(1, plain.CreditCostValue * 0.001)));
        Assert.That((double)coated.IndustryPointCostsValue, Is.EqualTo(plain.IndustryPointCostsValue * 1.10).Within(Math.Max(1, plain.IndustryPointCostsValue * 0.001)));
        TestContext.WriteLine($"COATING {template} area={area} density={density}: mass {plain.MassValue} -> {coated.MassValue}; added {added}; "
            + $"rare earths {Rare(plain)} -> {Rare(coated)} (added {rare}); whole units {wholePlain} -> {whole}; "
            + $"credits {plain.CreditCostValue} -> {coated.CreditCostValue}; build {plain.IndustryPointCostsValue} -> {coated.IndustryPointCostsValue}");
    }

    /// <summary>
    /// Intended: prefabs are the simple, cheap option. From cadmium telluride on they are one layer of it; further materials and
    /// junctions help only custom panels, and only Solar Panel Efficiency raises prefabs.
    /// </summary>
    [Test]
    public void PrefabsAfterCadmiumTelluride_GainOnlyFromEfficiency()
    {
        var (_, _, info, techs, _) = WarpStart();
        Research(info, "tech-solar-materials", 2);
        double[] stars = { 3050, 5772, 9600 };
        var baseline = PrefabTemplates.ToDictionary(t => t, t => Panel(info, techs, t));
        void CheckUnchanged(string why)
        {
            foreach (var template in PrefabTemplates)
            {
                var cells = Panel(info, techs, template).Cells;
                Assert.That(cells.Layers.Select(l => l.Material), Is.EqualTo(new[] { "solar-cell-cdte" }), $"{template}: {why}");
                foreach (double star in stars)
                    Assert.That(cells.Efficiency(star), Is.EqualTo(baseline[template].Cells.Efficiency(star)).Within(1e-9), $"{template}: {why}, {star} K");
            }
        }

        CheckUnchanged("cadmium telluride");
        for (int level = 1; level <= 3; level++)
        {
            Research(info, "tech-solar-junctions", level);
            CheckUnchanged($"junctions {level}");
        }
        for (int level = 3; level <= 7; level++)
        {
            Research(info, "tech-solar-materials", level);
            CheckUnchanged($"materials {level}");
        }

        var efficiency = info.Data.Techs["tech-panel-efficiency"];
        efficiency.Level += 1;
        foreach (var template in PrefabTemplates)
        {
            var cells = Panel(info, techs, template).Cells;
            Assert.That(cells.Layers.Select(l => l.Material), Is.EqualTo(new[] { "solar-cell-cdte" }), template);
            foreach (double star in stars)
                Assert.That(cells.Efficiency(star), Is.GreaterThan(baseline[template].Cells.Efficiency(star)), $"{template}: efficiency, {star} K");
        }
    }

    /// <summary>A panel has no wiring choice left: every layer adds its own power, for the player and NPCs alike.</summary>
    [Test]
    public void TheDesigner_HasNoWiringChoice([Values("solarArray", "solar-farm")] string template)
    {
        var (_, _, info, techs, _) = WarpStart();
        var designer = Designer(info, techs, template);
        Assert.That(designer.ComponentDesignProperties.Keys, Does.Not.Contain("Wiring").And.Not.Contain("Extra Wires"));
        Assert.That(SolarCellsView.Properties, Does.Not.Contain("Wiring"));
    }

    /// <summary>Every material in the mod data can be picked for every layer.</summary>
    [Test]
    public void TheTemplates_ListEveryMaterial()
    {
        var (game, _, info, _, _) = WarpStart();
        foreach (var template in CellTemplates)
            for (int layer = 1; layer <= SolarPanelInputs.MaxLayers; layer++)
            {
                var options = info.Data.ComponentTemplates[template].Properties.Single(p => p.Name == SolarPanelInputs.LayerName(layer)).DataDict!;
                Assert.That(options.Where(o => o.Value != "'none'").Select(o => (o.Key, o.Value)),
                    Is.EquivalentTo(game.StartingGameData.SolarCells.Values.Select(c => (c.Name, $"'{c.UniqueID}'"))), $"{template}, layer {layer}");
            }
    }
}
