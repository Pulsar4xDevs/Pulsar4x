using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
            $"date={game.TimePulse.GameGlobalDateTime:O} nextEntity={EntityIDGenerator.NextId} nextCargo={Game.EntityIDCounter}",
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
        var b = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        Assert.That(b, Is.Not.Null);

        var system = a.Systems.First();
        var entity = Entity.Create();
        Assert.That(a.GlobalManager.TryGetGlobalEntityById(entity.Id, out _), Is.False, "the new id is unused in A");
        system.AddEntity(entity, new BaseDataBlob[] { new NameDB("probe") });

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
        var single = StateFingerprint(game);
        TestContext.WriteLine($"active systems: {active}; changed lines: {single.Except(atStart).Count()} of {single.Count}; rng lines changed: {single.Where(l => l.StartsWith("manager")).Except(atStart).Count()}");
        Assert.That(active, Is.GreaterThan(1), "more than one system runs, so the threaded run is really parallel");

        var again = WakeAll(Reload(start));
        RunDays(again, 45, threaded: true);
        var threaded = StateFingerprint(again);

        // Known gap (docs/design/determinism.md): faction funds. Systems that run in parallel trade with and pay into the
        // same factions and markets, and what one system can afford depends on what another system already spent this
        // step, so funds come out in a different order-dependent way each threaded run. Ids, streams, positions,
        // populations and minerals must match exactly; funds are reported, not asserted.
        static string WithoutFunds(string line) => System.Text.RegularExpressions.Regex.Replace(line, @" \| funds=[0-9.\-]+", "");
        foreach (var (a, b) in single.Zip(threaded).Where(p => p.First != p.Second))
            TestContext.WriteLine($"differs (funds only expected): {Cut(a)}  ->  {Cut(b)}");
        AssertSameState(single.Select(WithoutFunds).ToList(), threaded.Select(WithoutFunds).ToList(), "threaded against single-threaded");
    }
}
