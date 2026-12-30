using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>A jump point is named after the system it leads to, only for a faction that knows where it leads.</summary>
[TestFixture]
[NonParallelizable]
public class JumpPointDestinationNameTests
{
    static (Game Game, int Faction) NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        return (created.Game, created.Faction.Id);
    }

    static IEnumerable<Entity> SolGates(Game game) =>
        game.Systems.Single(s => s.ManagerID == "system-sol").GetAllEntitiesWithDataBlob<JumpPointDB>();

    static JumpPointDB Jump(Entity gate) =>
        gate.TryGetDataBlob<JumpPointDB>(out var jump) ? jump : throw new KeyNotFoundException(nameof(JumpPointDB));

    static NameDB Names(Entity gate) =>
        gate.TryGetDataBlob<NameDB>(out var name) ? name : throw new KeyNotFoundException(nameof(NameDB));

    static Entity FarSide(Game game, Entity gate)
    {
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(Jump(gate).DestinationId, out var far), Is.True, "the gate is linked");
        return far;
    }

    /// <summary>Sol's gate to Alpha Centauri: both systems are built at the start, so it is linked but not found.</summary>
    static Entity LinkedGate(Game game) => SolGates(game).Single(g => !Jump(g).IsStub);

    static void Grant(Game game, int faction, Entity gate) =>
        JumpPointReveal.Grant(game, faction, gate, game.TimePulse.GameGlobalDateTime);

    /// <summary>Found, then a ship of the faction comes out at the far side (what a transit's arrival calls).</summary>
    static void GrantAndTransit(Game game, int faction, Entity gate)
    {
        Grant(game, faction, gate);
        JumpPointReveal.Transited(game, faction, gate, game.TimePulse.GameGlobalDateTime);
    }

    [Test]
    public void FindingALinkedJumpPoint_NamesNothing_UntilAShipGoesThrough_ThenBothEnds_ForTheFinderOnly()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        var far = FarSide(game, gate);
        int other = game.Factions.Keys.First(id => id != faction);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Jump Point"), "not found yet");

        Grant(game, faction, gate);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Jump Point"), "found, but it leads to an unexplored star");
        Assert.That(Jump(far).IsDiscovered, Does.Not.Contain(faction), "the far end is not shown on finding");

        JumpPointReveal.Transited(game, faction, gate, game.TimePulse.GameGlobalDateTime);

        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Alpha Centauri Jump Point"));
        Assert.That(Names(far).GetName(faction), Is.EqualTo("Sol Jump Point"));
        foreach (var end in new[] { gate, far })
        {
            Assert.That(Names(end).GetName(other), Is.EqualTo("Jump Point"));
            Assert.That(Names(end).DefaultName, Is.EqualTo("Jump Point"));
        }
    }

    [Test]
    public void FindingAStub_BuildsItsTarget_ButNamesBothEnds_OnlyAfterATransit()
    {
        var (game, faction) = NewGame();
        var gate = SolGates(game).First(g => Jump(g).IsStub);

        Grant(game, faction, gate);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Jump Point"), "the target is not built yet");

        game.Galaxy!.RunPendingBuilds();
        var far = FarSide(game, gate);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Jump Point"), "built in the background, still unexplored");
        Assert.That(Names(far).GetName(faction), Is.EqualTo("Jump Point"));

        JumpPointReveal.Transited(game, faction, gate, game.TimePulse.GameGlobalDateTime);
        string target = ((StarSystem)far.Manager!).NameDB.DefaultName;
        Assert.That(Names(gate).GetName(faction), Is.EqualTo(target + " Jump Point"));
        Assert.That(Names(far).GetName(faction), Is.EqualTo("Sol Jump Point"));
    }

    [Test]
    public void LinkingAFoundJumpPoint_NamesItOnlyWhenTheDestinationIsKnown()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        var far = FarSide(game, gate);
        Jump(gate).IsDiscovered.Add(faction);

        JPFactory.LinkJumpPoints(gate, far);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Jump Point"), "Alpha Centauri is not known");

        if (!game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.KnownSystems.Add("system-alpha-centauri");
        JPFactory.LinkJumpPoints(gate, far);
        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Alpha Centauri Jump Point"));
        Assert.That(Names(far).GetName(faction), Is.EqualTo("Jump Point"), "the far end is not found");
    }

    [Test]
    public void FindingAJumpPoint_IntoASystemAlreadyKnown_NamesItAtOnce()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        var far = FarSide(game, gate);
        if (!game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.KnownSystems.Add("system-alpha-centauri");

        Grant(game, faction, gate);

        Assert.That(Names(gate).GetName(faction), Is.EqualTo("Alpha Centauri Jump Point"));
        Assert.That(Jump(far).IsDiscovered, Does.Contain(faction), "the far end of a known system is shown");
    }

    [Test]
    public void TheDestinationIsNamedAsTheFactionNamedIt()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        ((StarSystem)FarSide(game, gate).Manager!).NameDB.SetName(faction, "New Hope");

        GrantAndTransit(game, faction, gate);

        Assert.That(Names(gate).GetName(faction), Is.EqualTo("New Hope Jump Point"));
    }

    [Test]
    public void LoadingAnOldSave_NamesFoundJumpPoints_AndKeepsAChosenName()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        var far = FarSide(game, gate);
        GrantAndTransit(game, faction, gate);
        // As an old save has it: found and linked, but still plainly named. The far end was named by the player.
        Names(gate).SetName(faction, "Jump Point");
        Names(far).SetName(faction, "Homeward");

        var (loaded, loadedFaction) = GameSetup.LoadSaveJson(Game.Save(game));
        var loadedGate = LinkedGate(loaded);
        var loadedFar = FarSide(loaded, loadedGate);
        Assert.That(Names(loadedGate).GetName(loadedFaction.Id), Is.EqualTo("Alpha Centauri Jump Point"));
        Assert.That(Names(loadedFar).GetName(loadedFaction.Id), Is.EqualTo("Homeward"));
        Assert.That(SolGates(loaded).Where(g => Jump(g).IsStub).Select(g => Names(g).GetName(loadedFaction.Id)),
            Is.Not.Empty.And.All.EqualTo("Jump Point"), "not found, so not named");

        JumpPointNames.AfterLoad(loaded);
        Assert.That(Names(loadedGate).GetName(loadedFaction.Id), Is.EqualTo("Alpha Centauri Jump Point"), "running it again changes nothing");
        Grant(loaded, loadedFaction.Id, loadedGate);
        Assert.That(Names(loadedFar).GetName(loadedFaction.Id), Is.EqualTo("Homeward"), "a second reveal keeps it too");
    }
}
