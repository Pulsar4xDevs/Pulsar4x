using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// AI faction goals (docs/plans/ai-faction-goals-proposal.md, decisions Q1-Q14): the faction brain on the Warp Tech Start.
/// Each test builds its own game; nothing here steps the clock more than a pass or two (the year run is in
/// <see cref="FactionAiYearTests"/>).
/// </summary>
[NonParallelizable]
public class FactionAiTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    Game _game = null!;
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [SetUp]
    public void SetUp()
    {
        _game = NewGame(12345678);
    }

    internal static Game NewGame(int seed)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), seed));
        Assert.That(result, Is.Not.Null);
        var game = result!.Value.game;
        game.Settings.EnforceSingleThread = true;
        return game;
    }

    internal static Entity Faction(Game game, string name)
        => game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    Entity Faction(string name) => Faction(_game, name);

    // ------------------------------------------------------------------ Q14, Q12: the brain and its profiles

    [Test]
    public void FactionGoalType_IsItsOwnEnum_NotTheShipGoalType()
    {
        Assert.That(typeof(FactionGoalType), Is.Not.EqualTo(typeof(GoalType)));
        Assert.That(Enum.GetNames(typeof(FactionGoalType)),
            Is.EquivalentTo(new[] { "Survive", "Economy", "Research", "Explore", "Expand", "Defend", "Raid", "Prospect" }));
        // The brain's own record holds faction goals only; ship goals stay on GoalsDB.
        Assert.That(typeof(FactionAiDB).GetFields().Select(f => f.FieldType)
            .Any(t => t == typeof(GoalType) || t.GenericTypeArguments.Contains(typeof(GoalType))), Is.False);
        Assert.That(typeof(FactionAiDecision).GetField(nameof(FactionAiDecision.Goal))!.FieldType, Is.EqualTo(typeof(FactionGoalType)));
    }

    [Test]
    public void WarpTechStart_GivesEachComputerFactionItsProfile_AndThePlayerNone()
    {
        FactionAi.Tick(_game, Now);
        var expected = new Dictionary<string, FactionAiProfileKind>
        {
            ["Americas Compact"] = FactionAiProfileKind.BureaucraticBloc,
            ["Sino-Pacific Coalition"] = FactionAiProfileKind.BureaucraticBloc,
            ["Euro Consortium"] = FactionAiProfileKind.BureaucraticBloc,
            ["Luna Concord"] = FactionAiProfileKind.NimbleExpansion,
            ["Ceres Depot"] = FactionAiProfileKind.ColonyEconomy,
            ["Strata Survey"] = FactionAiProfileKind.NarrowCompany,
            ["Lode Mining"] = FactionAiProfileKind.NarrowCompany,
        };
        foreach (var (name, kind) in expected)
        {
            Assert.That(Faction(name).TryGetDataBlob<FactionAiDB>(out var db), Is.True, name);
            Assert.That(db!.Kind, Is.EqualTo(kind), name);
        }
        Assert.That(_game.Factions[_game.LocalHumanFactionId].HasDataBlob<FactionAiDB>(), Is.False, "the player has no brain");
        Assert.That(_game.GameMasterFaction.HasDataBlob<FactionAiDB>(), Is.False, "the space master has no brain");
        Assert.That(FactionAi.HasBrain(_game, Faction("The Thrumbrood").Id), Is.False, "creatures are not run by the brain");
    }

    [Test]
    public void Profiles_PaceTheBlocsSlowly_AndTheSmallFactionsQuickly()
    {
        var bloc = FactionAiSettings.Profile(FactionAiProfileKind.BureaucraticBloc);
        var nimble = FactionAiSettings.Profile(FactionAiProfileKind.NimbleExpansion);
        var company = FactionAiSettings.Profile(FactionAiProfileKind.NarrowCompany);
        var colony = FactionAiSettings.Profile(FactionAiProfileKind.ColonyEconomy);
        var pirate = FactionAiSettings.Profile(FactionAiProfileKind.Pirate);

        // Q3: the blocs think least often and do least per pass; Q4: they colonise very slowly.
        Assert.That(bloc.IntervalDays, Is.GreaterThan(new[] { nimble, company, colony, pirate }.Max(p => p.IntervalDays)));
        Assert.That(bloc.CommandsPerPass, Is.LessThan(nimble.CommandsPerPass));
        Assert.That(bloc.ExpandNotBeforeDays, Is.GreaterThan(nimble.ExpandNotBeforeDays));
        Assert.That(bloc.ExpandEveryDays, Is.GreaterThan(nimble.ExpandEveryDays));
        Assert.That(bloc.Weight(FactionGoalType.Expand), Is.LessThan(nimble.Weight(FactionGoalType.Expand)));
        // A narrow company does not explore or expand; a pirate only raids (Q11: no offensive war for the others).
        Assert.That(company.Has(FactionGoalType.Expand) || company.Has(FactionGoalType.Explore), Is.False);
        Assert.That(pirate.Has(FactionGoalType.Raid) && !pirate.Has(FactionGoalType.Economy), Is.True);
        foreach (FactionAiProfileKind kind in Enum.GetValues(typeof(FactionAiProfileKind)))
        {
            if (kind != FactionAiProfileKind.Pirate)
                Assert.That(FactionAiSettings.Profile(kind).Has(FactionGoalType.Raid), Is.False, kind + " never raids");
            Assert.That(FactionAiSettings.Profile(kind).Has(FactionGoalType.Survive), Is.True, kind + ": Survive is always on");
        }
    }

    // ------------------------------------------------------------------ Q2: no cheats

    [Test]
    public void Hard_ChangesOnlyThePaceAndTheScoring()
    {
        foreach (FactionAiProfileKind kind in Enum.GetValues(typeof(FactionAiProfileKind)))
        {
            var p = FactionAiSettings.Profile(kind);
            if (p.CommandsPerPass <= 0)
                continue;
            Assert.That(FactionAiSettings.IntervalDays(p, FactionAiDifficulty.Hard), Is.LessThan(FactionAiSettings.IntervalDays(p, FactionAiDifficulty.Normal)));
            Assert.That(FactionAiSettings.IntervalDays(p, FactionAiDifficulty.Easy), Is.GreaterThan(FactionAiSettings.IntervalDays(p, FactionAiDifficulty.Normal)));
            Assert.That(FactionAiSettings.CommandsPerPass(p, FactionAiDifficulty.Hard), Is.GreaterThan(FactionAiSettings.CommandsPerPass(p, FactionAiDifficulty.Normal)));
        }
        Assert.That(FactionAiSettings.UnlockBonus(FactionAiDifficulty.Normal), Is.Zero);
        Assert.That(FactionAiSettings.UnlockBonus(FactionAiDifficulty.Hard), Is.GreaterThan(0));
    }

    [TestCase(FactionAiDifficulty.Normal)]
    [TestCase(FactionAiDifficulty.Hard)]
    public void APass_GivesNoMoneyAndNoGoods_EvenOnHard(FactionAiDifficulty difficulty)
    {
        _game.Settings.FactionAiDifficulty = difficulty;
        FactionAi.Tick(_game, Now);
        foreach (var faction in _game.Factions.Values.Where(f => FactionAi.HasBrain(_game, f.Id)).ToList())
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            decimal funds = info.Money.GetCurrentFunds();
            var stock = info.Colonies.ToDictionary(c => c.Id, c => c.TryGetDataBlob<CargoStorageDB>(out var s) ? s.TotalStoredMass : 0);
            int techs = info.Data.Techs.Values.Sum(t => t.Level);

            FactionAi.RunPass(_game, faction, Now);

            if (!faction.TryGetDataBlob<NameDB>(out var factionNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = factionNameDB.DefaultName;
            Assert.That(info.Money.GetCurrentFunds(), Is.LessThanOrEqualTo(funds), name + ": a pass never adds money");
            foreach (var colony in info.Colonies)
                Assert.That(colony.TryGetDataBlob<CargoStorageDB>(out var s) ? s.TotalStoredMass : 0, Is.LessThanOrEqualTo(stock.GetValueOrDefault(colony.Id)),
                    name + ": a pass never adds goods");
            Assert.That(info.Data.Techs.Values.Sum(t => t.Level), Is.EqualTo(techs), name + ": a pass never grants a tech");
            if (!faction.TryGetDataBlob<FactionAiDB>(out var factionAiDB)) throw new KeyNotFoundException(nameof(FactionAiDB));
            Assert.That(factionAiDB.Faults, Is.Zero, name);
        }
    }

    // ------------------------------------------------------------------ Q1: player commands only, gate refusals logged

    [Test]
    public void AShipGoalToAnUncaptainedShip_IsRefusedByTheGate_LoggedWithCauseAndFix_AndNotResentBlindly()
    {
        FactionAi.Tick(_game, Now);
        var luna = Faction("Luna Concord");
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!luna.TryGetDataBlob<FactionAiDB>(out var db)) throw new KeyNotFoundException(nameof(FactionAiDB));
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(s => s.FactionOwnerID == luna.Id);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        shipInfoDB.CommanderID = -1;
        var colony = info.Colonies.First();
        var command = new TradePairCommand(ship.Id, colony.Id, colony.Id, "water");
        var gate = CommandGate.Check(ship, command);
        Assert.That(gate.Allowed, Is.False, "a ship goal needs a captain");

        var ctx = new FactionAiContext(_game, luna, info, db, db.Profile, FactionAiDifficulty.Normal,
            FactionSituation.Build(_game, luna, info, db, Now), new Random(1)) { CommandsLeft = 3 };
        var result = ctx.Issue(ship, command, "test run", key: "test");

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Accepted, Is.False);
        Assert.That(result.RejectionReason, Is.EqualTo(gate.Text), "the gate's cause and fix, word for word");
        var logged = db.Log.Last();
        Assert.That(logged.Accepted, Is.False);
        Assert.That(logged.Action, Is.EqualTo(nameof(TradePairCommand)));
        Assert.That(logged.Result, Does.Contain(gate.Text));
        Assert.That(db.Refused, Is.EqualTo(1));
        Assert.That(ctx.Issue(ship, command, "again", key: "test"), Is.Null, "cooling down: not sent again");
        Assert.That(ctx.CommandsLeft, Is.EqualTo(2), "the cooled-down call spent nothing");
    }

    [Test]
    public void TheBrain_ReplacesTheOldNpcPlan_ForFactionsThatHaveOne()
    {
        FactionAi.Tick(_game, Now);
        var amc = Faction("Americas Compact");
        Assert.That(FactionAi.HasBrain(_game, amc.Id), Is.True);
        _game.Settings.FactionAiEnabled = false;
        Assert.That(FactionAi.HasBrain(_game, amc.Id), Is.False, "with the brain off, NpcGeoPlan runs as before");
    }

    // ------------------------------------------------------------------ Q6: the lab runway guard

    [Test]
    public void TheLabRunwayGuard_StopsALabWhenTheMoneyRunsShort()
    {
        FactionAi.Tick(_game, Now);
        var amc = Faction("Americas Compact");
        if (!amc.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lab = NpcGeoPlan.Labs(_game, amc.Id).First();
        string tech = info.Data.Techs.Keys.OrderBy(k => k, StringComparer.Ordinal)
            .First(id => info.Data.IsResearchable(id) && AddTechToQueueOrder.QueueRefusal(info.Data, id) == null);
        var queued = new CommandTranslator(_game).Translate(amc, lab, new AddTechToQueueCommand(lab.Id, tech));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
        Assert.That(researcher.TechQueue.Contains(tech), Is.True);
        Assert.That(researcher.CostPerDay.GetValue(), Is.GreaterThan(0), "a queued lab costs money");

        // Leave a month of the lab's cost: far under the bloc's 36-month runway.
        decimal month = researcher.CostPerDay.GetValue() * 30;
        info.Money.AddExpense(Now, TransactionCategory.Trade, "test", info.Money.GetCurrentFunds() - month);
        var ctx = FactionAi.RunPass(_game, amc, Now)!;

        Assert.That(ctx.LabsStopped, Is.True);
        Assert.That(researcher.TechQueue.Contains(tech), Is.False, "the guard took the tech off the queue, by command");
        if (!amc.TryGetDataBlob<FactionAiDB>(out var db)) throw new KeyNotFoundException(nameof(FactionAiDB));
        Assert.That(db.Log.Any(d => d.Goal == FactionGoalType.Survive && d.Action == nameof(RemoveTechFromQueueCommand) && d.Accepted), Is.True);
        Assert.That(db.Log.Any(d => d.Goal == FactionGoalType.Research && d.Action == nameof(AddTechToQueueCommand)), Is.False,
            "no new research in the pass that stopped the labs");
    }

    // ------------------------------------------------------------------ Q13: a building's buys go with it

    /// <summary>
    /// lunaAttempt3.sav (Early Tech, 2051-01-11): Luna gave up its lab in May 2050 and put back the market minimums, but the
    /// copper and Concrete bid rows stayed, 154,200 cr of buying for nothing while its money ran out. A given-up building now
    /// withdraws the bids it raised too.
    /// </summary>
    [Test]
    public void AGivenUpBuilding_WithdrawsTheBidsItRaised()
    {
        FactionAi.Tick(_game, Now);
        var luna = Faction("Luna Concord");
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var colony = info.Colonies.First();
        var lab = FactionAiTools.DesignOfTemplate(info, "research-lab");
        Assert.That(lab, Is.Not.Null);
        // Money for years, so neither Survive nor the build runway holds the Economy goal back.
        info.Money.AddIncome(Now, TransactionCategory.Trade, "test", 1_000_000_000m);
        if (!luna.TryGetDataBlob<FactionAiDB>(out var db)) throw new KeyNotFoundException(nameof(FactionAiDB));
        db.Builds.Clear();
        var intent = new FactionAiBuildIntent { ColonyId = colony.Id, DesignId = lab!.UniqueID, Since = Now };
        db.Builds.Add(intent);

        FactionAi.RunPass(_game, luna, Now.AddDays(1));
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        var added = intent.RaisedBid.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList();
        Assert.That(added, Is.Not.Empty, "the brain bid for a material Luna cannot make");
        foreach (string id in added)
            Assert.That(policy.Rows[id].Bid, Is.GreaterThan(0m), id);

        intent.Since = Now.AddDays(1 - db.Profile.BuildAbandonDays - 1);
        for (int day = 2; day < 6 && db.Builds.Contains(intent); day++)
            FactionAi.RunPass(_game, luna, Now.AddDays(day));

        Assert.That(db.Builds, Does.Not.Contain(intent), "given up and fully released");
        Assert.That(db.Log.Any(d => d.Action == "give up"), Is.True);
        foreach (string id in added)
            Assert.That(policy.Rows.ContainsKey(id), Is.False, id + ": the bid row the brain added is gone");
    }

    // ------------------------------------------------------------------ Q10, Q11: pirates and the faction cap

    [Test]
    public void APirate_IsSpawnedHostile_WithAGunship_AndThePirateProfile()
    {
        FactionAi.Tick(_game, Now);
        int before = _game.Factions.Count;
        var pirate = PirateSpawner.TrySpawn(_game, Now, new Random(5), out var reason);
        Assert.That(pirate, Is.Not.Null, reason);
        Assert.That(_game.Factions.Count, Is.EqualTo(before + 1));
        if (!pirate!.TryGetDataBlob<FactionAiDB>(out var factionAiDB)) throw new KeyNotFoundException(nameof(FactionAiDB));
        Assert.That(factionAiDB.Kind, Is.EqualTo(FactionAiProfileKind.Pirate));
        if (!pirate.TryGetDataBlob<NameDB>(out var pirateNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(pirateNameDB.DefaultName, Does.StartWith(PirateSpawner.NamePrefix));
        if (!Faction("Luna Concord").TryGetDataBlob<FactionInfoDB>(out var luna)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(FactionSituation.IsHostile(_game, luna, pirate.Id), Is.True, "hostile to the colonies it raids");
        Assert.That(_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Any(s => s.FactionOwnerID == pirate.Id), Is.True);
        Assert.That(PirateSpawner.TrySpawn(_game, Now, new Random(6), out reason), Is.Null, "one pirate band at a time");
        Assert.That(reason, Is.EqualTo("pirates already about"));
    }

    [Test]
    public void Pirates_StopWellInsideTheFactionCap()
    {
        Assert.That(PirateSpawner.CapAllows(_game, out _), Is.True);
        int limit = Game.MaxFactions - FactionAiSettings.PirateFactionHeadroom;
        Assert.That(limit, Is.LessThanOrEqualTo(Game.MaxFactions - 1));
        // Fill the mask up to the pirates' limit with plain factions.
        while (_game.NextFactionMaskIndex < limit && _game.Factions.Count < limit)
            FactionFactory.CreateFaction(_game, "Filler " + _game.Factions.Count);
        Assert.That(PirateSpawner.CapAllows(_game, out var why), Is.False);
        Assert.That(why, Does.Contain("pirates stop at " + limit));
        Assert.That(PirateSpawner.TrySpawn(_game, Now, new Random(5), out var reason), Is.Null);
        Assert.That(reason, Is.EqualTo(why));
        Assert.That(_game.Factions.Count, Is.LessThan(Game.MaxFactions));
    }

    [Test]
    public void Pirates_AreQuietEarly_AndTheRollsAreSeeded()
    {
        var start = Now;
        FactionAi.Tick(_game, start.AddDays(FactionAiSettings.PirateFirstDay - 1));
        Assert.That(PirateSpawner.Alive(_game), Is.Zero, "no pirates in the early turns");

        // The same seed rolls the same way in a second game.
        var spawnedA = RollYears(_game, start);
        var spawnedB = RollYears(NewGame(12345678), start);
        Assert.That(spawnedB, Is.EqualTo(spawnedA));
    }

    static List<int> RollYears(Game game, DateTime start)
    {
        var spawned = new List<int>();
        for (int roll = 0; roll < 12; roll++)
        {
            FactionAi.Tick(game, start.AddDays(FactionAiSettings.PirateFirstDay + roll * FactionAiSettings.PirateEveryDays));
            spawned.Add(PirateSpawner.Alive(game));
        }
        return spawned;
    }
}

/// <summary>
/// One shared headless year of the Warp Tech Start, run twice from the same seed: with the brain and without it (Q9: the
/// cost of a pass and of the whole tick, measured and printed, with a generous budget). The brain-on run also checks Luna
/// and Ceres (Q5) and that nothing faulted.
/// </summary>
[NonParallelizable]
public class FactionAiYearTests
{
    const int Days = 365;
    const int Seed = 12345;
    Game _on = null!;
    TimeSpan _wallOn, _wallOff;

    [OneTimeSetUp]
    public void RunTheYear()
    {
        _wallOff = Run(false, out _);
        _wallOn = Run(true, out _on);
    }

    static TimeSpan Run(bool brain, out Game game)
    {
        game = FactionAiTests.NewGame(Seed);
        game.Settings.FactionAiEnabled = brain;
        var human = game.Factions[game.LocalHumanFactionId];
        var report = new Pulsar4X.Playthrough.PlaythroughReport { FocusHome = true };
        Pulsar4X.Playthrough.PlaythroughRunner.Prepare(game, human, report);
        var start = game.TimePulse.GameGlobalDateTime;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int day = 30; day <= Days; day += 30)
            Pulsar4X.Playthrough.PlaythroughRunner.StepTo(game, human, start.AddDays(day), report);
        clock.Stop();
        return clock.Elapsed;
    }

    IEnumerable<(string Name, FactionAiDB Db)> Brains()
        => _on.Factions.Values.Where(f => f.TryGetDataBlob<FactionAiDB>(out _))
            .OrderBy(f => f.Id)
            .Select(f => ((f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName, f.TryGetDataBlob<FactionAiDB>(out var factionAiDB) ? factionAiDB : throw new KeyNotFoundException(nameof(FactionAiDB))));

    [Test]
    public void TheBrain_CostsLittle_PerPassAndOverTheYear()
    {
        double passes = 0, micros = 0;
        foreach (var (name, db) in Brains())
        {
            double avg = db.Passes > 0 ? db.TotalPassMicroseconds / db.Passes : 0;
            TestContext.Out.WriteLine($"{name,-32} {db.Kind,-17} passes {db.Passes,3}  issued {db.Issued,3}  refused {db.Refused,3}  avg {avg / 1000:0.00} ms  total {db.TotalPassMicroseconds / 1000:0.0} ms");
            passes += db.Passes;
            micros += db.TotalPassMicroseconds;
            Assert.That(avg, Is.LessThan(250_000), name + ": a pass stays well under a quarter of a second");
        }
        TestContext.Out.WriteLine($"year without the brain {_wallOff.TotalSeconds:0.0} s, with it {_wallOn.TotalSeconds:0.0} s; all passes {micros / 1000:0.0} ms over {passes} passes");
        Assert.That(micros / 1_000_000, Is.LessThan(Math.Max(5, _wallOn.TotalSeconds * 0.10)), "the brain is under a tenth of the year's run time");
        Assert.That(_wallOn.TotalSeconds, Is.LessThan(_wallOff.TotalSeconds * 1.5 + 10), "the whole tick stays close to the brainless one");
    }

    [Test]
    public void NoBrain_FaultsOverTheYear_AndEveryComputerFactionThinks()
    {
        foreach (var (name, db) in Brains())
        {
            Assert.That(db.Faults, Is.Zero, name + ": " + string.Join(" | ", db.Log.Where(d => d.Action == "fault")));
            if (db.Kind != FactionAiProfileKind.Creature)
                Assert.That(db.Passes, Is.GreaterThan(0), name);
        }
        Assert.That((_on.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Americas Compact").TryGetDataBlob<FactionAiDB>(out var factionAiDB) ? factionAiDB : throw new KeyNotFoundException(nameof(FactionAiDB))).Passes,
            Is.LessThanOrEqualTo(Days / FactionAiSettings.Profile(FactionAiProfileKind.BureaucraticBloc).IntervalDays + 1), "the bloc thinks slowly");
    }

    /// <summary>
    /// Q5: Luna and Ceres run the NPC economy and the brain takes the survival levers through commands (a freighter on a
    /// food or water run when short, the lab guard, staff cut while broke). Note: under today's wage and tax numbers their staff cost
    /// more than their tax brings in, so this checks the brain's actions, not a positive balance (see the plan's build status).
    /// </summary>
    [Test]
    public void LunaAndCeres_RunTheNpcEconomy_AndTheBrainTakesTheSurvivalLevers()
    {
        var luna = _on.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        var ceres = _on.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB2) ? nameDB2 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Ceres Depot");
        foreach (var f in new[] { luna, ceres })
        {
            if (!f.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.NpcEconomy, Is.True);
            Assert.That(info.Money.GetAllTransactions().Any(t => t.Category == TransactionCategory.Tax), Is.True, "collects tax");
            Assert.That(info.Money.GetAllTransactions().Any(t => t.Category == TransactionCategory.StaffWages), Is.True, "pays staff");
        }
        if (!luna.TryGetDataBlob<FactionAiDB>(out var lunaDb)) throw new KeyNotFoundException(nameof(FactionAiDB));
        // Since 2026-12-22 Luna's four farms feed it and it starts with water for the year, so it no longer has to buy them in its first year.
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lunaColony = factionInfoDB.Colonies.First();
        Assert.That(ColonyNeeds.DaysOfStock(lunaColony, ColonyNeeds.FoodId), Is.GreaterThanOrEqualTo(lunaDb.Profile.FoodWaterDays), "Luna's farms feed it");
        Assert.That(lunaDb.Issued, Is.GreaterThan(0));
        foreach (var f in new[] { luna, ceres })
        {
            if (!f.TryGetDataBlob<FactionInfoDB>(out var fFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!fFactionInfoDB.Colonies.First().TryGetDataBlob<ColonyWorkforceDB>(out var wf)) throw new KeyNotFoundException(nameof(ColonyWorkforceDB));
            if (!f.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var funds = factionInfoDB2.Money.GetCurrentFunds();
            if (!f.TryGetDataBlob<NameDB>(out var nameDB3)) throw new KeyNotFoundException(nameof(NameDB));
            TestContext.Out.WriteLine($"{nameDB3.DefaultName}: funds {funds:N0}, staff {wf.Employed:N0} of {wf.Required:N0} (target {wf.Target})");
            if (funds < 0)
                Assert.That(wf.Target, Is.Not.Null.And.LessThan(wf.Required), "broke: lab staff let go by SetStaffTargetCommand");
        }
    }
}
