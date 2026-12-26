using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Start colonies fill every city-hall chair. An NPC colony also starts with an industry head and a market head, one
/// person per post; a player colony, in every start, starts with both seats empty and two unassigned civilians to appoint.
/// A monthly auto-hire back-fills an empty NPC industry seat; a player faction never auto-hires.
/// Colonies founded in play are not pre-seated (see CivilianRecruitmentTests).
/// </summary>
[TestFixture]
[NonParallelizable]
public class IndustrySeatStartTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    static Game Start(string? scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(paths, "United Earth Corp", "UEC", catalog.Species.First().Id, catalog.Colonies.First().Id,
            systems.First().Id, systems.First().StartingBodies.First().Id, systems.Select(s => s.Id).ToList(), 10, 12345678, 100_000_000, true, "", "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        result!.Value.game.Settings.EnforceSingleThread = true;
        return result.Value.game;
    }

    static List<Entity> Colonies(Game game) =>
        game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();

    static Entity Named(Game game, string name) =>
        Colonies(game).Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    static bool IsPlayer(Game game, Entity colony)
        => (game.Factions.Values.Single(f => f.Id == colony.FactionOwnerID).TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "United Earth Corp";

    static void AssertHeadNotChair(Entity colony)
    {
        Assert.That(IndustrySeat.TryGetHead(colony, out var head), Is.True, (colony.TryGetDataBlob<NameDB>(out var colonyNameDB) ? colonyNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName);
        Assert.That(head.TryGetDataBlob<CommanderDB>(out var db), Is.True);
        Assert.That(db!.Type, Is.EqualTo(Pulsar4X.DataStructures.CommanderTypes.Civilian));
        Assert.That(db.AssignedTo, Is.EqualTo(colony.Id));
        if (colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
            Assert.That(admin.CommanderSeats.Select(s => s.CommanderID), Does.Not.Contain(head.Id), "the head is not in a city-hall chair");
    }

    /// <summary>
    /// The first monthly refresh also auto-hires a commander into an empty start-lab chair
    /// (NPC labs: start labs have only the old Scientist team until then). Americas Compact's
    /// pool is size 1 while free civilians stay under 1,000,000, so that hire empties the pool.
    /// A second refresh rolls a new candidate now that posts are filled, the same as the next month.
    /// </summary>
    static void RefreshWithStandingCandidates(Entity colony)
    {
        Recruitment.Refresh(colony, colony.StarSysDateTime);
        if (!colony.TryGetDataBlob<CandidatePoolDB>(out var candidatePoolDB)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        if (candidatePoolDB.Candidates.Count == 0)
            Recruitment.Refresh(colony, colony.StarSysDateTime);
    }

    // A player start colony: chairs filled, no industry or market head, and spare civilians to appoint.
    static void AssertPlayerStart(Entity colony)
    {
        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        string name = nameDB.DefaultName;
        Assert.That(IndustrySeat.HasHead(colony), Is.False, name + ": no industry head at the start");
        Assert.That(MarketSeat.HasHead(colony), Is.False, name + ": no market head at the start");
        if (colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
        {
            foreach (var seat in admin.CommanderSeats)
                Assert.That(seat.CommanderID, Is.GreaterThanOrEqualTo(0), name + " chair is filled");
        }
        Assert.That(SpareCivilians(colony.GetFactionOwner).Count, Is.GreaterThanOrEqualTo(2), name + ": someone to appoint");
    }

    static List<Entity> SpareCivilians(Entity faction)
        => (faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Commanders
            .Where(c => c.TryGetDataBlob<CommanderDB>(out var db) && db.Type == Pulsar4X.DataStructures.CommanderTypes.Civilian && db.AssignedTo < 0)
            .ToList();

    static void AssertStartingPostsFilled(Entity colony)
    {
        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        string name = nameDB.DefaultName;
        AssertHeadNotChair(colony);
        Assert.That(MarketSeat.TryGetHead(colony, out var market), Is.True, name + " market head");
        if (!market.TryGetDataBlob<CommanderDB>(out var marketDb)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(marketDb.Type, Is.EqualTo(Pulsar4X.DataStructures.CommanderTypes.Civilian));
        Assert.That(marketDb.AssignedTo, Is.EqualTo(colony.Id));
        Assert.That(marketDb.PortraitSeed, Is.Not.EqualTo(0), name + " market portrait");
        Assert.That(IndustrySeat.TryGetHead(colony, out var industry), Is.True);
        if (!industry.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(commanderDB.PortraitSeed, Is.Not.EqualTo(0), name + " industry portrait");

        var ids = new List<int> { industry.Id, market.Id };
        if (colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
        {
            foreach (var seat in admin.CommanderSeats)
            {
                Assert.That(seat.CommanderID, Is.GreaterThanOrEqualTo(0), name + " chair is filled");
                ids.Add(seat.CommanderID);
            }
        }
        Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count), name + ": each post is a different person");
    }

    // ----- scenario starts -----

    [Test]
    public void WarpStart_PlayerEarthAndMarsOutpost_HaveStartingPosts()
    {
        var game = Start(WarpTechStart);

        var earth = Named(game, "Earth HQ");
        var mars = Named(game, "Mars HQ");
        Assert.That(IsPlayer(game, earth), Is.True);
        Assert.That(IsPlayer(game, mars), Is.True);
        AssertPlayerStart(earth);
        AssertPlayerStart(mars);
    }

    [Test]
    public void WarpStart_EveryNpcColony_StartsWithAHead()
    {
        var game = Start(WarpTechStart);
        var npc = new[] { "Luna Concord", "Ceres Depot", "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" };

        foreach (var name in npc)
        {
            var colony = Named(game, name);
            Assert.That(IsPlayer(game, colony), Is.False, name);
            AssertStartingPostsFilled(colony);
        }
    }

    [Test]
    public void CeresDepot_HeadAndChairHolder_AreTwoPeople()
    {
        var game = Start(WarpTechStart);
        var ceres = Named(game, "Ceres Depot");

        AssertStartingPostsFilled(ceres);
        if (!ceres.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        int chair = adminSpaceDB.CommanderSeats.Single(s => s.SeatType >= AdminLevel.Colony).CommanderID;
        Assert.That(IndustrySeat.HeadId(ceres), Is.Not.EqualTo(chair));
        Assert.That(MarketSeat.HeadId(ceres), Is.Not.EqualTo(chair));
    }

    [TestCase(EarlyTech)]
    [TestCase(null)] // the default start is Early Tech
    public void EarlyStart_PlayerEarthAndTheBlocs_HaveStartingPosts(string? scenario)
    {
        var game = Start(scenario);

        var earth = Named(game, "Earth HQ");
        Assert.That(IsPlayer(game, earth), Is.True);
        AssertPlayerStart(earth);
        foreach (var name in new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })
            AssertStartingPostsFilled(Named(game, name));
    }

    [Test]
    public void EveryColony_InEveryStart_FollowsTheRule()
    {
        foreach (var scenario in new string?[] { EarlyTech, WarpTechStart })
        {
            var game = Start(scenario);
            foreach (var colony in Colonies(game))
            {
                if (IsPlayer(game, colony))
                    AssertPlayerStart(colony);
                else
                    AssertStartingPostsFilled(colony);
            }
        }
    }

    // ----- day one -----

    // The first job on this colony that a head would chain: a line, a design it accepts, and an input short in stock that some line here makes.
    static bool TryFindChainableJob(Entity colony, out string lineId, out string designId)
    {
        lineId = designId = "";
        if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var stock)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var (id, line) in industry.ProductionLines)
        {
            foreach (var design in info.IndustryDesigns.Values)
            {
                if (!IndustryTools.LineAccepts(line, design) || design.ResourceCosts.Count == 0)
                    continue;
                foreach (var (inputId, need) in design.ResourceCosts)
                {
                    var item = info.Data.CargoGoods.GetAny(inputId) ?? (info.IndustryDesigns.TryGetValue(inputId, out var d) ? (ICargoable)d : null);
                    if (item is not IConstructableDesign made || !industry.ProductionLines.Values.Any(l => IndustryTools.LineAccepts(l, made)))
                        continue; // raw, or a part this colony has no line for (it is bought, not chained)
                    long have = stock.GetUnitsStoredByDesign(item, false);
                    if (have > 0)
                        stock.RemoveUnitsByDesign(item, have); // make the input short
                    (lineId, designId) = (id, design.UniqueID);
                    return true;
                }
            }
        }
        return false;
    }

    static int JobCount(Entity colony)
        => (colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines.Values.Sum(l => l.Jobs.Count);

    static int QueueAndCount(Game game, Entity colony, string lineId, string designId)
    {
        int before = JobCount(colony);
        var result = new CommandTranslator(game).Translate(colony.GetFactionOwner, colony,
            new QueueIndustryJobCommand(colony.Id, lineId, designId, 1, false, false));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        return JobCount(colony) - before;
    }

    [Test]
    public void EarlyStart_PlayerEarth_ChainsOnDayOne()
    {
        var game = Start(EarlyTech);
        var earth = Named(game, "Earth HQ");
        Assert.That(TryFindChainableJob(earth, out var line, out var design), Is.True, "a chainable job on Earth");

        Assert.That(QueueAndCount(game, earth, line, design), Is.EqualTo(1), "no head at the start: nothing is chained");
        IndustrySeat.Seat(earth, SpareCivilians(earth.GetFactionOwner).First(), earth.StarSysDateTime);
        Assert.That(QueueAndCount(game, earth, line, design), Is.GreaterThan(1), "a head is seated: feeders are chained");
    }

    [Test]
    public void WarpStart_PlayerEarth_ChainsOnDayOne()
    {
        var game = Start(WarpTechStart);
        var earth = Named(game, "Earth HQ");
        Assert.That(TryFindChainableJob(earth, out var line, out var design), Is.True, "a chainable job on Earth");

        Assert.That(QueueAndCount(game, earth, line, design), Is.EqualTo(1), "no head at the start: nothing is chained");
        IndustrySeat.Seat(earth, SpareCivilians(earth.GetFactionOwner).First(), earth.StarSysDateTime);
        Assert.That(QueueAndCount(game, earth, line, design), Is.GreaterThan(1), "a head is seated: feeders are chained");
    }

    // ----- the blueprint rule -----

    [Test]
    public void Blueprint_SeatsHeadsOnAnNpcOnly()
    {
        Assert.That(new ColonyBlueprint { OwnerFaction = "Some Co." }.ShouldSeatHeads(), Is.True);
        Assert.That(new ColonyBlueprint().ShouldSeatHeads(), Is.False, "a player colony starts without heads");
    }

    // ----- back-fill -----

    [Test]
    public void AutoHire_BackFillsAnEmptyNpcSeat_WithoutTouchingTheChair()
    {
        var game = Start(WarpTechStart);
        var bloc = Named(game, "Americas Compact");
        RefreshWithStandingCandidates(bloc); // fills the empty lab chair, then leaves a standing candidate
        int oldHead = IndustrySeat.HeadId(bloc);
        if (!bloc.TryGetDataBlob<AdminSpaceDB>(out var blocAdminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        int chairBefore = blocAdminSpaceDB.CommanderSeats.Single(s => s.SeatType >= AdminLevel.Colony).CommanderID;
        Assert.That(chairBefore, Is.GreaterThanOrEqualTo(0));
        IndustrySeat.Unseat(bloc, bloc.StarSysDateTime);
        Assert.That(IndustrySeat.HasHead(bloc), Is.False);
        if (!bloc.TryGetDataBlob<CandidatePoolDB>(out var blocCandidatePoolDB)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        Assert.That(blocCandidatePoolDB.Candidates, Is.Not.Empty);
        if (!bloc.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        long popBefore = colonyInfoDB.Population.Values.Sum();

        Recruitment.AutoHire(bloc);

        Assert.That(IndustrySeat.HasHead(bloc), Is.True, "the monthly auto-hire fills the vacancy");
        Assert.That(IndustrySeat.HeadId(bloc), Is.Not.EqualTo(oldHead), "a fresh hire, not the person who left");
        Assert.That(IndustrySeat.HeadId(bloc), Is.Not.EqualTo(chairBefore));
        if (!bloc.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(adminSpaceDB.CommanderSeats.Single(s => s.SeatType >= AdminLevel.Colony).CommanderID, Is.EqualTo(chairBefore));
        AssertHeadNotChair(bloc);
        if (!bloc.TryGetDataBlob<ColonyInfoDB>(out var blocColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(blocColonyInfoDB.Population.Values.Sum(), Is.EqualTo(popBefore - 1), "a hire takes one civilian");
    }

    [Test]
    public void AutoHire_LeavesAFilledSeatAlone()
    {
        var game = Start(WarpTechStart);
        var bloc = Named(game, "Americas Compact");
        int head = IndustrySeat.HeadId(bloc);
        Recruitment.Refresh(bloc, bloc.StarSysDateTime);

        Recruitment.AutoHire(bloc);

        Assert.That(IndustrySeat.HeadId(bloc), Is.EqualTo(head));
    }

    [Test]
    public void AutoHire_NeverSeatsAPlayerColony()
    {
        var game = Start(EarlyTech);
        var earth = Named(game, "Earth HQ");
        Assert.That(IndustrySeat.HasHead(earth), Is.False);
        Recruitment.Refresh(earth, earth.StarSysDateTime);

        Recruitment.AutoHire(earth);

        Assert.That(IndustrySeat.HasHead(earth), Is.False, "a player seats their own head");
    }

    // ----- the log -----

    [Test]
    public void QueuingAJob_WritesASensibleIndustryLine_NotNewJob()
    {
        var game = Start(EarlyTech);
        var earth = Named(game, "Earth HQ");
        Assert.That(TryFindChainableJob(earth, out var line, out var design), Is.True);
        QueueAndCount(game, earth, line, design);

        if (!earth.TryGetDataBlob<GameEngine.Engine.Orders.ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(GameEngine.Engine.Orders.ShipLogDB));
        var lines = shipLogDB.Entries.Select(e => e.Text).ToList();
        Assert.That(lines, Has.None.EqualTo("Industry: NewJob."));
        Assert.That(lines.Last(), Does.StartWith("Industry: queued 1 ").And.Contain(" on ").And.EndWith("."));
    }

    [Test]
    public void DestroyedHead_ThenAutoHire_BackFillsTheNpcSeat()
    {
        var game = Start(WarpTechStart);
        var bloc = Named(game, "Americas Compact");
        RefreshWithStandingCandidates(bloc);
        Assert.That(IndustrySeat.TryGetHead(bloc, out var head), Is.True);
        int oldId = head.Id;
        if (!bloc.TryGetDataBlob<CandidatePoolDB>(out var candidatePoolDB)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        Assert.That(candidatePoolDB.Candidates, Is.Not.Empty);

        CommanderFactory.DestroyCommander(head);
        Assert.That(IndustrySeat.HasHead(bloc), Is.False, "a dead head leaves the seat empty");

        Recruitment.AutoHire(bloc);

        Assert.That(IndustrySeat.HasHead(bloc), Is.True, "the monthly auto-hire refills it");
        Assert.That(IndustrySeat.HeadId(bloc), Is.Not.EqualTo(oldId));
        AssertHeadNotChair(bloc);
    }

    [Test]
    public void ADanglingHeadId_ThenAutoHire_BackFillsTheNpcSeat()
    {
        var game = Start(WarpTechStart);
        var bloc = Named(game, "Americas Compact");
        RefreshWithStandingCandidates(bloc);
        IndustrySeat.Of(bloc).HeadId = 987_654_321;
        Assert.That(IndustrySeat.HasHead(bloc), Is.False);

        Recruitment.AutoHire(bloc);

        Assert.That(IndustrySeat.HasHead(bloc), Is.True);
        AssertHeadNotChair(bloc);
    }
}
