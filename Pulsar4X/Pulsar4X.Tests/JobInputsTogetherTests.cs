using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// A job starts at once and takes its inputs as they arrive (trickle); it does not wait until the stores hold all of an
/// item's inputs together. (Jon, 7 Dec 2026: the wait-for-all rule of 3343b7511 is reverted. A Silicon Mine waiting on
/// Concrete may hold Earth's Silicon; with a market head seated, the colony's sell listings hold back what its
/// queued jobs still need.)
/// </summary>
[TestFixture]
[NonParallelizable]
public class JobInputsTogetherTests
{
    [Test]
    public void AJobShortOfOneInput_StartsAtOnce_AndTakesTheInputsThatAreStored()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = new NameResolver(created.Game, created.Faction).Colony(JToken.FromObject("Earth"));
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var silicon = info.Data.CargoGoods.GetAny("silicon")!;
        var spaceCrete = info.Data.CargoGoods.GetAny("space-crete")!;
        Assert.That(storage.GetUnitsStoredByDesign(silicon, false), Is.EqualTo(5000), "EarlyTech Earth starts with 5000 Silicon");
        Assert.That(storage.GetUnitsStoredByDesign(spaceCrete, false), Is.EqualTo(0), "and no Concrete");

        var mine = new IndustryJob(info.IndustryDesigns["default-design-silicon-mine"]);
        mine.InitialiseJob(1, false);
        Assert.That(IndustryTools.SetJobToFastest(industry, mine), Is.True);
        var plastic = new IndustryJob(info.IndustryDesigns["plastic"]);
        plastic.InitialiseJob(10, false);
        Assert.That(IndustryTools.SetJobToFastest(industry, plastic), Is.True);

        IndustryTools.ConstructStuff(earth);

        Assert.That(mine.ResourcesRequiredRemaining["space-crete"], Is.EqualTo(mine.ResourcesCosts["space-crete"]), "no Concrete to take");
        Assert.That(mine.ResourcesRequiredRemaining["silicon"], Is.LessThan(mine.ResourcesCosts["silicon"]), "the mine took the Silicon that was stored");
        Assert.That(storage.GetUnitsStoredByDesign(silicon, false), Is.LessThan(5000));
        Assert.That(mine.ProductionPointsLeft, Is.LessThan(mine.ProductionPointsCost), "and worked on what it took");
        Assert.That(plastic.NumberCompleted, Is.GreaterThan(0), "plastic has all its inputs, so it is made");
    }
}
