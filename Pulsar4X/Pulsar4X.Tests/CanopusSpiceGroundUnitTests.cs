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
using Pulsar4X.Factions.Ai;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class CanopusSpiceGroundUnitTests
{
    [Test]
    public void HarvesterGroundUnit_HarvestsIntoColonyStock_AndSandwormsSpawnAsRealCombatUnits()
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

        Assert.That(SpiceHarvesting.CanRaiseHarvester(colony), Is.False);
        fInfo.Data.Unlock(Spice.TechId);
        fInfo.Data.IncrementTechLevel(Spice.TechId);
        Assert.That(SpiceHarvesting.CanRaiseHarvester(colony), Is.True);

        // Raise an escorted harvester army on Arrakis
        var harvesters = GroundArmies.Raise(colony, "Harvester Convoy",
            new Dictionary<string, int> { [SpiceHarvesting.HarvesterGroupId] = 1, ["tank-squad"] = 1 }, ArmyPosture.Defend);

        long stockBefore = CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false);
        double rigKgPerDay = game.StartingGameData.GroundComponents["spice-harvester-rig"].HarvestKgPerDay;
        double accessibility = arrakis.Need<MineralsDB>().Minerals[spice.ID].Accessibility;
        Assert.That(rigKgPerDay, Is.EqualTo(1000), "the crawler's rig harvests the old facility's 1,000 kg a day");

        // Calm day: harvests into colony stock with no worms spawned
        game.Settings.SpiceWormChancePerDay = 0;
        var day1 = game.TimePulse.GameGlobalDateTime.AddDays(1);
        SpiceHarvesting.TickDay(game, day1);
        long stockAfter = CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false);
        Assert.That(stockAfter - stockBefore, Is.EqualTo((long)Math.Floor(rigKgPerDay * accessibility)), "one crawler's rig, at the deposit's accessibility; the tank squad harvests nothing");
        Assert.That(arrakis.Manager!.GetAllEntitiesWithDataBlob<ArmyDB>().Count(), Is.EqualTo(1), "no worms on a calm day");

        // With its head wrecked it is as fit as before, and harvests nothing until that is repaired.
        var convoy = harvesters.Need<ArmyDB>();
        var whole = convoy.Groups;
        convoy.Groups = whole.Select(g => g with { Members = g.Members.Select(m => m.DesignId == SpiceHarvesting.HarvesterDesignId ? m with { Condition = GroundCondition.HarvesterOut } : m).ToList() }).ToList();
        SpiceHarvesting.TickDay(game, day1);
        Assert.That(CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false), Is.EqualTo(stockAfter), "a wrecked head digs nothing");
        // Without its processor it brings home raw sand, which gives half.
        convoy.Groups = whole.Select(g => g with { Members = g.Members.Select(m => m.DesignId == SpiceHarvesting.HarvesterDesignId ? m with { Condition = GroundCondition.ProcessorOut } : m).ToList() }).ToList();
        SpiceHarvesting.TickDay(game, day1);
        Assert.That(CargoMath.GetUnitsStored(colony.Need<CargoStorageDB>(), spice, false) - stockAfter, Is.EqualTo((long)Math.Floor(SpiceHarvesting.RawYieldShare * rigKgPerDay * accessibility)), "a wrecked processor halves it");
        convoy.Groups = whole;

        // Guaranteed worm strike: spawns a real sandworm army under the Arrakis Sandworms creature faction,
        // does NOT abstractly delete any harvester member, and enters a real ground battle via normal rules.
        var wormEvents = new List<Event>();
        game.Events.Subscribe(EventType.SpiceWormAttack, e => wormEvents.Add(e));
        long popBefore = colony.Need<ColonyInfoDB>().Population.Values.Sum();

        game.Settings.SpiceWormChancePerDay = 1.0;
        var day2 = game.TimePulse.GameGlobalDateTime.AddDays(2);
        SpiceHarvesting.TickDay(game, day2);

        Assert.That(wormEvents, Has.Count.EqualTo(1));
        Assert.That(wormEvents[0].Message, Does.Contain("sandworm surfaced"));
        Assert.That(colony.Need<ColonyInfoDB>().Population.Values.Sum(), Is.EqualTo(popBefore), "colony is never harmed directly");

        var wormFaction = game.Factions.Values.Single(f => f.Need<NameDB>().DefaultName == SpiceHarvesting.WormFactionName);
        Assert.That(wormFaction.Need<FactionAiDB>().Kind, Is.EqualTo(FactionAiProfileKind.Creature));
        Assert.That(FactionElimination.IsExempt(game, wormFaction, wormFaction.Need<FactionInfoDB>()), Is.True);

        var wormArmy = arrakis.Manager.GetAllEntitiesWithDataBlob<ArmyDB>()
            .Single(a => a.FactionOwnerID == wormFaction.Id);
        Assert.That(wormArmy.Need<ArmyDB>().Groups.SelectMany(g => g.Members).Any(m => m.DesignId == SpiceHarvesting.WormDesignId), Is.True);

        // No abstract instant-loss: harvester is still fit until the real ground battle runs
        int fitHarvesters = harvesters.Need<ArmyDB>().Groups.SelectMany(g => g.Members)
            .Where(m => m.DesignId == SpiceHarvesting.HarvesterDesignId && !m.Condition.HasFlag(GroundCondition.Out))
            .Sum(m => m.Count);
        Assert.That(fitHarvesters, Is.EqualTo(1));

        // Normal ground combat tick starts a real GroundBattleDB between the sandworm and the escorted harvester convoy
        arrakis.Manager.ManagerSubpulses.ProcessSystem(day2.AddHours(2));
        var battles = arrakis.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().ToList();
        Assert.That(battles, Has.Count.GreaterThanOrEqualTo(1), "sandworm engages harvesting army through normal ground combat rules");
        Assert.That(battles[0].Need<GroundBattleDB>().Factions, Does.Contain(wormFaction.Id));
        Assert.That(battles[0].Need<GroundBattleDB>().Factions, Does.Contain(faction.Id));
    }
}
