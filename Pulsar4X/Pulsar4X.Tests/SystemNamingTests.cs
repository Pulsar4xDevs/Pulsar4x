using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;
using static Pulsar4X.Tests.JumpRevealOnTransitTests;

namespace Pulsar4X.Tests;

/// <summary>
/// Jon (30 Dec 2026): "On discovering, pop up with an autoname already filled in." Our first ship into a generated
/// system queues a naming prompt with the generated name; the answer (a name, or none) takes it off the queue. Names are
/// per faction; the system's stars, bodies and the jump points leading there follow; pre-made systems and NPCs are
/// never asked.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SystemNamingTests
{
    /// <summary>The scene's first stub gate, surveyed and its far system built, and our ship through it.</summary>
    static (Scene Scene, StarSystem Far) Entered()
    {
        var s = Build();
        SurveyAndBuild(s);
        JumpThrough(s, s.Ship, s.Gate);
        return (s, (StarSystem)s.Ship.Manager!);
    }

    static string NameOf(Entity entity, int faction) =>
        entity.TryGetDataBlob<NameDB>(out var name) ? name.GetName(faction) : throw new KeyNotFoundException(nameof(NameDB));

    static Entity FarGate(Scene s) =>
        s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far) ? far : throw new KeyNotFoundException("far gate");

    static CommandResult Name(Scene s, string systemId, string? name) =>
        new CommandTranslator(s.Game).Translate(s.Game.Factions[s.Faction], s.Game.Factions[s.Faction],
            new NameSystemCommand(s.Faction, systemId, name));

    static int OtherFaction(Scene s) => s.Game.Factions.Keys.First(id => id != s.Faction);

    [Test]
    public void EnteringAGeneratedSystem_OffersItsGeneratedName()
    {
        var (s, far) = Entered();

        Assert.That(SystemNames.IsGenerated(s.Game, far), Is.True);
        Assert.That(Info(s).SystemsToName, Is.EqualTo(new[] { far.ManagerID }));
        var offered = new GameProjector(s.Game).ProjectFaction(s.Faction)!.SystemsToName;
        Assert.That(offered.Select(o => (o.SystemId, o.Name)), Is.EqualTo(new[] { (far.ManagerID, far.NameDB.DefaultName) }));
    }

    [Test]
    public void FindingOrBuildingASystem_OffersNothing_OnlyEnteringItDoes()
    {
        var s = Build();
        SurveyAndBuild(s);
        Assert.That(Info(s).SystemsToName, Is.Empty);
    }

    [Test]
    public void PreMadeSystems_KeepTheirNames_WithoutAPrompt()
    {
        var s = Build();
        var sol = s.Sol;
        var alpha = s.Game.Systems.Single(x => x.ManagerID == "system-alpha-centauri");
        Assert.That(SystemNames.IsGenerated(s.Game, sol), Is.False);
        Assert.That(SystemNames.IsGenerated(s.Game, alpha), Is.False);
        var toAlpha = sol.GetAllEntitiesWithDataBlob<JumpPointDB>().Single(g => g.TryGetDataBlob<JumpPointDB>(out var j) && !j.IsStub);

        JumpPointReveal.Grant(s.Game, s.Faction, toAlpha, s.Game.TimePulse.GameGlobalDateTime);
        JumpPointReveal.Transited(s.Game, s.Faction, toAlpha, s.Game.TimePulse.GameGlobalDateTime);

        Assert.That(Info(s).KnownSystems, Does.Contain(alpha.ManagerID));
        Assert.That(Info(s).SystemsToName, Is.Empty);
        Assert.That(alpha.NameDB.GetName(s.Faction), Is.EqualTo("Alpha Centauri"));
    }

    [Test]
    public void AnNpc_KeepsTheGeneratedName_WithoutAPrompt()
    {
        var s = Build();
        SurveyAndBuild(s);
        FactionAi.Attach(s.Game, s.Game.Factions[s.Faction], FactionAiProfileKind.NimbleExpansion);

        JumpPointReveal.Transited(s.Game, s.Faction, s.Gate.OwningEntity!, s.Game.TimePulse.GameGlobalDateTime);

        Assert.That(Info(s).KnownSystems, Does.Contain(FarGate(s).Manager!.ManagerID), "it still learns the system");
        Assert.That(Info(s).SystemsToName, Is.Empty);
    }

    [Test]
    public void AcceptingAName_KeepsIt_ForUsOnly_AndTheJumpPointsStarsAndBodiesFollow()
    {
        var (s, far) = Entered();
        string generated = far.NameDB.DefaultName;
        int other = OtherFaction(s);
        var star = far.GetAllEntitiesWithDataBlob<StarInfoDB>().First();
        Assert.That(NameOf(star, s.Faction), Does.StartWith(generated));
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo(generated + " Jump Point"));

        var result = Name(s, far.ManagerID, "  New Hope ");

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Info(s).SystemsToName, Is.Empty);
        Assert.That(far.NameDB.GetName(s.Faction), Is.EqualTo("New Hope"));
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo("New Hope Jump Point"));
        Assert.That(NameOf(star, s.Faction), Does.StartWith("New Hope"));
        Assert.That(NameOf(FarGate(s), s.Faction), Is.EqualTo("Sol Jump Point"), "the far end names Sol, unchanged");
        // Nobody else sees our name.
        Assert.That(far.NameDB.DefaultName, Is.EqualTo(generated));
        Assert.That(far.NameDB.GetName(other), Is.EqualTo(generated));
        Assert.That(new GameProjector(s.Game).ProjectSystem(far.ManagerID, other)?.Name ?? generated, Is.EqualTo(generated));
        Assert.That(NameOf(star, other), Does.Not.Contain("New Hope"));
        Assert.That(NameOf(s.Gate.OwningEntity!, other), Does.Not.Contain("New Hope"));
        Assert.That(new GameProjector(s.Game).ProjectSystem(far.ManagerID, s.Faction)!.Name, Is.EqualTo("New Hope"));
    }

    [Test]
    public void DismissingThePrompt_KeepsTheGeneratedName()
    {
        var (s, far) = Entered();
        string generated = far.NameDB.DefaultName;

        Assert.That(Name(s, far.ManagerID, null).Accepted, Is.True);

        Assert.That(Info(s).SystemsToName, Is.Empty);
        Assert.That(far.NameDB.GetName(s.Faction), Is.EqualTo(generated));
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo(generated + " Jump Point"));
    }

    [Test]
    public void RenamingLater_FromTheGalaxyView_Works_AndKeepsAJumpPointNameTheyChose()
    {
        var (s, far) = Entered();
        Assert.That(Name(s, far.ManagerID, "First").Accepted, Is.True);
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo("First Jump Point"));

        Assert.That(Name(s, far.ManagerID, "Second").Accepted, Is.True);
        Assert.That(far.NameDB.GetName(s.Faction), Is.EqualTo("Second"));
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo("Second Jump Point"));

        // A name the player gave the jump point itself is theirs.
        s.Gate.OwningEntity!.TryGetDataBlob<NameDB>(out var gateName);
        gateName!.SetName(s.Faction, "The Long Way");
        Assert.That(Name(s, far.ManagerID, "Third").Accepted, Is.True);
        Assert.That(NameOf(s.Gate.OwningEntity!, s.Faction), Is.EqualTo("The Long Way"));
        // Sol itself can be renamed too.
        Assert.That(Name(s, "system-sol", "Home").Accepted, Is.True);
        Assert.That(NameOf(FarGate(s), s.Faction), Is.EqualTo("Home Jump Point"));
    }

    [Test]
    public void NamingASystemWeDoNotKnow_OrATooLongName_IsRefused()
    {
        var s = Build();
        SurveyAndBuild(s);
        string unknown = FarGate(s).Manager!.ManagerID;
        Assert.That(Name(s, unknown, "Mine").Accepted, Is.False, "a system we have not been to");
        Assert.That(Name(s, "system-sol", new string('x', NameSystemCommand.MaxNameLength + 1)).Accepted, Is.False);
    }

    [Test]
    public async Task AConnectedClient_SeesThePrompt_ThenOurNameEverywhere()
    {
        var s = Build();
        using var server = new EngineGameServer(s.Game);
        var client = ClientFactory.CreateLocalClient(server);
        await client.ConnectAsync(new ConnectRequest { PlayerName = "Test", FactionId = s.Faction });
        client.Update();
        SurveyAndBuild(s);
        JumpThrough(s, s.Ship, s.Gate);
        var far = (StarSystem)s.Ship.Manager!;
        // The faction snapshot rides each clock advance; here we ask for it as the server would push it.
        await client.SubmitCommandAsync(new SetEventHaltCommand(s.Faction, "ResearchCompleted", true));
        client.Update();

        Assert.That(client.Galaxy.Faction!.SystemsToName.Select(x => x.SystemId), Is.EqualTo(new[] { far.ManagerID }));
        var offered = SystemNamingUi.Next(client.Galaxy.Faction, client.Galaxy.Comms, new HashSet<string>());
        Assert.That(offered?.Name, Is.EqualTo(far.NameDB.DefaultName), "prefilled with the generated name");

        var result = await client.SubmitCommandAsync(new NameSystemCommand(s.Faction, far.ManagerID, "New Hope"));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        client.Update();

        Assert.That(client.Galaxy.Faction!.SystemsToName, Is.Empty);
        Assert.That(client.Galaxy.KnownSystems.Single(k => k.SystemId == far.ManagerID).Name, Is.EqualTo("New Hope"));
        Assert.That(client.Galaxy.GetSystem(far.ManagerID)!.Name, Is.EqualTo("New Hope"));
        var gate = client.Galaxy.GetSystem("system-sol")!.GetEntity(s.Gate.OwningEntity!.Id)!;
        Assert.That(gate.GetView<NameView>()!.Name, Is.EqualTo("New Hope Jump Point"));
        Assert.That(JumpPointUi.LeadsTo(gate.GetView<JumpPointView>()!, client.Galaxy), Is.EqualTo("Leads to New Hope"));
    }

    // ---- The client's queue ----------------------------------------------------------------------------------------

    static FactionSnapshot Waiting(params string[] ids) =>
        new("Us", "US", 0, Array.Empty<LedgerEntrySnapshot>())
        {
            SystemsToName = ids.Select(id => new SystemSummary(id, "Gen " + id)).ToList(),
        };

    [Test]
    public void SeveralDiscoveries_AreOfferedOneAtATime_OldestFirst()
    {
        var faction = Waiting("a", "b", "c");
        var answered = new HashSet<string>();
        var order = new List<string>();
        for (var next = SystemNamingUi.Next(faction, CommsSnapshot.Empty, answered); next != null;
             next = SystemNamingUi.Next(faction, CommsSnapshot.Empty, answered))
        {
            order.Add(next.SystemId);
            answered.Add(next.SystemId);
        }
        Assert.That(order, Is.EqualTo(new[] { "a", "b", "c" }));
    }

    [Test]
    public void ThePrompt_WaitsWhileATutorialStepOrLessonRuns()
    {
        var faction = Waiting("a");
        var none = new HashSet<string>();
        Assert.That(SystemNamingUi.Next(faction, CommsSnapshot.Empty with { TutorialStepId = "step-1" }, none), Is.Null);
        Assert.That(SystemNamingUi.Next(faction, CommsSnapshot.Empty with { LessonId = "lesson" }, none), Is.Null);
        Assert.That(SystemNamingUi.Next(faction, CommsSnapshot.Empty, none)?.SystemId, Is.EqualTo("a"), "then it is offered");
    }

    [Test]
    public void TheNameSent_IsTrimmed_AndBlankOrUnchangedKeepsTheName()
    {
        Assert.That(SystemNamingUi.NameToSend("  New Hope ", "Gen"), Is.EqualTo("New Hope"));
        Assert.That(SystemNamingUi.NameToSend("   ", "Gen"), Is.Null);
        Assert.That(SystemNamingUi.NameToSend("Gen", "Gen"), Is.Null);
    }

    [Test]
    public void TheQueue_SurvivesASave()
    {
        // No ship moved (a ship jumped without its fleet does not make a clean save): the gate is found and entered.
        var s = Build();
        s.Game.Galaxy!.RequestBuild(s.Gate.TargetStarId!.Value);
        s.Game.Galaxy.RunPendingBuilds();
        JumpPointReveal.Grant(s.Game, s.Faction, s.Gate.OwningEntity!, s.Game.TimePulse.GameGlobalDateTime);
        JumpPointReveal.Transited(s.Game, s.Faction, s.Gate.OwningEntity!, s.Game.TimePulse.GameGlobalDateTime);
        var far = FarGate(s).Manager!;
        Assert.That(Info(s).SystemsToName, Is.EqualTo(new[] { far.ManagerID }));
        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(s.Game));
        Assert.That(faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        Assert.That(info!.SystemsToName, Is.EqualTo(new[] { far.ManagerID }));
    }
}
