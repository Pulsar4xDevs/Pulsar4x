using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Ships;
using Pulsar4X.Client.Interface.Menus;
using System.Text.RegularExpressions;
using System.Reflection;
using System.IO;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// The seed tree, the saved generator state, and runs that must come out the same: load-then-continue against
/// continue-without-saving, and threaded against single-threaded.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ReplayDeterminismTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";

    static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    static string RngState(EntityManager manager)
        => manager.RNG is Pcg32Random pcg ? $"{pcg.State:x16}/{pcg.Increment:x16}" : "not-pcg:" + manager.RNG?.GetType().Name;

    /// <summary>Stable fields of the whole game, one line per manager and entity, in id order.</summary>
    static List<string> StateFingerprint(Game game)
    {
        var lines = new List<string>
        {
            $"date={game.TimePulse.GameGlobalDateTime:O} nextEntity={game.NextEntityID} nextCargo={game.EntityIDCounter}",
        };
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems.OrderBy(s => s.ID, StringComparer.Ordinal));
        foreach (var manager in managers)
        {
            lines.Add($"manager {manager.ManagerID} seed={manager.SeedNode:x16} rng={RngState(manager)}");
            foreach (var entity in manager.GetAllEntites().OrderBy(e => e.Id))
            {
                var parts = new List<string> { entity.Id.ToString(CultureInfo.InvariantCulture), "owner=" + entity.FactionOwnerID };
                if (entity.TryGetDataBlob<NameDB>(out var name)) parts.Add(name.DefaultName);
                if (entity.TryGetDataBlob<PositionDB>(out var pos))
                    parts.Add($"pos={F(pos.AbsolutePosition.X)},{F(pos.AbsolutePosition.Y)},{F(pos.AbsolutePosition.Z)}");
                if (entity.TryGetDataBlob<MassVolumeDB>(out var mv)) parts.Add("mass=" + F(mv.MassDry));
                if (entity.TryGetDataBlob<ColonyInfoDB>(out var colony))
                    parts.Add("pop=" + string.Join(",", colony.Population.OrderBy(kv => kv.Key).Select(kv => kv.Key + ":" + kv.Value)));
                if (entity.TryGetDataBlob<MineralsDB>(out var minerals))
                    parts.Add("crust=" + string.Join(",", minerals.Minerals.OrderBy(kv => kv.Key).Select(kv => kv.Key + ":" + JsonConvert.SerializeObject(kv.Value.Amount))));
                if (entity.TryGetDataBlob<FactionInfoDB>(out var faction))
                    parts.Add("funds=" + faction.Money.GetCurrentFunds().ToString("0.############################", CultureInfo.InvariantCulture)); // a json round trip can change a decimal's scale (0 -> 0.0), not its value
                lines.Add(string.Join(" | ", parts));
            }
        }
        return lines;
    }

    static void AssertSameState(List<string> expected, List<string> actual, string what)
    {
        var diffs = new List<string>();
        int n = Math.Min(expected.Count, actual.Count);
        for (int i = 0; i < n && diffs.Count < 12; i++)
        {
            if (expected[i] != actual[i])
                diffs.Add($"line {i}:\n  expected: {Cut(expected[i])}\n  actual:   {Cut(actual[i])}");
        }
        int total = Enumerable.Range(0, n).Count(i => expected[i] != actual[i]);
        if (diffs.Count > 0)
            Assert.Fail($"{what}: {total} of {n} lines differ. First ones:\n" + string.Join("\n", diffs));
        Assert.That(actual.Count, Is.EqualTo(expected.Count), $"{what}: line count");
    }

    static string Cut(string s) => s.Length > 600 ? s[..600] + "..." : s;

    static void RunDays(Game game, int days, bool threaded)
    {
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = threaded;
        var target = game.TimePulse.GameGlobalDateTime.AddDays(days);
        for (int step = 0; step < 50 * days && game.TimePulse.GameGlobalDateTime < target; step++)
        {
            game.TimePulse.TimeStep(target); // again past any event pause
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(target));
    }

    static Game Reload(string json) => GameSetup.LoadSaveJson(json).Game;

    /// <summary>Wakes every system (as a client watching them would), so all of them run. Observers are not saved, so a loaded game needs this again.</summary>
    static Game WakeAll(Game game)
    {
        foreach (var system in game.Systems)
            system.IncrementExternalObserver();
        return game;
    }

    /// <summary>
    /// Creates one entity in each of two active systems from that system's id block, so the threaded run
    /// exercises concurrent allocation even when the scenario itself only founds things in one system.
    /// </summary>
    static void CreateIdBlockProbes(Game game)
    {
        var systems = game.Systems.Where(sys => sys.ActivityState != SystemActivityState.Stasis).Take(2).ToList();
        Assert.That(systems.Count, Is.GreaterThanOrEqualTo(2), "need two active systems for the id-block probes");
        foreach (var sys in systems)
        {
            sys.TopUpIdBlocks();
            using (sys.EnterProcessing())
                sys.AddEntity(Entity.Create(), new BaseDataBlob[] { new NameDB("id-block-probe") });
        }
    }

    [Test]
    public void SeedTree_ChildrenDependOnKeyNotOrder()
    {
        ulong root = SeedTree.Root(12345678);
        ulong a1 = SeedTree.Derive(root, "system", 7);
        ulong b = SeedTree.Derive(root, "system", 8);
        ulong a2 = SeedTree.Derive(root, "system", 7);
        Assert.That(a2, Is.EqualTo(a1));
        Assert.That(b, Is.Not.EqualTo(a1));
        Assert.That(SeedTree.Derive(root, "other", 7), Is.Not.EqualTo(a1), "domains separate");
        Assert.That(SeedTree.Root(12345679), Is.Not.EqualTo(root));
        // Pinned so a change to the mixing (which would change every galaxy) is noticed.
        Assert.That(SeedTree.Mix(0), Is.EqualTo(0xE220A8397B1DCDAFUL));
    }

    [Test]
    public void Pcg32_RestoredFromItsState_ContinuesTheSameSequence()
    {
        var rng = new Pcg32Random(42);
        for (int i = 0; i < 17; i++) rng.Next();
        var copy = Pcg32Random.FromState(rng.State, rng.Increment);
        for (int i = 0; i < 100; i++)
        {
            Assert.That(copy.Next(0, 1000), Is.EqualTo(rng.Next(0, 1000)));
            Assert.That(copy.NextDouble(), Is.EqualTo(rng.NextDouble()));
        }
        Assert.That(new Pcg32Random(43).Next(), Is.Not.EqualTo(new Pcg32Random(42).Next()));
        for (int i = 0; i < 1000; i++)
        {
            double d = rng.NextDouble();
            Assert.That(d, Is.GreaterThanOrEqualTo(0).And.LessThan(1));
            int r = rng.Next(-5, 5);
            Assert.That(r, Is.GreaterThanOrEqualTo(-5).And.LessThan(5));
        }
    }

    [Test]
    public void Managers_RunOnSavedPcgStreams_AndALoadGivesTheSameNextDraws()
    {
        var game = GameSetup.NewFromScenario("Data", Scenario, 777).Game;
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        Assert.That(managers.Select(m => m.RNG), Is.All.InstanceOf<Pcg32Random>());
        // Systems made without a seed (Sol is a pack system) must not share one stream, and no two systems share a node.
        Assert.That(managers.Select(m => m.SeedNode).Distinct().Count(), Is.EqualTo(managers.Count));
        Assert.That(managers.Select(RngState).Distinct().Count(), Is.EqualTo(managers.Count));

        // Move every stream a little so the saved state is not the start state.
        foreach (var m in managers) for (int i = 0; i < 5; i++) m.RNG.Next();

        string json = Game.Save(game);
        var expected = managers.ToDictionary(m => m.ManagerID, m => Enumerable.Range(0, 8).Select(_ => m.RNG.Next()).ToList());

        var loaded = Reload(json);
        var loadedManagers = new List<EntityManager> { loaded.GlobalManager };
        loadedManagers.AddRange(loaded.Systems);
        foreach (var m in loadedManagers)
            Assert.That(Enumerable.Range(0, 8).Select(_ => m.RNG.Next()).ToList(), Is.EqualTo(expected[m.ManagerID]), m.ManagerID);
    }

    [Test]
    public void Recruitment_RollsOnTheColonysSystem_NotTheGameWideStream()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 778);
        var game = created.Game;
        var colony = created.Body.Manager!.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == created.Faction.Id);
        string globalBefore = RngState(game.GlobalManager);
        string systemBefore = RngState(colony.Manager!);
        Recruitment.Refresh(colony, game.TimePulse.GameGlobalDateTime.AddMonths(1));
        Assert.That(RngState(game.GlobalManager), Is.EqualTo(globalBefore), "recruitment must not draw from game.RNG");
        Assert.That(RngState(colony.Manager!), Is.Not.EqualTo(systemBefore), "it draws from its system's stream");
    }

    [Test]
    public void GameRng_OnASystemThread_IsThatSystemsStream()
    {
        var game = GameSetup.NewFromScenario("Data", Scenario, 779).Game;
        var system = game.Systems.First();
        Assert.That(game.RNG, Is.SameAs(game.GlobalManager.RNG));
        using (system.EnterProcessing())
            Assert.That(game.RNG, Is.SameAs(system.RNG));
        Assert.That(game.RNG, Is.SameAs(game.GlobalManager.RNG));
    }

    [Test]
    public void ANewGame_DoesNotHandOutIdsAnOlderHeldGameUses()
    {
        // TessaBot's repro of the old id reset: A makes systems, B is made, then A makes another entity.
        var a = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        for (int i = 0; i < 4; i++)
            a.GalaxyGen.StarSystemFactory.CreateSystem(a, "extra " + i, 1000 + i);
        int aNext = a.NextEntityID;
        var b = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        Assert.That(b, Is.Not.Null);
        Assert.That(a.NextEntityID, Is.EqualTo(aNext), "making B leaves A's counter alone");

        // Made on this thread after B, but added to A: it takes A's next id.
        var system = a.Systems.First();
        var entity = Entity.Create();
        system.AddEntity(entity, new BaseDataBlob[] { new NameDB("probe") });
        Assert.That(entity.Id, Is.EqualTo(aNext));

        // And a real duplicate is refused rather than accepted silently.
        var someone = a.Systems.Last().GetAllEntites().First();
        var duplicate = (Entity)Activator.CreateInstance(typeof(Entity), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { someone.Id }, null)!;
        Assert.Throws<ArgumentException>(() => system.AddEntity(duplicate, new BaseDataBlob[] { new NameDB("dup") }));
    }

    [Test]
    public void SaveLoadThenContinue_EqualsContinuingWithoutTheSave()
    {
        var game = WakeAll(GameSetup.NewFromScenario("Data", Scenario, 9001).Game);
        RunDays(game, 20, threaded: false);
        string json = Game.Save(game);
        var atSave = StateFingerprint(game);
        RunDays(game, 25, threaded: false);
        var uninterrupted = StateFingerprint(game);
        TestContext.WriteLine($"changed lines after the save: {uninterrupted.Except(atSave).Count()} of {uninterrupted.Count}; rng lines changed: {uninterrupted.Where(l => l.StartsWith("manager")).Except(atSave).Count()}; new entities: {uninterrupted.Count - atSave.Count}");
        Assert.That(uninterrupted.Where(l => l.StartsWith("manager")).Except(atSave), Is.Not.Empty, "some stream was drawn from after the save");

        var loaded = WakeAll(Reload(json));
        RunDays(loaded, 25, threaded: false);
        AssertSameState(uninterrupted, StateFingerprint(loaded), "load then continue");
    }

    [Test]
    public void ThreadedRun_EqualsSingleThreadedRun()
    {
        var game = WakeAll(GameSetup.NewFromScenario("Data", Scenario, 9002).Game);
        string start = Game.Save(game);
        int active = game.Systems.Count(sys => sys.ActivityState != SystemActivityState.Stasis);
        var atStart = StateFingerprint(game);
        RunDays(game, 45, threaded: false);
        CreateIdBlockProbes(game);
        var single = StateFingerprint(game);
        TestContext.WriteLine($"active systems: {active}; changed lines: {single.Except(atStart).Count()} of {single.Count}; rng lines changed: {single.Where(l => l.StartsWith("manager")).Except(atStart).Count()}");
        Assert.That(active, Is.GreaterThan(1), "more than one system runs, so the threaded run is really parallel");

        var again = WakeAll(Reload(start));
        var idsAtStart = again.Systems.ToDictionary(sys => sys.ID, sys => sys.GetAllEntites().Select(e => e.Id).ToHashSet());
        RunDays(again, 45, threaded: true);
        CreateIdBlockProbes(again);
        var threaded = StateFingerprint(again);

        int systemsThatCreated = 0;
        foreach (var sys in again.Systems)
        {
            var newIds = sys.GetAllEntites().Select(e => e.Id).Where(id => !idsAtStart[sys.ID].Contains(id)).ToList();
            if (newIds.Count == 0)
                continue;
            systemsThatCreated++;
            foreach (var id in newIds)
                Assert.That(sys.EntityIdIsInAReservedBlock(id), Is.True,
                    $"id {id} was created in {sys.ManagerID} but is not in that system's id block");
        }
        Assert.That(systemsThatCreated, Is.GreaterThanOrEqualTo(2),
            "at least two systems must create entities so the threaded run exercises per-system id blocks");

        // Known gap (docs/design/determinism.md): faction funds. Systems that run in parallel trade with and pay into the
        // same factions and markets, and what one system can afford depends on what another system already spent this
        // step, so funds come out in a different order-dependent way each threaded run. Ids, streams, positions,
        // populations and minerals must match exactly; funds are reported, not asserted.
        static string WithoutFunds(string line) => System.Text.RegularExpressions.Regex.Replace(line, @" \| funds=[0-9.\-]+", "");
        foreach (var (a, b) in single.Zip(threaded).Where(p => p.First != p.Second))
            TestContext.WriteLine($"differs (funds only expected): {Cut(a)}  ->  {Cut(b)}");
        AssertSameState(single.Select(WithoutFunds).ToList(), threaded.Select(WithoutFunds).ToList(), "threaded against single-threaded");
    }

    [Test]
    public void NamingAShip_OnASystemThread_DrawsFromThatSystem_NotTheGlobalStream()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 781);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var designs = factionInfoDB.ShipDesigns;
        Assert.That(designs, Is.Not.Empty, "the scenario has a ship design to launch");
        var parent = created.Body;
        var system = parent.Manager!;
        string globalBefore = RngState(game.GlobalManager);
        string systemBefore = RngState(system);
        Entity ship;
        using (system.EnterProcessing())
            ship = ShipFactory.CreateShip(designs.Values.First(), created.Faction, parent, "");
        Assert.That(RngState(game.GlobalManager), Is.EqualTo(globalBefore), "ship naming must not draw from the global stream");
        Assert.That(RngState(system), Is.Not.EqualTo(systemBefore), "it draws from the system's stream");
        if (!ship.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.Not.EqualTo(ship.Id.ToString()),
            "the default name is the rolled name, not the process-wide id");
    }

    [Test]
    public void TheSameSystemSeed_UnderTwoMasterSeeds_GivesDifferentBodies_AndMinusOneIsNotShared()
    {
        var a = GameSetup.NewFromScenario("Data", Scenario, 100).Game;
        var b = GameSetup.NewFromScenario("Data", Scenario, 200).Game;
        var sysA = a.GalaxyGen.StarSystemFactory.CreateSystem(a, "Twin", 42);
        var sysB = b.GalaxyGen.StarSystemFactory.CreateSystem(b, "Twin", 42);
        Assert.That(sysA.SeedNode, Is.Not.EqualTo(sysB.SeedNode));
        static List<double> Masses(EntityManager system) =>
            system.GetAllEntitiesWithDataBlob<MassVolumeDB>().Select(e => (e.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry).OrderBy(x => x).ToList();
        Assert.That(Masses(sysA), Is.Not.EqualTo(Masses(sysB)), "the same system seed must still mix in the master seed");

        var s1 = a.GalaxyGen.StarSystemFactory.CreateSystem(a, "One", -1);
        var s2 = a.GalaxyGen.StarSystemFactory.CreateSystem(a, "Two", -1);
        Assert.That(s1.SeedNode, Is.Not.EqualTo(s2.SeedNode));
        Assert.That(Masses(s1), Is.Not.EqualTo(Masses(s2)), "two seed -1 systems must not share a generation stream");
        Assert.That(RngState(s1), Is.Not.EqualTo(RngState(s2)));
    }

    [Test]
    public void GenerationDraws_DoNotMoveTheRuntimeStreamStart()
    {
        var game = GameSetup.NewFromScenario("Data", Scenario, 782).Game;
        var system = game.GalaxyGen.StarSystemFactory.CreateSystem(game, "RuntimeCheck", 42);
        var expected = new Pcg32Random(SeedTree.Derive(system.SeedNode, "runtime", 0));
        Assert.That(RngState(system), Is.EqualTo($"{expected.State:x16}/{expected.Increment:x16}"),
            "after generation the stream is a fresh runtime stream, unmoved by generation draws");
    }

    [Test]
    public void ANewFormatSave_MissingRngState_IsRejected_AndTheLoadDialogShowsTheMessageNotTheStack()
    {
        string json = Game.Save(GameSetup.NewFromScenario("Data", Scenario, 783).Game);
        string stripped = Regex.Replace(json, @"""RngStateForSave""\s*:\s*\[[^\]]*\]\s*,?", "");
        var ex = Assert.Throws<UnsupportedSaveException>(() => GameSetup.LoadSaveJson(stripped));
        Assert.That(ex!.Message, Does.Contain("random-number state"));
        Assert.That(LoadGame.MessageFor(ex), Is.EqualTo(ex.Message));
        Assert.That(LoadGame.MessageFor(ex), Is.Not.EqualTo(ex.ToString()));
        Assert.That(LoadGame.MessageFor(ex), Does.Not.Contain("at Pulsar4X"));
    }

    [Test]
    public void AnOldSave_WithoutASeedTree_LoadsAndStartsAFreshRuntimeStream()
    {
        string? path = FindLunaAttempt();
        if (path == null)
            Assert.Ignore("lunaAttempt-20261128.sav was not in the team saves folder or Pulsar4X.Tests/TestSaves.");

        string copy = Path.Combine(Path.GetTempPath(), "lunaAttempt-load-test-" + Guid.NewGuid().ToString("N") + ".sav");
        File.Copy(path, copy, overwrite: true);
        try
        {
            var (game, faction) = GameSetup.LoadSave(copy);
            Assert.That(game.Systems.Count, Is.EqualTo(10), "lunaAttempt has 10 systems");
            Assert.That(game.Factions.Count, Is.EqualTo(11), "lunaAttempt has 11 factions");
            if (!faction.TryGetDataBlob<NameDB>(out var factionNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            Assert.That(factionNameDB.DefaultName, Is.EqualTo("United Earth Corp"));
            Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2055, 6, 13, 14, 0, 0)));

            var managers = new List<EntityManager> { game.GlobalManager };
            managers.AddRange(game.Systems);
            Assert.That(managers.Select(m => m.SeedNode).Distinct().Count(), Is.EqualTo(managers.Count));
            Assert.That(managers.Select(m => m.RNG), Is.All.InstanceOf<Pcg32Random>());
            foreach (var manager in managers)
            {
                var fresh = new Pcg32Random(SeedTree.Derive(manager.SeedNode, "runtime", 0));
                Assert.That(RngState(manager), Is.EqualTo($"{fresh.State:x16}/{fresh.Increment:x16}"),
                    "an old save starts a fresh runtime stream from the migrated node");
            }

            string json = Game.Save(game);
            Assert.That(json, Does.Contain("RngStateForSave"));
            var reloaded = Reload(json);
            Assert.That(reloaded.Systems.Count, Is.EqualTo(game.Systems.Count));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    static string? FindLunaAttempt()
    {
        var names = new[]
        {
            "/workspace/pulsar4x-team/saves/lunaAttempt-20261128.sav",
            Path.Combine(TestContext.CurrentContext.TestDirectory, "TestSaves", "lunaAttempt-20261128.sav"),
            Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "TestSaves", "lunaAttempt-20261128.sav")),
        };
        return names.FirstOrDefault(File.Exists);
    }

    [Test]
    public void IdCounters_ThrowInsteadOfWrappingToNegative()
    {
        // A game's own counters (Game.Ids); no other game is touched.
        var ids = new IdCounters();
        ids.NextEntity = int.MaxValue - 10;
        Assert.Throws<OverflowException>(() => ids.ReserveEntityBlock(EntityManager.IdBlockSize));
        ids.NextEntity = int.MaxValue;
        Assert.Throws<OverflowException>(() => ids.TakeEntityId());
        ids.NextCargo = int.MaxValue - 10;
        Assert.Throws<OverflowException>(() => ids.ReserveCargoBlock(EntityManager.IdBlockSize));
        ids.NextCargo = int.MaxValue;
        Assert.Throws<OverflowException>(() => ids.TakeCargoId());
    }

    [Test]
    public void ADuplicateId_CreatedOnASystemThread_IsCaughtByThePostStepCheck()
    {
        var game = GameSetup.NewFromScenario("Data", Scenario, 784).Game;
        var system = game.Systems.First();
        var someone = game.Systems.Last().GetAllEntites().First();
        var duplicate = (Entity)Activator.CreateInstance(typeof(Entity), BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { someone.Id }, null)!;
        using (system.EnterProcessing())
            system.AddEntity(duplicate, new BaseDataBlob[] { new NameDB("dup-on-thread") });
        Assert.Throws<InvalidOperationException>(() => EntityManager.ThrowIfDuplicateIds(game));
    }
}
