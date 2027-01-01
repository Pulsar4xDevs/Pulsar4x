using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Research categories plan, as built: the tech count per category after the data pass, and the scientist roll
/// (proposal 7 with Jon's weighting): only categories with a static tech, plus Designs, each weighted by the square
/// root of its tech count, Designs at the mean weight of the others.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ResearchCategoryRollTests
{
    static Game NewGame()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
    }

    static readonly Dictionary<string, int> ExpectedCounts = new()
    {
        ["tech-category-power-propulsion"] = 31, // + the four Superluminal (Tier 2 warp) techs, 24 Dec 2026
        ["tech-category-power"] = 19, // + Fusion Power, 24 Dec 2026; Solar Cell Junctions and Down-Shift Converter, 1 Jan 2027
        ["tech-category-mining"] = 9,
        ["tech-category-sensors"] = 16, // + six detector techs and Coherent Processing (sensor phases, active sensors), 14 Dec 2026
        ["tech-category-construction-production"] = 29, // + Cryogenic Steel Alloys, 11 Dec 2026; + salvage, 19 Dec 2026; + the industry rework, 23 Dec 2026; + Casimir Lattices, 24 Dec 2026; + seven hull section techs, 26 Dec 2026; + Consumer Design and Luxury Craft, 30 Dec 2026
        ["tech-category-missiles-kinetic-weapons"] = 12, // + launcher drive techs, 13 Dec 2026; + ejectable magazines, 16 Dec 2026
        ["tech-category-biology-genetics"] = 15, // + the infrastructure thermal techs, 20 Dec 2026; + Diversified Farming, Food Processing and two medical techs, 30 Dec 2026
        ["tech-category-bureaucracy"] = 5,
        ["tech-category-defensive-systems"] = 3, // the war armours (steel, ceramic, composite), 27 Dec 2026
        ["tech-category-ground-combat"] = 12, // field medicine, field repair, battlefield optics, battlefield smoke and crew drill, 28 Dec 2026; + heavy ordnance, atmospheric flight, vectored lift, legged locomotion and flapping-wing flight; + powered exoskeletons and power armour, 29 Dec 2026
    };

    [Test]
    public void EveryStaticTech_IsInADefinedCategory_WithTheAsBuiltCounts()
    {
        var game = NewGame();
        var counts = game.StartingGameData.Techs.Values.GroupBy(t => t.Category).ToDictionary(g => g.Key, g => g.Count());
        Assert.That(counts.Keys, Is.SubsetOf(game.TechCategories.Keys), "no tech names an undefined category");
        Assert.That(counts, Is.EquivalentTo(ExpectedCounts), "Designs has no static tech; the energy weapons category stays empty");
        Assert.That(game.TechCategories["tech-category-power-propulsion"].Name, Is.EqualTo("Propulsion"));
        Assert.That(game.TechCategories["tech-category-power"].Name, Is.EqualTo("Power & Energy"));
        Assert.That(game.TechCategories["tech-category-mining"].Name, Is.EqualTo("Mining"));
        Assert.That(game.TechCategories["tech-category-bureaucracy"].Name, Is.EqualTo("Administration & Training"));
    }

    [Test]
    public void RollWeights_AreTheSquareRootOfTheTechCount_AndDesignsGetsTheMean()
    {
        var game = NewGame();
        var weights = CommanderFactory.TechCategoryRollWeights(game).ToDictionary(w => w.Id, w => w.Weight);
        Assert.That(weights.Keys, Is.EquivalentTo(ExpectedCounts.Keys.Append(CommanderFactory.DesignsTechCategory)));
        foreach (var (id, count) in ExpectedCounts)
            Assert.That(weights[id], Is.EqualTo(Math.Sqrt(count)).Within(1e-12), id);
        Assert.That(weights[CommanderFactory.DesignsTechCategory],
            Is.EqualTo(ExpectedCounts.Values.Average(c => Math.Sqrt(c))).Within(1e-12));
        foreach (var empty in new[] { "tech-category-energy-weapons" })
        {
            Assert.That(game.TechCategories.ContainsKey(empty), Is.True, empty + " stays defined");
            Assert.That(weights.ContainsKey(empty), Is.False, empty + " is not rolled");
        }
    }

    [Test]
    public void TheRoll_IsDeterministicForASeed_AndFollowsTheWeights()
    {
        var game = NewGame();
        var weights = CommanderFactory.TechCategoryRollWeights(game);
        double total = weights.Sum(w => w.Weight);

        var first = Enumerable.Range(0, 50).Select(_ => CommanderFactory.RandomTechCategory(game, new Random(42))).ToList();
        Assert.That(first.Distinct().Count(), Is.EqualTo(1), "the same seed gives the same pick");

        const int rolls = 40_000;
        var rng = new Random(7);
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < rolls; i++)
        {
            var id = CommanderFactory.RandomTechCategory(game, rng);
            seen[id] = seen.TryGetValue(id, out var n) ? n + 1 : 1;
        }
        Assert.That(seen.Keys, Is.SubsetOf(weights.Select(w => w.Id)));
        foreach (var (id, weight) in weights)
        {
            double share = seen.TryGetValue(id, out var n) ? (double)n / rolls : 0;
            Assert.That(share, Is.EqualTo(weight / total).Within(0.01), id);
        }
    }
}
