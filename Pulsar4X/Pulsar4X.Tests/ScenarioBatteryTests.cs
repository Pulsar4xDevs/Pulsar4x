using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Every scenario colony starts with a modest grid battery bank (about 2-6 h of its day-1
/// demand), charged like its fuel runway, in both the warp-tech and the early-tech start.
/// </summary>
[TestFixture]
public class ScenarioBatteryTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    static Game Start(string? scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(paths, "United Earth Corp", "UEC", catalog.Species.First().Id, catalog.Colonies.First().Id,
            systems.First().Id, systems.First().StartingBodies.First().Id, systems.Select(s => s.Id).ToList(), 10, 12345678, 100_000_000, true, "", "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return result!.Value.game;
    }

    static List<Entity> Colonies(Game game) =>
        game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>()).ToList();

    static string Name(Entity colony) => (colony.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;

    static readonly HashSet<string> EarthColonies = new() { "Earth HQ", "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" };

    // Multi-faction phase 0: the three Earth blocs sit beside the company in both starts.
    [TestCase(WarpTechStart, new[] { "Earth HQ", "Mars HQ", "Luna Concord", "Ceres Depot", "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })]
    // Luna Concord returned to Early Tech in c5c0a5d9c; it is the only outpost there.
    [TestCase(EarlyTech, new[] { "Earth HQ", "Luna Concord", "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })]   // early company + early blocs + Luna Concord
    [TestCase(null, new[] { "Earth HQ", "Luna Concord", "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })]        // the default start is Early Tech (2026-11-15)
    public void EveryScenarioColony_StartsWithAFullBank_OfTwoToSixHours(string? scenario, string[] expected)
    {
        var colonies = Colonies(Start(scenario));
        Assert.That(colonies.Select(Name), Is.EquivalentTo(expected));
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
            string name = Name(colony);
            Assert.That(power.StoreMax_kJ, Is.GreaterThan(0), name);
            Assert.That(power.Stored_kJ, Is.EqualTo(power.StoreMax_kJ), name + " starts full");
            Assert.That(power.MaxCharge_kW, Is.GreaterThan(0), name);
            Assert.That(power.MaxDischarge_kW, Is.GreaterThan(0), name);
            Assert.That(power.Demand_kW, Is.GreaterThan(0), name);
            double hours = power.StoreMax_kJ / 3600 / power.Demand_kW;
            // Crew plan phase 4 cut garden-world life support to 0.01 kW a head, so most Earth colonies
            // get up to 16 h: the 1M-person blocs (~11 MW on 900 t, ~11.5 h). Early-tech Earth HQ's 800 t
            // bank (110 MWh) is kept: it is ~33 h of the ~3.4 MW day-1 demand on the 7 MW plant and
            // ~8 days of the 0.57 MW shortfall when the lab and refinery work together (power balance, 5 Dec 2026). Warp-tech Earth HQ stays on 350 t (~13 h). Sealed outposts keep 2-6 h.
            // Luna's colony cost is 2 since moons take their planet's sun distance for base temperature (acaf84bab), not
            // the capped 3, so its sealed life support draws less and its 600 t bank lasts ~6.9 h: up to 8 h there.
            double maxHours = name == "Earth HQ" ? 48.0 : EarthColonies.Contains(name) ? 16.0 : name == "Luna Concord" ? 8.0 : 6.0;
            Assert.That(hours, Is.InRange(2.0, maxHours), name + $" bank covers 2-{maxHours} h of its demand");
        }
    }

    [TestCase(null)]
    [TestCase(EarlyTech)]
    public void FirstDay_TheFullBankTakesNoCharge_AndEveryTierIsServed(string? scenario)
    {
        foreach (var colony in Colonies(Start(scenario)))
        {
            if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
            ColonyPowerProcessor.RunDay(colony);
            string name = Name(colony);
            // A full bank burns no extra fuel to fill itself. A colony with solar farms (Early Tech's Earth HQ) draws its
            // bank down in the night and takes some spare solar back by day.
            if (power.SolarPeak_kW <= 0)
                Assert.That(power.BatteryCharge_kW, Is.EqualTo(0), name);
            else
                Assert.That(power.BatteryCharge_kW, Is.LessThanOrEqualTo(System.Math.Max(0, power.SolarPeak_kW * power.GridEfficiency - power.Demand_kW) * power.SunlitShare + 1e-6),
                    name + ": only spare solar charges the bank");
            // Since 28 Dec 2026 the bank covers the demand before fuel plants run, and fuel never recharges it.
            // A colony without solar farms draws its full bank down on day 1; one with spare solar keeps it up.
            if (power.SolarPeak_kW <= 0)
                Assert.That(power.BatteryDischarge_kW, Is.GreaterThan(0), name + ": the bank covers the demand before the fuel plants");
            else
                Assert.That(power.Stored_kJ, Is.GreaterThan(0), name);
            Assert.That(power.Stored_kJ, Is.LessThanOrEqualTo(power.StoreMax_kJ + 1e-3), name);
            Assert.That(power.TierSatisfaction.Values, Is.All.EqualTo(1.0).Within(1e-9), name);
        }
    }

    [Test]
    public void LunasBank_IsCoveredByInfrastructure_SoItRunsAtFullEfficiency()
    {
        // Multi-faction phase 0 (Jon, 2026-11-15): Luna is 12,000 people on 60 infrastructure sites
        // with one 600 t bank, and the passive sensor's crew shrank, so its infrastructure now covers
        // the whole demand (it ran at ~0.40 before).
        var luna = Colonies(Start(WarpTechStart)).Single(c => Name(c) == "Luna Concord");
        Assert.That(Pulsar4X.Industry.InfrastructureProcessor.GetEfficiency(luna), Is.EqualTo(1.0).Within(1e-9));
    }
}
