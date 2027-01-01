using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Technology;
using EngineHireRole = Pulsar4X.People.HireRole;
using ApiHireRole = Pulsar4X.Api.HireRole;

namespace Pulsar4X.Tests;

/// <summary>Recruitment phase 2: hiring administrators and lab technicians from other factions' pools.</summary>
[TestFixture]
public class CrossFactionHiringTests
{
    static Game NewGame(int seed)
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false, MasterSeed = seed }, store);
        game.Settings.EnforceSingleThread = true;
        foreach (var sys in game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
        return game;
    }

    /// <summary>A colony of <paramref name="faction"/> on a planet in a system of its own.</summary>
    static Entity ColonyOf(Entity faction, long population, string name)
    {
        var game = faction.Manager!.Game;
        var system = new StarSystem();
        system.Initialize(game, name + "-system", -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);
        var planet = Entity.Create();
        system.AddEntity(planet, new List<BaseDataBlob>
        {
            new NameDB(name + " Prime"),
            new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero },
            MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
            new PositionDB(0, 0, 0),
        });
        var species = Entity.Create(faction.Id);
        system.AddEntity(species, new List<BaseDataBlob> { new NameDB("Human") });
        return ColonyFactory.CreateColony(faction, species, planet, population);
    }

    static FactionInfoDB Info(Entity faction)
        => faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    static CandidatePoolDB Pool(Entity colony)
        => colony.TryGetDataBlob<CandidatePoolDB>(out var pool) ? pool : throw new KeyNotFoundException(nameof(CandidatePoolDB));

    static long Pop(Entity colony)
        => (colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population.Values.Sum();

    static decimal Funds(Entity faction) => Info(faction).Money.GetCurrentFunds();

    static void Give(Entity faction, decimal amount)
        => Info(faction).Money.AddIncome(new DateTime(2050, 1, 1), TransactionCategory.InitialInvestment, "Start", amount);

    /// <summary>Rolls the home colony's pool and ages every candidate past the 6-month wait.</summary>
    static List<Candidate> RollAndAge(Entity home, int months = 7)
    {
        Recruitment.Refresh(home, home.StarSysDateTime);
        foreach (var candidate in Pool(home).Candidates)
            candidate.JoinedOn = home.StarSysDateTime.AddMonths(-months);
        return Pool(home).Candidates.ToList();
    }

    static void AddChair(Entity colony)
    {
        if (!colony.TryGetDataBlob<AdminSpaceDB>(out var space))
        {
            space = new AdminSpaceDB();
            colony.SetDataBlob(space);
        }
        space.CommanderSeats.Add(new AdminSpaceAbilityState(AdminLevel.Colony, "Colony Admin"));
    }

    static Entity AddLab(Entity colony)
    {
        var lab = Entity.Create(colony.FactionOwnerID);
        colony.Manager!.AddEntity(lab, new List<BaseDataBlob>
        {
            new ResearcherDB(new StubLabDesign()) { LocationId = colony.Id },
            new ActionQueueDB(),
        });
        return lab;
    }

    static int LabScientist(Entity lab)
        => lab.TryGetDataBlob<ResearcherDB>(out var researcher) ? researcher.ScientistId : throw new KeyNotFoundException(nameof(ResearcherDB));

    /// <summary>A home faction with a big colony, and a hirer that knows it, with a colony and money.</summary>
    static (Entity home, Entity homeColony, Entity hirer, Entity hirerColony) Pair(Game game, FactionStance? homeTowardHirer,
        FactionStance hirerTowardHome = FactionStance.Friendly, decimal money = 10_000_000m)
    {
        var home = FactionFactory.CreateFaction(game, "Home");
        var homeColony = ColonyOf(home, 1_000_000, "Home");
        var hirer = FactionFactory.CreateFaction(game, "Hirer");
        var hirerColony = ColonyOf(hirer, 1_000_000, "Hirer");
        if (homeTowardHirer is FactionStance stance)
            Info(home).Stances[hirer.Id] = stance;
        Info(hirer).Stances[home.Id] = hirerTowardHome;
        Give(hirer, money);
        return (home, homeColony, hirer, hirerColony);
    }

    // Eligibility.

    [Test]
    public void ACandidate_CanBeHiredAbroad_AtSixMonths_NotADayBefore()
    {
        var game = NewGame(101);
        var (_, homeColony, hirer, _) = Pair(game, FactionStance.Friendly);
        Recruitment.Refresh(homeColony, homeColony.StarSysDateTime);
        var candidate = Pool(homeColony).Candidates[0];
        var now = homeColony.StarSysDateTime;

        candidate.JoinedOn = now.AddMonths(-6).AddDays(1);
        Assert.That(Recruitment.ForeignCandidates(hirer).Select(c => c.candidate), Does.Not.Contain(candidate));
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out _, out _),
            Does.StartWith(candidate.Name + " can be hired by another faction from"));

        candidate.JoinedOn = now.AddMonths(-6);
        Assert.That(Recruitment.ForeignCandidates(hirer).Select(c => c.candidate), Does.Contain(candidate));
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out var admin, out _), Is.Null);
        Assert.That(admin, Is.Not.Null);
    }

    // Fees, by the home faction's stance toward the hirer only.

    [TestCase(FactionStance.Friendly, 250_000)]
    [TestCase(FactionStance.Allied, 250_000)]
    [TestCase(FactionStance.Neutral, 375_000)]
    public void TheFee_FollowsTheHomeFactionsStance_AndMovesToTheHomeFaction(FactionStance stance, int fee)
    {
        var game = NewGame(102);
        var (home, homeColony, hirer, _) = Pair(game, stance);
        var candidate = RollAndAge(homeColony)[0];
        decimal hirerBefore = Funds(hirer), homeBefore = Funds(home);
        long popBefore = Pop(homeColony);

        Assert.That(Recruitment.ForeignCandidates(hirer).Single(c => c.candidate == candidate).fee, Is.EqualTo((decimal)fee));
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out _, out _), Is.Null);

        Assert.That(Funds(hirer), Is.EqualTo(hirerBefore - fee));
        Assert.That(Funds(home), Is.EqualTo(homeBefore + fee));
        Assert.That(Info(hirer).Money.GetTransactionsByCategory(TransactionCategory.Recruitment).Single().Amount, Is.EqualTo(-(decimal)fee));
        Assert.That(Info(home).Money.GetTransactionsByCategory(TransactionCategory.Recruitment).Single().Amount, Is.EqualTo((decimal)fee));
        Assert.That(Pop(homeColony), Is.EqualTo(popBefore - 1), "one person leaves the home colony");
        Assert.That(Pool(homeColony).Candidates, Does.Not.Contain(candidate));
    }

    [TestCase(FactionStance.Hostile)]
    [TestCase(null)]
    public void AHostileOrUnsetHomeStance_IsRefused(FactionStance? stance)
    {
        var game = NewGame(103);
        var (home, homeColony, hirer, _) = Pair(game, stance);
        var candidate = RollAndAge(homeColony)[0];
        decimal hirerBefore = Funds(hirer);
        long popBefore = Pop(homeColony);

        Assert.That(Recruitment.ForeignCandidates(hirer), Is.Empty);
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out _, out _),
            Does.Contain("will not let us hire"));
        Assert.That(Funds(hirer), Is.EqualTo(hirerBefore));
        Assert.That(Funds(home), Is.Zero);
        Assert.That(Pop(homeColony), Is.EqualTo(popBefore));
    }

    [TestCase(FactionStance.Friendly, FactionStance.Hostile, 250_000)]
    [TestCase(FactionStance.Neutral, FactionStance.Allied, 375_000)]
    [TestCase(FactionStance.Hostile, FactionStance.Allied, -1)]
    public void TheHirersStanceTowardTheHome_DoesNotSetTheFee(FactionStance homeTowardHirer, FactionStance hirerTowardHome, int fee)
    {
        var game = NewGame(104);
        var (home, homeColony, hirer, _) = Pair(game, homeTowardHirer, hirerTowardHome);
        var candidate = RollAndAge(homeColony)[0];

        string? reason = Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out _, out _);
        if (fee < 0)
            Assert.That(reason, Is.Not.Null);
        else
        {
            Assert.That(reason, Is.Null);
            Assert.That(Funds(home), Is.EqualTo((decimal)fee));
        }
    }

    [Test]
    public void AFeeTheHirerCannotPay_IsRefused_AndNothingMoves()
    {
        var game = NewGame(105);
        var (home, homeColony, hirer, _) = Pair(game, FactionStance.Friendly, money: 100_000m);
        var candidate = RollAndAge(homeColony)[0];
        long popBefore = Pop(homeColony);

        var listed = Recruitment.ForeignCandidates(hirer).Single(c => c.candidate == candidate);
        Assert.That(Recruitment.ForeignRefusal(hirer, listed.colony, listed.fee), Does.StartWith("The fee is 250,000 cr."), "listed, but refused");
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out var admin, out _),
            Does.StartWith("The fee is 250,000 cr."));
        Assert.That(admin, Is.Null);
        Assert.That(Funds(hirer), Is.EqualTo(100_000m));
        Assert.That(Funds(home), Is.Zero);
        Assert.That(Pop(homeColony), Is.EqualTo(popBefore));
        Assert.That(Pool(homeColony).Candidates, Does.Contain(candidate));
    }

    [Test]
    public void AnUnknownFaction_IsHidden_AndItsCandidatesCannotBeHired()
    {
        var game = NewGame(106);
        var (home, homeColony, hirer, _) = Pair(game, FactionStance.Friendly);
        Info(hirer).Stances.Remove(home.Id); // neither side has dealt with the other, and we hold no contact
        Info(home).Stances.Remove(hirer.Id);
        var candidate = RollAndAge(homeColony)[0];

        Assert.That(Recruitment.Knows(hirer, home.Id), Is.False);
        Assert.That(Recruitment.ForeignCandidates(hirer), Is.Empty);
        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out _, out _), Does.StartWith("We do not know"));

        Info(home).Stances[hirer.Id] = FactionStance.Friendly; // the other side's stance alone does not (FactionKnowledge, answer A1)
        Assert.That(Recruitment.ForeignCandidates(hirer), Is.Empty);
        Info(home).Grants[hirer.Id] = FactionGrants.Trade;
        Assert.That(Recruitment.ForeignCandidates(hirer).Select(c => c.candidate), Does.Contain(candidate), "known through a grant from the home faction");
    }

    // Administrators and lab technicians.

    [Test]
    public void AForeignAdministrator_JoinsTheHirerUnassigned()
    {
        var game = NewGame(107);
        var (_, homeColony, hirer, _) = Pair(game, FactionStance.Friendly);
        var candidate = RollAndAge(homeColony)[0];

        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.Administrator, out var admin, out _), Is.Null);

        if (!admin!.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(admin.FactionOwnerID, Is.EqualTo(hirer.Id));
        Assert.That((db.Type, db.Name, db.AssignedTo), Is.EqualTo((CommanderTypes.Civilian, candidate.Name, -1)));
        Assert.That(Info(hirer).Commanders, Does.Contain(admin));
    }

    [Test]
    public void AForeignLabTechnician_LivesAtTheHirersColonyWithAnEmptyLab_AndTakesIt()
    {
        var game = NewGame(108);
        var (_, homeColony, hirer, bigColony) = Pair(game, FactionStance.Friendly);
        var small = ColonyOf(hirer, 2_000, "Small");
        var lab = AddLab(small);
        var candidate = RollAndAge(homeColony)[0];

        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.LabTechnician, out _, out var scientist), Is.Null);

        if (!small.TryGetDataBlob<TeamsHousedDB>(out var smallTeams)) throw new KeyNotFoundException(nameof(TeamsHousedDB));
        Assert.That(smallTeams.TeamsByType[TeamTypes.Science], Does.Contain(scientist));
        if (homeColony.TryGetDataBlob<TeamsHousedDB>(out var homeTeams) && homeTeams.TeamsByType.TryGetValue(TeamTypes.Science, out var homeScience))
            Assert.That(homeScience, Does.Not.Contain(scientist), "not housed abroad");
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(LabScientist(lab), out var seated), Is.True, "the empty lab took them");
        Assert.That(seated.FactionOwnerID, Is.EqualTo(hirer.Id));
        Assert.That(Recruitment.LabHome(hirer), Is.EqualTo(bigColony), "with the lab taken, the largest colony is next");
    }

    [Test]
    public void AForeignLabTechnician_WithNoEmptyLab_LivesAtTheHirersLargestColony()
    {
        var game = NewGame(109);
        var (_, homeColony, hirer, bigColony) = Pair(game, FactionStance.Friendly);
        ColonyOf(hirer, 2_000, "Small");
        var candidate = RollAndAge(homeColony)[0];

        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.LabTechnician, out _, out var scientist), Is.Null);

        if (!bigColony.TryGetDataBlob<TeamsHousedDB>(out var teams)) throw new KeyNotFoundException(nameof(TeamsHousedDB));
        Assert.That(teams.TeamsByType[TeamTypes.Science], Does.Contain(scientist));
    }

    [Test]
    public void AForeignLabTechnician_ForAHirerWithNoColony_IsRefused()
    {
        var game = NewGame(110);
        var home = FactionFactory.CreateFaction(game, "Home");
        var homeColony = ColonyOf(home, 1_000_000, "Home");
        var hirer = FactionFactory.CreateFaction(game, "Hirer");
        Info(home).Stances[hirer.Id] = FactionStance.Friendly;
        Info(hirer).Stances[home.Id] = FactionStance.Friendly;
        Give(hirer, 10_000_000m);
        var candidate = RollAndAge(homeColony)[0];
        long popBefore = Pop(homeColony);

        Assert.That(Recruitment.Hire(hirer, homeColony, candidate.Id, EngineHireRole.LabTechnician, out _, out _),
            Is.EqualTo("We have no colony to house a lab technician."));
        Assert.That(Pop(homeColony), Is.EqualTo(popBefore));
        Assert.That(Funds(hirer), Is.EqualTo(10_000_000m));
    }

    // NPC hiring from abroad.

    [Test]
    public void AnNpc_WithAnEmptyChair_AndAnEmptyOwnPool_HiresTheCheapestForeignCandidate()
    {
        var game = NewGame(111);
        var neutral = FactionFactory.CreateFaction(game, "Neutral");
        var neutralColony = ColonyOf(neutral, 1_000_000, "Neutral");
        var friendly = FactionFactory.CreateFaction(game, "Friendly");
        var friendlyColony = ColonyOf(friendly, 1_000_000, "Friendly");
        var npc = FactionFactory.CreateFaction(game, "Npc");
        var outpost = ColonyOf(npc, 400, "Outpost"); // under 500 free civilians: its own pool is empty
        Info(npc).AutoHires = true;
        Info(neutral).Stances[npc.Id] = FactionStance.Neutral;
        Info(friendly).Stances[npc.Id] = FactionStance.Friendly;
        Info(npc).Stances[neutral.Id] = FactionStance.Friendly;
        Info(npc).Stances[friendly.Id] = FactionStance.Friendly;
        Give(npc, 10_000_000m);
        RollAndAge(neutralColony);
        var friendlyCandidates = RollAndAge(friendlyColony);
        AddChair(outpost);

        Recruitment.Refresh(outpost, outpost.StarSysDateTime);
        Assert.That(Pool(outpost).Candidates, Is.Empty);
        Assert.That(Pool(outpost).ForeignHireDue, Is.True);
        Recruitment.HireAbroad(game);

        if (!outpost.TryGetDataBlob<AdminSpaceDB>(out var space)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        var seat = space.CommanderSeats.Single();
        Assert.That(seat.CommanderID, Is.GreaterThanOrEqualTo(0));
        var cheapestFirst = friendlyCandidates.OrderBy(c => c.Id).First();
        Assert.That(seat.Commander!.Name, Is.EqualTo(cheapestFirst.Name), "Friendly (250,000) before Neutral (375,000), then the lowest id");
        Assert.That(Funds(friendly), Is.EqualTo(Recruitment.FriendlyFee));
        Assert.That(Funds(neutral), Is.Zero);
        Assert.That(Pool(outpost).ForeignHireDue, Is.False);
    }

    [Test]
    public void AnNpc_BreaksAFeeTie_ByCandidateId_NotByFactionOrder()
    {
        var game = NewGame(112);
        var first = FactionFactory.CreateFaction(game, "First");
        var firstColony = ColonyOf(first, 1_000_000, "First");
        var second = FactionFactory.CreateFaction(game, "Second");
        var secondColony = ColonyOf(second, 1_000_000, "Second");
        var npc = FactionFactory.CreateFaction(game, "Npc");
        var outpost = ColonyOf(npc, 400, "Outpost");
        Info(npc).AutoHires = true;
        foreach (var home in new[] { first, second })
        {
            Info(home).Stances[npc.Id] = FactionStance.Friendly;
            Info(npc).Stances[home.Id] = FactionStance.Friendly;
        }
        Give(npc, 10_000_000m);
        // The second faction rolls first, so its candidates carry the lower ids.
        var secondCandidates = RollAndAge(secondColony);
        RollAndAge(firstColony);
        AddChair(outpost);

        Recruitment.Refresh(outpost, outpost.StarSysDateTime);
        Recruitment.HireAbroad(game);

        if (!outpost.TryGetDataBlob<AdminSpaceDB>(out var space)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(space.CommanderSeats.Single().Commander!.Name, Is.EqualTo(secondCandidates.OrderBy(c => c.Id).First().Name));
        Assert.That(Funds(second), Is.EqualTo(Recruitment.FriendlyFee));
        Assert.That(Funds(first), Is.Zero);
    }

    [Test]
    public void AnNpc_WithItsOwnCandidate_DoesNotHireAbroad()
    {
        var game = NewGame(113);
        var (home, homeColony, npc, npcColony) = Pair(game, FactionStance.Friendly);
        Info(npc).AutoHires = true;
        RollAndAge(homeColony);
        int homeCount = Pool(homeColony).Candidates.Count;
        AddChair(npcColony);

        Recruitment.Refresh(npcColony, npcColony.StarSysDateTime);
        Assert.That(Pool(npcColony).ForeignHireDue, Is.False, "its own pool filled the chair");
        Recruitment.HireAbroad(game);

        if (!npcColony.TryGetDataBlob<AdminSpaceDB>(out var space)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(space.CommanderSeats.Single().CommanderID, Is.GreaterThanOrEqualTo(0));
        Assert.That(Pool(homeColony).Candidates, Has.Count.EqualTo(homeCount));
        Assert.That(Funds(home), Is.Zero);
    }

    [Test]
    public void AnNpc_WithNoEmptyPost_OrNoMoney_DoesNotHireAbroad()
    {
        var game = NewGame(114);
        var (home, homeColony, npc, _) = Pair(game, FactionStance.Friendly, money: 0m);
        Info(npc).AutoHires = true;
        var noPost = ColonyOf(npc, 400, "NoPost");
        var poor = ColonyOf(npc, 400, "Poor");
        AddChair(poor);
        RollAndAge(homeColony);
        int homeCount = Pool(homeColony).Candidates.Count;

        Recruitment.Refresh(noPost, noPost.StarSysDateTime);
        Recruitment.Refresh(poor, poor.StarSysDateTime);
        Assert.That(Pool(noPost).ForeignHireDue, Is.False, "no empty post");
        Assert.That(Pool(poor).ForeignHireDue, Is.True);
        Recruitment.HireAbroad(game);

        if (!poor.TryGetDataBlob<AdminSpaceDB>(out var space)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(space.CommanderSeats.Single().CommanderID, Is.LessThan(0), "cannot pay the fee");
        Assert.That(Pool(homeColony).Candidates, Has.Count.EqualTo(homeCount));
        Assert.That(Funds(home), Is.Zero);
    }

    [Test]
    public void APlayer_NeverHiresAbroadByItself()
    {
        var game = NewGame(115);
        var (home, homeColony, player, _) = Pair(game, FactionStance.Friendly);
        var outpost = ColonyOf(player, 400, "Outpost");
        AddChair(outpost);
        RollAndAge(homeColony);

        Recruitment.Refresh(outpost, outpost.StarSysDateTime);
        Recruitment.HireAbroad(game);

        Assert.That(Pool(outpost).ForeignHireDue, Is.False);
        Assert.That(Funds(home), Is.Zero);
    }

    // Turnover.

    [Test]
    public void Turnover_SparesCandidatesYoungerThanTwelveMonths_ThenTurnsThemOver()
    {
        var game = NewGame(116);
        var faction = FactionFactory.CreateFaction(game, "Big");
        var colony = ColonyOf(faction, 8_000_000_000, "Big");
        var start = colony.StarSysDateTime;
        Recruitment.Refresh(colony, start);
        var first = Pool(colony).Candidates.Select(c => c.Id).ToList();
        Assert.That(first, Has.Count.EqualTo(5));

        var now = start;
        for (int month = 1; month <= 11; month++)
        {
            now = start.AddMonths(month);
            Recruitment.Refresh(colony, now);
            Assert.That(Pool(colony).LastRemoved, Is.Zero, "month " + month);
            Assert.That(Pool(colony).Candidates.Select(c => c.Id), Is.EqualTo(first), "month " + month);
        }

        bool turned = false;
        for (int month = 12; month <= 24 && !turned; month++)
        {
            Recruitment.Refresh(colony, start.AddMonths(month));
            Assert.That(Pool(colony).Candidates.Count, Is.InRange(1, 5));
            turned = Pool(colony).LastRemoved > 0;
        }
        Assert.That(turned, Is.True, "a candidate a year in the pool can be turned over");
    }

    [Test]
    public void APoolOverSize_StaysUntilItsCandidatesAge_ThenTrimsButLeavesOne()
    {
        var game = NewGame(117);
        var faction = FactionFactory.CreateFaction(game, "Shrinking");
        var colony = ColonyOf(faction, 8_000_000_000, "Shrinking");
        var start = colony.StarSysDateTime;
        Recruitment.Refresh(colony, start);
        Assert.That(Pool(colony).Candidates, Has.Count.EqualTo(5));

        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        info.Population[info.Population.Keys.First()] = 5_000; // pool size 1 now
        Recruitment.Refresh(colony, start.AddMonths(1));
        Assert.That(Pool(colony).Candidates, Has.Count.EqualTo(5), "all younger than 12 months");

        Recruitment.Refresh(colony, start.AddMonths(12));
        Assert.That(Pool(colony).Candidates, Has.Count.EqualTo(1));
    }

    [Test]
    public void ASmallColony_StillRollsOneCandidate_AndABigOneFive()
    {
        var game = NewGame(118);
        var faction = FactionFactory.CreateFaction(game, "Sizes");
        var cases = new (long population, int size)[] { (400, 0), (2_000, 1), (10_000, 2), (100_000, 3), (1_000_000, 4), (10_000_000, 5) };
        foreach (var (population, size) in cases)
        {
            var colony = ColonyOf(faction, population, "Size" + population);
            Recruitment.Refresh(colony, colony.StarSysDateTime);
            Assert.That(Pool(colony).Candidates, Has.Count.EqualTo(size), population.ToString());
        }
    }

    private sealed class StubLabDesign : IConstructableDesign
    {
        public ConstructableGuiHints GuiHints => ConstructableGuiHints.None;
        public string UniqueID => "stub-lab-design";
        public string Name => "Stub Lab";
        public bool IsValid => true;
        public Dictionary<string, long> ResourceCosts { get; } = new();
        public long IndustryPointCosts => 0;
        public double EnergyCost => 0;
        public string IndustryTypeID => "";
        public ushort OutputAmount => 1;
        public void OnConstructionComplete(Entity industryEntity, Pulsar4X.Storage.CargoStorageDB storage,
            string productionLine, IndustryJob batchJob, IConstructableDesign designInfo)
        { }
    }
}

/// <summary>Recruitment phase 2 through the API: the command path, the views and the pushes.</summary>
[TestFixture]
public class CrossFactionHiringApiTests : ApiTestBase
{
    Entity MakeColony(Entity faction, long pop)
    {
        var system = _game.Systems[0];
        var planet = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First();
        var species = Entity.Create(faction.Id);
        system.AddEntity(species, new List<BaseDataBlob> { new NameDB("Human") });
        return ColonyFactory.CreateColony(faction, species, planet, pop);
    }

    static FactionInfoDB Info(Entity faction)
        => faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    /// <summary>A Friendly home faction whose aged candidates the session can hire, and a session colony with a chair.</summary>
    (Entity home, Entity homeColony, Entity post) Setup(PlayerSession session, decimal money)
    {
        var player = _game.Factions[session.FactionId];
        var home = FactionFactory.CreateFaction(_game, "Home Bloc");
        var homeColony = MakeColony(home, 1_000_000);
        Info(home).Stances[player.Id] = FactionStance.Friendly;
        Info(player).Stances[home.Id] = FactionStance.Friendly;
        Info(player).Money.AddIncome(_game.TimePulse.GameGlobalDateTime, TransactionCategory.InitialInvestment, "Start", money);
        Recruitment.Refresh(homeColony, homeColony.StarSysDateTime);
        if (!homeColony.TryGetDataBlob<CandidatePoolDB>(out var pool)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        foreach (var candidate in pool.Candidates)
            candidate.JoinedOn = homeColony.StarSysDateTime.AddMonths(-7);

        var post = MakeColony(player, 1_000_000);
        Recruitment.Refresh(post, post.StarSysDateTime);
        var chair = new AdminSpaceDB();
        chair.CommanderSeats.Add(new AdminSpaceAbilityState(AdminLevel.Colony, "Colony Admin"));
        if (post.TryGetDataBlob<AdminSpaceDB>(out var space))
            space.CommanderSeats.Add(chair.CommanderSeats[0]);
        else
            post.SetDataBlob(chair);
        return (home, homeColony, post);
    }

    [Test]
    public void TheView_ListsOwnCandidatesFirst_ThenForeignOnes_WithHomeFactionAndFee()
    {
        var session = Connect();
        var (home, homeColony, post) = Setup(session, 300_000m);

        var view = _projector.ProjectEntity(post, session.FactionId).GetView<RecruitmentView>()!;
        var all = view.FactionCandidates;
        int firstForeign = all.ToList().FindIndex(c => c.Foreign);
        Assert.That(firstForeign, Is.EqualTo(4), "four own candidates first");
        Assert.That(all.Skip(firstForeign).All(c => c.Foreign), Is.True);
        Assert.That(all.Count(c => c.Foreign), Is.EqualTo(4));
        var foreign = all.First(c => c.Foreign);
        Assert.That((foreign.HomeFactionId, foreign.HomeFaction, foreign.Fee, foreign.ColonyId, foreign.HireRefusal),
            Is.EqualTo((home.Id, "Home Bloc", 250_000L, homeColony.Id, "")));
        Assert.That(view.Candidates.Any(c => c.Foreign), Is.False, "this colony's own pool stays its own");
    }

    [Test]
    public void TheView_ShowsAnUnaffordableForeignCandidate_WithTheReason_AndHidesUnknownFactions()
    {
        var session = Connect();
        var (home, _, post) = Setup(session, 100_000m);

        var foreign = _projector.ProjectEntity(post, session.FactionId).GetView<RecruitmentView>()!.FactionCandidates.Where(c => c.Foreign).ToList();
        Assert.That(foreign, Is.Not.Empty);
        Assert.That(foreign.All(c => c.HireRefusal.StartsWith("The fee is 250,000 cr.")), Is.True);

        Info(_game.Factions[session.FactionId]).Stances.Remove(home.Id);
        Assert.That(_projector.ProjectEntity(post, session.FactionId).GetView<RecruitmentView>()!.FactionCandidates.Any(c => c.Foreign), Is.False);
    }

    [Test]
    public void TheCommand_HiresAForeignAdministrator_AndSeatsThemAtThePost_AndPushesTheViews()
    {
        var session = Connect();
        var (home, homeColony, post) = Setup(session, 1_000_000m);
        var pick = _projector.ProjectEntity(post, session.FactionId).GetView<RecruitmentView>()!.FactionCandidates.First(c => c.Foreign);
        var received = new List<GameEventEnvelope>();
        using var subscription = _server.Subscribe(session, received.Add);
        received.Clear();

        var result = _server.SubmitCommand(session, new HireCandidateCommand(pick.ColonyId, pick.Id, ApiHireRole.Administrator, post.Id));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!post.TryGetDataBlob<AdminSpaceDB>(out var space)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(space.CommanderSeats.First(s => s.SeatType >= AdminLevel.Colony).Commander!.Name, Is.EqualTo(pick.Name));
        Assert.That(Info(home).Money.GetCurrentFunds(), Is.EqualTo(Recruitment.FriendlyFee));
        var postPush = received.Last(e => e.Type == GameEventType.EntityChanged && e.EntityId == post.Id);
        Assert.That(postPush.Entity!.GetView<RecruitmentView>()!.FactionCandidates.Any(c => c.Id == pick.Id), Is.False,
            "our colony's list drops the hired candidate while paused");
    }

    [Test]
    public void TheCommand_IsRefused_BeforeSixMonths()
    {
        var session = Connect();
        var (_, homeColony, _) = Setup(session, 1_000_000m);
        if (!homeColony.TryGetDataBlob<CandidatePoolDB>(out var pool)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        var candidate = pool.Candidates[0];
        candidate.JoinedOn = homeColony.StarSysDateTime.AddMonths(-5);

        var result = _server.SubmitCommand(session, new HireCandidateCommand(homeColony.Id, candidate.Id, ApiHireRole.LabTechnician));

        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain("can be hired by another faction from"));
    }

    [Test]
    public void OtherCommands_OnAForeignColony_AreStillRefused()
    {
        var session = Connect();
        var (_, homeColony, _) = Setup(session, 1_000_000m);

        var result = _server.SubmitCommand(session, new DischargeCrewCommand(homeColony.Id, 1));

        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Is.EqualTo("Entity not found, or faction does not control the commanded entity."));
    }
}
