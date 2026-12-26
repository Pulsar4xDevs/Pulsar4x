using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>Dismissing named leaders into the free-agent pool, re-hiring them, retirement, and new NPC companies hiring from the pool.</summary>
[TestFixture]
[NonParallelizable]
public class LeaderDismissalTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;
    CommandTranslator _commands = null!;

    static (Game game, Entity faction) Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        return (created.game, created.faction);
    }

    static string BodyName(Entity c) => c.TryGetDataBlob<ColonyInfoDB>(out var ci) ? ci.PlanetEntity.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var pn) ? pn.DefaultName : "" : "";
    static string Name(Entity e) => e.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var en) ? en.DefaultName : "";
    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    static FactionInfoDB Info(Entity f) => f.TryGetDataBlob<FactionInfoDB>(out var i) ? i : throw new KeyNotFoundException();
    static CommanderDB Db(Entity e) => e.TryGetDataBlob<CommanderDB>(out var d) ? d : throw new KeyNotFoundException();
    DateTime Now => _game.TimePulse.GameGlobalDateTime;
    StarSystem Sol => (StarSystem)_earth.Manager!;

    [SetUp]
    public void SetUp()
    {
        (_game, _player) = Start("Pulsar4x.Scenario.WarpTechStart");
        _game.Settings.EnforceSingleThread = true;
        _earth = Colonies().Single(c => c.FactionOwnerID == _player.Id && BodyName(c) == "Earth");
        _commands = new CommandTranslator(_game);
    }

    List<Entity> Roster(Entity faction, CommanderTypes type)
        => Info(faction).Commanders.Where(c => c.IsValid && c.TryGetDataBlob<CommanderDB>(out var d) && d.Type == type).ToList();

    Entity NpcFaction()
        => _game.Factions.Values.First(f => f.Id != _player.Id && f.TryGetDataBlob<FactionInfoDB>(out var i) && i.Colonies.Count > 0);

    CommandResult Dismiss(Entity faction, Entity person) => _commands.Translate(faction, person, new DismissCommanderCommand(person.Id));
    CommandResult Hire(Entity faction, Entity person) => _commands.Translate(faction, faction, new HireFreeAgentCommand(faction.Id, person.Id));

    void AssertInPool(Entity person, Entity former)
    {
        Assert.That(person.IsValid, Is.True);
        Assert.That(person.HasDataBlob<FreeAgentDB>(), Is.True, "in the free-agent pool");
        Assert.That(person.FactionOwnerID, Is.EqualTo(Game.NeutralFactionId), "belongs to nobody");
        Assert.That(Info(former).Commanders.Contains(person), Is.False, "off the former faction's roster");
        Assert.That(Db(person).AssignedTo, Is.EqualTo(-1), "unassigned");
        Assert.That(FreeAgentPool.All(_game).Contains(person), Is.True);
    }

    [Test]
    public void DismissAdministrator_VacatesColonyChair_AndLeavesRoster()
    {
        var admin = Roster(_player, CommanderTypes.Civilian).First(a => Db(a).AssignedTo >= 0
            && Colonies().Any(c => c.TryGetDataBlob<AdminSpaceDB>(out var s) && s.CommanderSeats.Any(x => x.CommanderID == a.Id)));
        var colony = Colonies().First(c => c.TryGetDataBlob<AdminSpaceDB>(out var s) && s.CommanderSeats.Any(x => x.CommanderID == admin.Id));

        var result = Dismiss(_player, admin);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        AssertInPool(admin, _player);
        colony.TryGetDataBlob<AdminSpaceDB>(out var seats);
        Assert.That(seats!.CommanderSeats.Any(x => x.CommanderID == admin.Id), Is.False, "chair vacated");
    }

    [Test]
    public void DismissCaptain_VacatesShipCommand()
    {
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(s => s.FactionOwnerID == _player.Id && s.TryGetDataBlob<ShipInfoDB>(out var i) && i.CommanderID >= 0);
        ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo);
        Assert.That(_game.GlobalManager.TryGetGlobalEntityById(shipInfo!.CommanderID, out var captain), Is.True);

        var result = Dismiss(_player, captain);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        AssertInPool(captain, _player);
        Assert.That(shipInfo.CommanderID, Is.EqualTo(-1), "ship has no captain");
        if (ship.TryGetDataBlob<OfficerSeatsDB>(out var seats))
            Assert.That(seats.Seats.Any(s => s.OfficerID == captain.Id), Is.False);
    }

    [Test]
    public void DismissScientist_VacatesLabChair()
    {
        var scientist = Roster(_player, CommanderTypes.Scientist).FirstOrDefault()
            ?? CommanderFactory.Create(Sol, _player.Id, new CommanderDB("Lab Tech", 1, CommanderTypes.Scientist));
        var lab = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>()).FirstOrDefault(l => l.FactionOwnerID == _player.Id);
        Assert.That(lab, Is.Not.Null, "player has a lab");
        var assigned = _commands.Translate(_player, lab!, new AssignScientistCommand(lab!.Id, scientist.Id));
        if (!assigned.Accepted)
        {
            lab.TryGetDataBlob<ResearcherDB>(out var r);
            r!.ScientistId = scientist.Id;
            Db(scientist).AssignedTo = lab.Id;
        }

        var result = Dismiss(_player, scientist);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        AssertInPool(scientist, _player);
        lab.TryGetDataBlob<ResearcherDB>(out var researcher);
        Assert.That(researcher!.ScientistId, Is.Not.EqualTo(scientist.Id), "lab chair vacated");
    }

    [Test]
    public void DismissGroundOfficer_LeavesRosterAndEntersPool()
    {
        var officer = CommanderFactory.Create(Sol, _player.Id, new CommanderDB("Ground Lead", 2, CommanderTypes.Ground));
        var result = Dismiss(_player, officer);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        AssertInPool(officer, _player);
    }

    [Test]
    public void Dismiss_RefusesSomeoneElsesLeader()
    {
        var npc = NpcFaction();
        var theirs = Info(npc).Commanders.First(c => c.IsValid && c.HasDataBlob<CommanderDB>());
        var result = Dismiss(_player, theirs);
        Assert.That(result.Accepted, Is.False);
        Assert.That(theirs.HasDataBlob<FreeAgentDB>(), Is.False);
    }

    [Test]
    public void FriendlyFaction_RehiresFreeAgent_IntoItsRoster()
    {
        var npc = NpcFaction();
        Info(_player).Stances[npc.Id] = FactionStance.Friendly;
        Info(npc).Stances[_player.Id] = FactionStance.Friendly;
        var admin = Roster(_player, CommanderTypes.Civilian).First();
        Assert.That(Dismiss(_player, admin).Accepted, Is.True);

        var projector = new GameProjector(_game);
        Assert.That(projector.ProjectFreeAgents(npc.Id).Any(a => a.Id == admin.Id), Is.True, "friendly faction sees the free agent");

        var result = Hire(npc, admin);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(admin.HasDataBlob<FreeAgentDB>(), Is.False);
        Assert.That(admin.FactionOwnerID, Is.EqualTo(npc.Id));
        Assert.That(Info(npc).Commanders.Contains(admin), Is.True, "on the new faction's roster and payroll");
        Assert.That(Info(_player).Commanders.Contains(admin), Is.False);
        Assert.That(Db(admin).AssignedTo, Is.EqualTo(-1));
    }

    [Test]
    public void UnfriendlyFaction_CannotHireFreeAgent()
    {
        var npc = NpcFaction();
        Info(_player).Stances[npc.Id] = FactionStance.Neutral;
        Info(npc).Stances[_player.Id] = FactionStance.Neutral;
        var admin = Roster(_player, CommanderTypes.Civilian).First();
        Assert.That(Dismiss(_player, admin).Accepted, Is.True);

        // The player always sees the pool; a neutral NPC does not, unless it dismissed them.
        Assert.That(new GameProjector(_game).ProjectFreeAgents(_player.Id).Any(a => a.Id == admin.Id), Is.True);
        if (npc.Id != _game.LocalHumanFactionId)
        {
            Assert.That(new GameProjector(_game).ProjectFreeAgents(npc.Id).Any(a => a.Id == admin.Id), Is.False);
            Assert.That(Hire(npc, admin).Accepted, Is.False);
        }
    }

    [Test]
    public void Player_RehiresOwnDismissedLeader()
    {
        var admin = Roster(_player, CommanderTypes.Civilian).First();
        Assert.That(Dismiss(_player, admin).Accepted, Is.True);
        var result = Hire(_player, admin);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Info(_player).Commanders.Contains(admin), Is.True);
        Assert.That(admin.FactionOwnerID, Is.EqualTo(_player.Id));
        Assert.That(FreeAgentPool.All(_game), Is.Empty);
    }

    [Test]
    public void FreeAgent_RetiresAfterTwoYears()
    {
        var admin = Roster(_player, CommanderTypes.Civilian).First();
        Assert.That(Dismiss(_player, admin).Accepted, Is.True);
        admin.TryGetDataBlob<FreeAgentDB>(out var free);
        Assert.That((free!.RetiresOn - free.DismissedOn).TotalDays, Is.EqualTo(365.25 * 2).Within(0.01));

        Assert.That(FreeAgentPool.Expire(_game), Is.EqualTo(0), "still waiting");
        free.RetiresOn = Now.AddDays(-1); // the two years have passed
        Assert.That(FreeAgentPool.All(_game), Is.Empty, "no longer offered");
        Assert.That(FreeAgentPool.Expire(_game), Is.EqualTo(1));
        Assert.That(admin.IsValid, Is.False, "retired");
        Assert.That(Hire(_player, admin).Accepted, Is.False);
    }

    Entity SpawnCompany()
    {
        var sponsorColony = Colonies().First(c => c.FactionOwnerID != _player.Id && Info(c.GetFactionOwner).NpcEconomy);
        var sponsor = sponsorColony.GetFactionOwner;
        if (sponsor.TryGetDataBlob<FactionInfoDB>(out var si) && si.Money.GetCurrentFunds() < FactionSpawner.SeedFunds)
            si.Money.AddIncome(Now, TransactionCategory.Charter, "test funds", FactionSpawner.SeedFunds);
        _game.NpcCompanies.LastSpawnBySystem.Remove(Sol.ID);
        foreach (var cargo in new[] { "iron", "copper", "aluminium" })
        {
            var colony = FactionSpawner.TrySpawn(_game, Sol, cargo, sponsorColony, Now);
            if (colony != null)
                return colony;
        }
        Assert.Fail("no company could be chartered");
        return null!;
    }

    [Test]
    public void NewNpcCompany_TakesFreeAgentAdmin_BeforeGeneratingOne()
    {
        var admin = Roster(_player, CommanderTypes.Civilian).First();
        int adminId = admin.Id;
        Assert.That(Dismiss(_player, admin).Accepted, Is.True);

        var colony = SpawnCompany();
        var company = colony.GetFactionOwner;
        Assert.That(company.Id, Is.Not.EqualTo(_player.Id));
        Assert.That(Info(company).Commanders.Any(c => c.Id == adminId), Is.True, "the company hired the free-agent administrator");
        Assert.That(admin.FactionOwnerID, Is.EqualTo(company.Id));
        Assert.That(admin.HasDataBlob<FreeAgentDB>(), Is.False);
        Assert.That(FreeAgentPool.All(_game).Any(p => p.Id == adminId), Is.False);
    }

    [Test]
    public void NewNpcCompany_GeneratesAdmin_WhenPoolIsEmpty()
    {
        Assert.That(FreeAgentPool.All(_game), Is.Empty);
        var colony = SpawnCompany();
        var company = colony.GetFactionOwner;
        Assert.That(Roster(company, CommanderTypes.Civilian).Count, Is.GreaterThan(0), "fresh administrators generated");
        Assert.That(Info(company).Commanders.All(c => c.FactionOwnerID == company.Id), Is.True);
    }
}
