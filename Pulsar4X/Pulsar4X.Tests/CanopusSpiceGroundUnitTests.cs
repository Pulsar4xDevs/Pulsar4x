using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class CanopusSpiceGroundUnitTests
{
    [Test]
    public void HarvesterGroundUnit_HarvestsIntoColonyStock_AndSandwormsAttackHarvestersOrEscortsNotColony()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        var game = created.Game;
        using var scope = game.EnterScope();

        var faction = created.Faction;
        var arrakis = CanopusSpiceTests.Arrakis(game);
        var fInfo = faction.Need<FactionInfoDB>();
        var species = fInfo.Species.First();
        var colony = ColonyFactory.CreateColony(faction, species, arrakis);

        var spice = game.StartingGameData.Minerals[Spice.MineralId];
        colony.Need<CargoStorageDB>().TypeStores[spice.CargoTypeID] = new TypeStore(100_000);

        // Cannot raise before researching Spice Harvesting
        Assert.That(SpiceHarvesting.CanRaiseHarvester(colony), Is.False);
        fInfo.Data.Unlock(Spice.TechId);
        fInfo.Data.IncrementTechLevel(Spice.TechId);
        Assert.That(SpiceHarvesting.CanRaiseHarvester(colony), Is.True);

        // Raise an unescorted harvester army on Arrakis
        var unescorted = GroundArmies.Raise(colony, "Harvester Alpha",
            new Dictionary<string, int> { [SpiceHarvesting.HarvesterGroupId] = 2 }, default);

        long stockBefore = CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false);

        // Calm day (0% worm chance): harvests into colony stock with no losses
        game.Settings.SpiceWormChancePerDay = 0;
        SpiceHarvesting.TickDay(game, game.TimePulse.GameGlobalDateTime.AddDays(1));
        long stockAfter = CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false);
        Assert.That(stockAfter, Is.GreaterThan(stockBefore), "harvester deposited spice into colony stockpile");

        // Guaranteed worm strike (100% chance) on unescorted harvester -> loses 1 harvester, emits SpiceWormAttack, colony untouched
        var wormEvents = new List<Event>();
        game.Events.Subscribe(EventType.SpiceWormAttack, e => wormEvents.Add(e));
        long popBefore = colony.Need<ColonyInfoDB>().Population.Values.Sum();

        game.Settings.SpiceWormChancePerDay = 1.0;
        SpiceHarvesting.TickDay(game, game.TimePulse.GameGlobalDateTime.AddDays(2));

        Assert.That(wormEvents, Has.Count.EqualTo(1));
        Assert.That(wormEvents[0].Message, Does.Contain("destroyed a spice harvester"));
        Assert.That(colony.Need<ColonyInfoDB>().Population.Values.Sum(), Is.EqualTo(popBefore), "colony is never attacked by worms");

        // Destroy unescorted army and test escorted army: escorts drive worm off and protect harvester
        unescorted.Destroy();
        wormEvents.Clear();

        var escorted = GroundArmies.Raise(colony, "Harvester Beta",
            new Dictionary<string, int> { [SpiceHarvesting.HarvesterGroupId] = 1, ["rifle-section"] = 1 }, default);
        SpiceHarvesting.TickDay(game, game.TimePulse.GameGlobalDateTime.AddDays(3));

        Assert.That(wormEvents, Has.Count.EqualTo(1));
        Assert.That(wormEvents[0].Message, Does.Contain("escorts drove it off"));
        int fitHarvesters = escorted.Need<ArmyDB>().Groups.SelectMany(g => g.Members)
            .Where(m => m.DesignId == SpiceHarvesting.HarvesterDesignId && !m.Condition.HasFlag(GroundCondition.Out))
            .Sum(m => m.Count);
        Assert.That(fitHarvesters, Is.EqualTo(1), "escorts saved the harvester");
    }
}
