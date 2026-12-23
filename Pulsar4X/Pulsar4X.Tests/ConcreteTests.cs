using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Space-Crete is now Concrete (Jon, 9 Dec 2026): regolith and water at the refinery, no silicon. The id stays
/// <c>space-crete</c>; only the shown name and the recipe changed (docs/plans/regolith-byproduct.md, "Concrete").
/// </summary>
[TestFixture]
[NonParallelizable]
public class ConcreteTests
{
    const string ConcreteId = "space-crete";

    [Test]
    public void Concrete_IsNamedConcrete_AndTakesOnlyRegolithAndWater()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var concrete = (ProcessedMaterial)info.IndustryDesigns[ConcreteId];

        Assert.That(concrete.Name, Is.EqualTo("Concrete"));
        Assert.That(concrete.IndustryTypeID, Is.EqualTo("refining"));
        Assert.That(concrete.ResourceCosts.Keys, Is.EquivalentTo(new[] { "regolith", ColonyNeeds.WaterId }));
        Assert.That(concrete.ResourceCosts["regolith"], Is.EqualTo(95));
        Assert.That(concrete.ResourceCosts[ColonyNeeds.WaterId], Is.EqualTo(5));
        Assert.That(concrete.OutputAmount, Is.EqualTo(100));
        // Playthrough scripts name goods by their shown name (earlytech-crust-extend.json's stock rule).
        Assert.That(new NameResolver(created.Game, created.Faction).Item(JToken.FromObject("Concrete")), Is.EqualTo(ConcreteId));
    }

    [Test]
    public void EarlyTechEarth_MakesConcrete_FromRegolithAndWater_AtTheRefinery()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        created.Game.Settings.EnforceSingleThread = true;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = new NameResolver(created.Game, created.Faction).Colony(JToken.FromObject("Earth"));
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();

        ICargoable Good(string id) => info.Data.CargoGoods.GetAny(id)!;
        long Stock(string id) => storage.GetUnitsStored(Good(id), false);
        var concrete = info.IndustryDesigns[ConcreteId];
        const int batches = 10;
        storage.AddCargoByUnit(Good("regolith"), 95 * batches);
        storage.AddCargoByUnit(Good(ColonyNeeds.WaterId), 5 * batches);
        long regolith = Stock("regolith"), concreteBefore = Stock(ConcreteId);
        long silicon = Stock("silicon"), aluminium = Stock("aluminium"), iron = Stock("iron");

        var refinery = industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("refining"));
        var job = new IndustryJob(info, ConcreteId);
        job.InitialiseJob(batches, false);
        refinery.Jobs.Add(job);

        var processor = new IndustryProcessor();
        for (int day = 0; day < 10 && job.NumberCompleted < batches; day++)
        {
            ColonyPowerProcessor.Recalc(earth);
            processor.ProcessEntity(earth, 0);
        }

        Assert.That(job.NumberCompleted, Is.EqualTo(batches), "the refinery made every batch");
        Assert.That(Stock(ConcreteId) - concreteBefore, Is.EqualTo(concrete.OutputAmount * batches));
        Assert.That(regolith - Stock("regolith"), Is.EqualTo(95 * batches), "95 regolith a batch");
        Assert.That(Stock("silicon"), Is.EqualTo(silicon), "no silicon");
        Assert.That(Stock("aluminium"), Is.EqualTo(aluminium), "no aluminium");
        Assert.That(Stock("iron"), Is.EqualTo(iron), "no iron");
    }
}
