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
/// A job takes an item's inputs only once the stores hold all of them. In the 2026-12-06 EarlyTech playthrough a
/// Silicon Mine took Earth's 5000 Silicon on day 1, then waited for Space-Crete for the rest of the game, and the
/// Space-Crete it waited for needs Silicon.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JobInputsTogetherTests
{
    [Test]
    public void AJobShortOfOneInput_TakesNoneOfTheOthers_AndAJobWithAllItsInputsStillRuns()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        var info = created.Faction.GetDataBlob<FactionInfoDB>();
        var earth = new NameResolver(created.Game, created.Faction).Colony(JToken.FromObject("Earth"));
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var industry = earth.GetDataBlob<IndustryAbilityDB>();
        var silicon = info.Data.CargoGoods.GetAny("silicon")!;
        var spaceCrete = info.Data.CargoGoods.GetAny("space-crete")!;
        Assert.That(storage.GetUnitsStoredByDesign(silicon, false), Is.EqualTo(5000), "EarlyTech Earth starts with 5000 Silicon");
        Assert.That(storage.GetUnitsStoredByDesign(spaceCrete, false), Is.EqualTo(0), "and no Space-Crete");

        var mine = new IndustryJob(info.IndustryDesigns["default-design-silicon-mine"]);
        mine.InitialiseJob(1, false);
        Assert.That(IndustryTools.SetJobToFastest(industry, mine), Is.True);
        var plastic = new IndustryJob(info.IndustryDesigns["plastic"]);
        plastic.InitialiseJob(10, false);
        Assert.That(IndustryTools.SetJobToFastest(industry, plastic), Is.True);

        IndustryTools.ConstructStuff(earth);

        Assert.That(storage.GetUnitsStoredByDesign(silicon, false), Is.EqualTo(5000), "the mine left the Silicon in the stores");
        Assert.That(mine.ResourcesRequiredRemaining, Is.EqualTo(mine.ResourcesCosts), "the mine took none of its inputs");
        Assert.That(mine.ProductionPointsLeft, Is.EqualTo(mine.ProductionPointsCost));
        Assert.That(mine.Status, Is.EqualTo(IndustryJobStatus.MissingResources));
        Assert.That(plastic.NumberCompleted, Is.GreaterThan(0), "plastic has all its inputs, so it is made");
    }
}
