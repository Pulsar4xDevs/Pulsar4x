using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>Discharging idle crew from a colony's crew pool back into its population, and the lowered starting pools.</summary>
[TestFixture]
[NonParallelizable]
public class CrewDischargeTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;
    Entity _ecn = null!;

    static (Game game, Entity faction) Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        return (created.game, created.faction);
    }

    static string BodyName(Entity c) => c.TryGetDataBlob<ColonyInfoDB>(out var ci) ? ci.PlanetEntity.TryGetDataBlob<NameDB>(out var pn) ? pn.DefaultName : "" : "";
    static string Name(Entity e) => e.TryGetDataBlob<NameDB>(out var en) ? en.DefaultName : "";
    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();

    [SetUp]
    public void SetUp()
    {
        (_game, _player) = Start("Pulsar4x.Scenario.WarpTechStart");
        _game.Settings.EnforceSingleThread = true;
        _earth = Colonies().Single(c => c.FactionOwnerID == _player.Id && BodyName(c) == "Earth");
        _ecn = Colonies().Single(c => Name(c) == "Euro Consortium");
    }

    ColonyCrewPoolDB Pool => ColonyCrewPoolDB.Of(_earth);
    ColonyInfoDB Info => _earth.TryGetDataBlob<ColonyInfoDB>(out var ei) ? ei : throw new KeyNotFoundException();
    int Human => Info.Population.Keys.First();
    CommandResult Discharge(Entity colony, long count) => new CommandTranslator(_game).Translate(_player, colony, new DischargeCrewCommand(colony.Id, count));

    void SetPool(params (int species, long count)[] rows)
    {
        Pool.Trained.Clear();
        foreach (var (species, count) in rows)
            Pool.Add(species, count);
    }

    [Test]
    public void Discharge_Partial_ReturnsEachSpeciesInTakeOrder()
    {
        int human = Human;
        int other = human + 1000; // a second species bucket in the pool
        SetPool((human, 6), (other, 10));
        long humanBefore = Info.Population[human];
        Info.Population.TryGetValue(other, out long otherBefore);

        var result = Discharge(_earth, 7);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        // Take order: largest species first, so 7 come from the other species.
        Assert.That(Pool.Trained[other], Is.EqualTo(3));
        Assert.That(Pool.Trained[human], Is.EqualTo(6));
        Assert.That(Pool.Total, Is.EqualTo(9));
        Assert.That(Info.Population[human], Is.EqualTo(humanBefore));
        Info.Population.TryGetValue(other, out long otherAfter);
        Assert.That(otherAfter, Is.EqualTo(otherBefore + 7));
    }

    [Test]
    public void Discharge_AcrossSpecies_SplitsLikeTake()
    {
        int human = Human;
        int other = human + 1000;
        SetPool((human, 6), (other, 10));
        long humanBefore = Info.Population[human];
        Info.Population.TryGetValue(other, out long otherBefore);

        Assert.That(Discharge(_earth, 12).Accepted, Is.True);

        // 10 from the larger species, then 2 from the smaller.
        Assert.That(Pool.Trained.ContainsKey(other), Is.False);
        Assert.That(Pool.Trained[human], Is.EqualTo(4));
        Assert.That(Info.Population[human], Is.EqualTo(humanBefore + 2));
        Info.Population.TryGetValue(other, out long otherAfter);
        Assert.That(otherAfter, Is.EqualTo(otherBefore + 10));
    }

    [Test]
    public void Discharge_All_AndCountAbovePool_EmptyThePool()
    {
        int human = Human;
        SetPool((human, 10));
        long before = Info.Population[human];
        Assert.That(Discharge(_earth, -1).Accepted, Is.True);
        Assert.That(Pool.Total, Is.EqualTo(0));
        Assert.That(Info.Population[human], Is.EqualTo(before + 10));

        SetPool((human, 4));
        Assert.That(Discharge(_earth, 50).Accepted, Is.True, "a count above the pool discharges the whole pool");
        Assert.That(Pool.Total, Is.EqualTo(0));
        Assert.That(Info.Population[human], Is.EqualTo(before + 14));
    }

    [Test]
    public void Discharge_DropsTheCrewFromThePayrollAtOnce()
    {
        int human = Human;
        SetPool((human, 10));
        long payrollBefore = FactionSpending.CrewOnPayroll(_game, _player.Id);
        decimal wage = FactionSpending.WagePerDay(_game, _player.Id);

        Assert.That(Discharge(_earth, 6).Accepted, Is.True);

        long payrollAfter = FactionSpending.CrewOnPayroll(_game, _player.Id);
        Assert.That(payrollAfter, Is.EqualTo(payrollBefore - 6));
        Assert.That(payrollAfter * wage, Is.EqualTo((payrollBefore - 6) * wage));
    }

    [Test]
    public void Discharge_LeavesTheMarketReserveAsACap()
    {
        int human = Human;
        SetPool((human, 10));
        Assert.That(CrewMarket.TryList(_earth, true, 8, null), Is.Null);
        Assert.That(Discharge(_earth, 5).Accepted, Is.True);
        Assert.That(Pool.Total, Is.EqualTo(5));
        Assert.That(Pool.Reserve, Is.EqualTo(8), "reserve stays a cap");
        Assert.That(CrewMarket.Available(_earth, human), Is.EqualTo(0), "nothing is sold while the pool is below the reserve");
    }

    [Test]
    public void Discharge_RejectsBadCounts_EmptyPool_AndOtherFactionsColonies()
    {
        int human = Human;
        SetPool((human, 10));
        long before = Info.Population[human];

        Assert.That(Discharge(_earth, 0).Accepted, Is.False);
        Assert.That(Discharge(_earth, -2).Accepted, Is.False);
        Assert.That(Pool.Total, Is.EqualTo(10));
        Assert.That(Info.Population[human], Is.EqualTo(before));

        long npcBefore = ColonyCrewPoolDB.Of(_ecn).Total;
        var wrong = Discharge(_ecn, 1);
        Assert.That(wrong.Accepted, Is.False);
        Assert.That(wrong.RejectionReason, Is.EqualTo("The colony is not yours."));
        Assert.That(ColonyCrewPoolDB.Of(_ecn).Total, Is.EqualTo(npcBefore));

        SetPool();
        var empty = Discharge(_earth, 1);
        Assert.That(empty.Accepted, Is.False);
        Assert.That(empty.RejectionReason, Is.EqualTo("The colony's crew pool is empty."));
        Assert.That(Discharge(_earth, -1).Accepted, Is.False);
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void StartingCrewPool_IsTenForThePlayer_AndTwoHundredForTheBlocs(string scenario)
    {
        var (game, player) = Start(scenario);
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => BodyName(c) == "Earth").ToList();
        var company = colonies.Single(c => c.FactionOwnerID == player.Id);
        Assert.That(ColonyCrewPoolDB.Of(company).Total, Is.EqualTo(10));
        var blocs = colonies.Where(c => c.FactionOwnerID != player.Id).ToList();
        Assert.That(blocs, Has.Count.EqualTo(3));
        foreach (var bloc in blocs)
            Assert.That(ColonyCrewPoolDB.Of(bloc).Total, Is.EqualTo(200), Name(bloc));
    }
}
