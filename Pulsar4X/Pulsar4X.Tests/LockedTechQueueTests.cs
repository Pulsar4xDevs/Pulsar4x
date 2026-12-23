using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>Queuing a locked tech is refused by the translator; a locked id already in a queue is dropped, not looked up.</summary>
[TestFixture]
[NonParallelizable]
public class LockedTechQueueTests
{
    [Test]
    public void LockedTech_IsRefusedCleanly_AndAQueuedOneDoesNotFault()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        var (game, faction) = (created.Game, created.Faction);
        game.Settings.EnforceSingleThread = true;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        Assert.That(data.LockedTechs.ContainsKey("tech-geo-surveyor") && !data.Techs.ContainsKey("tech-geo-surveyor"), "precondition: locked");
        var lab = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>()).First(l => l.FactionOwnerID == faction.Id);
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        var queue = researcherDB.TechQueue;

        CommandResult result = null!;
        Assert.DoesNotThrow(() => result = new CommandTranslator(game).Translate(faction, lab, new AddTechToQueueCommand(lab.Id, "tech-geo-surveyor")));
        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain("locked"));
        Assert.That(new CommandTranslator(game).Translate(faction, lab, new AddTechToQueueCommand(lab.Id, "no-such-tech")).RejectionReason, Does.Contain("Unknown tech"));
        Assert.That(queue.ToList(), Is.Empty);

        // A locked id that reached the queue anyway (old save, other path): the processor drops it without faulting.
        queue.Enqueue("tech-geo-surveyor");
        var start = game.TimePulse.GameGlobalDateTime;
        for (int i = 0; i < 20 && game.TimePulse.GameGlobalDateTime < start.AddDays(3); i++)
        {
            game.TimePulse.TimeStep(start.AddDays(3));
            game.TimePulse.WaitUntilStopped();
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
        Assert.That(queue.ToList(), Does.Not.Contain("tech-geo-surveyor"));
    }
}
