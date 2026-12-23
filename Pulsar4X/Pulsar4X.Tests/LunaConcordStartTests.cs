using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Luna Concord on the Warp Tech Start, hands-off from the scenario data (no test top-ups). Its farms feed its people, it starts
/// with more than the brain's food and water guard (<see cref="FactionAiProfile.FoodWaterDays"/>), and it starts with its
/// Prospector, so the Prospect goal sends that belt miner out within the first brain passes. Two months of the full game clock.
/// </summary>
[TestFixture]
[NonParallelizable]
public class LunaConcordStartTests
{
    [Test]
    public void LunaConcord_FromTheScenarioData_PassesTheFoodGuard_AndSendsItsProspectorToTheBelt()
    {
        var game = FactionAiTests.NewGame(12345678);
        var human = game.Factions[game.LocalHumanFactionId];
        var report = new Pulsar4X.Playthrough.PlaythroughReport { FocusHome = true };
        Pulsar4X.Playthrough.PlaythroughRunner.Prepare(game, human, report);
        var luna = FactionAiTests.Faction(game, "Luna Concord");
        var info = luna.GetDataBlob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var db = luna.GetDataBlob<FactionAiDB>();
        int guard = (int)db.Profile.FoodWaterDays;

        // The start: more food and water than the guard, and farms that grow at least what the people eat.
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.FoodId), Is.GreaterThanOrEqualTo(guard * 1.5));
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(guard * 3));
        double farmed = colony.GetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>().AllComponents.Values
            .Where(c => c.Design.TemplateID == "farm-site").Sum(c => c.Design.GetAttribute<Pulsar4X.Industry.IndustryAtb>().IndustryPoints["agriculture"]);
        Assert.That(farmed, Is.GreaterThanOrEqualTo(ColonyNeeds.FoodPerDay(colony)), "the farms grow what the people eat");

        var prospector = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == luna.Id && ProspectPlanner.IsBeltMiner(s));
        Assert.That(prospector.GetDataBlob<Pulsar4X.Names.NameDB>().DefaultName, Is.EqualTo("Concord Prospector"));
        Assert.That(prospector.HasDataBlob<Pulsar4X.Movement.WarpAbilityDB>(), Is.True);

        var start = game.TimePulse.GameGlobalDateTime;
        bool Sent(FactionAiDecision d) => d.Goal == FactionGoalType.Prospect && d.Action == nameof(MoveToBodyCommand) && d.TargetId == prospector.Id && d.Accepted;
        for (int day = 10; day <= 90 && !db.Log.Any(Sent); day += 10)
            Pulsar4X.Playthrough.PlaythroughRunner.StepTo(game, human, start.AddDays(day), report);

        string log = string.Join("\n", db.Log.Select(d => d.ToString()));
        Assert.That(db.Log.Any(d => d.Goal == FactionGoalType.Survive && d.Reason.Contains("food")), Is.False, log);
        Assert.That(db.Log.Any(d => d.Reason.StartsWith("survive first")), Is.False, "the food and water guard never held the brain\n" + log);
        var sent = db.Log.FirstOrDefault(Sent);
        Assert.That(sent, Is.Not.Null, "the Prospector is sent out\n" + log);
        Assert.That(sent!.Reason, Does.StartWith("prospect "));
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.FoodId), Is.GreaterThanOrEqualTo(guard), "the food holds");
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(guard));
    }
}
