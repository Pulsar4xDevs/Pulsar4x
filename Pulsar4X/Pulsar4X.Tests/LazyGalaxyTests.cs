using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.DataStructures;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The lazy galaxy in a real game: only anchored systems are built at the start, everything else is built when a
/// survey or a jump needs it, on the main thread between steps, and the result never depends on the order things were
/// explored in (Jon: scanning A then B must give what B then A gives).
/// </summary>
[TestFixture]
[NonParallelizable]
public class LazyGalaxyTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";

    static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    static (Game Game, int Faction) NewGame(int seed)
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, seed);
        return (created.Game, created.Faction.Id);
    }

    static (Game Game, int Faction) Reload(string json)
    {
        var (game, faction) = GameSetup.LoadSaveJson(json);
        return (game, faction.Id);
    }

    static void RunDays(Game game, int days, bool threaded = false)
    {
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = threaded;
        var target = game.TimePulse.GameGlobalDateTime.AddDays(days);
        for (int step = 0; step < 50 * days && game.TimePulse.GameGlobalDateTime < target; step++)
        {
            game.TimePulse.TimeStep(target);
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
    }

    static StarSystem Sol(Game game) => game.Systems.Single(s => s.ManagerID == "system-sol");

    static List<JumpPointDB> JumpPoints(StarSystem system) =>
        system.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).ToList();

    static Entity Anomaly(StarSystem system, JumpPointDB jp) =>
        system.GetAllEntitiesWithDataBlob<JPSurveyableDB>().Single(a => a.Id == jp.SurveyAnomalyId);

    /// <summary>
    /// Survey one grav anomaly to completion through the survey processor: a probe of the faction parked on the anomaly
    /// with one point left to go.
    /// </summary>
    static void Survey(Game game, int faction, Entity anomaly)
    {
        var system = (StarSystem)anomaly.Manager!;
        var probe = Entity.Create();
        probe.FactionOwnerID = faction;
        var position = new PositionDB();
        system!.AddEntity(probe, new BaseDataBlob[] { position, new NameDB("survey probe"), MassVolumeDB.NewFromMassAndRadius_m(1, 1) });
        position.SetParent(anomaly);
        position.RelativePosition = Pulsar4X.Orbital.Vector3.Zero;
        if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var jPSurveyableDB)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
        jPSurveyableDB.SurveyPointsRemaining[faction] = 1;
        probe.SetDataBlob(new JPSurveyAbilityDB { Speed = 1000 });
        probe.SetDataBlob(new JPSurveyDB { TargetId = anomaly.Id });
        new JPSurveyProcessor().ProcessEntity(probe, 3600);
        if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var anomalyJPSurveyableDB)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
        Assert.That(anomalyJPSurveyableDB.IsSurveyComplete(faction), Is.True, "the survey should have finished");
    }

    /// <summary>Everything the galaxy decided, keyed by graph id: systems, bodies, jump points and what the faction knows.</summary>
    static List<string> Fingerprint(Game game, int faction)
    {
        var galaxy = game.Galaxy!;
        var lines = new List<string>();
        foreach (int id in galaxy.BuiltIds)
        {
            var system = galaxy.SystemFor(id)!;
            lines.Add($"system {id}: {system.ManagerID} '{system.NameDB.DefaultName}'");
            foreach (var body in system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                         .Select(b => $"  body {b.GetDefaultName()} mass={F((b.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry)}")
                         .OrderBy(x => x, StringComparer.Ordinal))
                lines.Add(body);
            foreach (var jp in JumpPoints(system))
            {
                if (!jp.OwningEntity!.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var pos = positionDB.RelativePosition;
                string destination = jp.DestinationId > 0 && game.GlobalManager.TryGetGlobalEntityById(jp.DestinationId, out var d)
                    ? galaxy.GraphIdOf((StarSystem)d.Manager!)?.ToString() ?? "?"
                    : "stub";
                lines.Add($"  jp -> {jp.TargetStarId} at ({F(pos.X)},{F(pos.Y)}) dest={destination} anomaly={Anomaly(system, jp).GetDefaultName()} found={jp.IsDiscovered.Contains(faction)}");
            }
        }
        if (!game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var known = factionInfoDB.KnownSystems
            .Select(id => game.Systems.First(s => s.ManagerID == id))
            .Select(s => galaxy.GraphIdOf(s)?.ToString() ?? s.ManagerID)
            .OrderBy(x => x, StringComparer.Ordinal);
        lines.Add("known " + string.Join(",", known));
        return lines;
    }

    [Test]
    public void NewGame_BuildsOnlyTheAnchoredSystems_AndEveryJumpPointMatchesTheGraph()
    {
        var (game, _) = NewGame(501);
        var galaxy = game.Galaxy!;
        Assert.That(galaxy, Is.Not.Null);
        Assert.That(galaxy.BuiltIds, Has.All.LessThan(0), "only anchored systems are built at the start");
        Assert.That(game.Systems.Count, Is.EqualTo(galaxy.Graph.Anchors.Count));
        Assert.That(galaxy.Graph.Anchor("system-sol").IsStartingSystem, Is.True, "Sol is a (blueprinted) starting system");

        foreach (int id in galaxy.BuiltIds)
        {
            var system = galaxy.SystemFor(id)!;
            var jps = JumpPoints(system);
            Assert.That(jps.Select(j => j.TargetStarId!.Value), Is.EquivalentTo(galaxy.Graph.LinksOf(id)), system.ManagerID);
            Assert.That(jps, Has.All.Matches<JumpPointDB>(j => j.IsStub == (j.TargetStarId >= 0)), "procedural targets are not built yet; anchored ones (Alpha next to Sol) are linked");
            Assert.That(jps, Has.All.Matches<JumpPointDB>(j => j.SurveyAnomalyId != 0));
            Assert.That(jps, Has.All.Matches<JumpPointDB>(j => j.IsDiscovered.Count == 0), "links are hidden until surveyed");
        }
    }

    [Test]
    public void SurveyingAThenB_GivesTheSameGalaxyAsBThenA_FromTheSameSave()
    {
        // A seed whose Sol has two jump points on different grav anomalies.
        Game game = null!;
        int faction = 0;
        JumpPointDB a = null!, b = null!;
        StarSystem sol = null!;
        for (int seed = 502; seed < 530 && b == null; seed++)
        {
            (game, faction) = NewGame(seed);
            sol = Sol(game);
            var jps = JumpPoints(sol);
            a = jps.First();
            b = jps.FirstOrDefault(j => j.SurveyAnomalyId != a.SurveyAnomalyId)!;
        }
        Assert.That(b, Is.Not.Null, "no seed with two jump points on different anomalies");
        string save = Game.Save(game);
        string anomalyA = Anomaly(sol, a).GetDefaultName(), anomalyB = Anomaly(sol, b).GetDefaultName();

        Survey(game, faction, Anomaly(sol, a));
        Assert.That(a.IsDiscovered.Contains(faction) && !b.IsDiscovered.Contains(faction), Is.True, "anomaly A reveals A's jump point only");
        RunDays(game, 1);
        Survey(game, faction, Anomaly(sol, b));
        RunDays(game, 1);
        var aThenB = Fingerprint(game, faction);

        var (again, faction2) = Reload(save);
        var sol2 = Sol(again);
        var anomalies = sol2.GetAllEntitiesWithDataBlob<JPSurveyableDB>();
        Survey(again, faction2, anomalies.Single(x => x.GetDefaultName() == anomalyB));
        var jps2 = JumpPoints(sol2);
        Assert.That(jps2.Single(j => j.TargetStarId == b.TargetStarId).IsDiscovered.Contains(faction2)
                    && !jps2.Single(j => j.TargetStarId == a.TargetStarId).IsDiscovered.Contains(faction2), Is.True,
            "anomaly B reveals B's jump point only");
        RunDays(again, 1);
        Survey(again, faction2, anomalies.Single(x => x.GetDefaultName() == anomalyA));
        RunDays(again, 1);
        var bThenA = Fingerprint(again, faction2);

        Assert.That(game.Galaxy!.IsBuilt(a.TargetStarId!.Value) && game.Galaxy.IsBuilt(b.TargetStarId!.Value), Is.True,
            "surveying a stub builds its target");
        Assert.That(bThenA, Is.EqualTo(aThenB));
    }

    [Test]
    public void JumpingThroughAStub_BuildsTheTarget_LinksBothSides_AndTheShipArrives()
    {
        var (game, faction) = NewGame(503);
        var sol = Sol(game);
        sol.IncrementExternalObserver();
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
        var gate = JumpPoints(sol).First(j => j.TargetStarId >= 0);
        int target = gate.TargetStarId!.Value;
        Assert.That(game.Galaxy!.IsBuilt(target), Is.False);
        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));   // the galaxy is under test, not the drive

        game.OrderHandler.HandleOrder(ShipJumpAction.Create(ship, gate));
        RunDays(game, 2);

        var built = game.Galaxy.SystemFor(target);
        Assert.That(built, Is.Not.Null, "the jump asked for the target to be built");
        Assert.That(gate.IsStub, Is.False);
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farSide), Is.True);
        Assert.That(farSide.Manager, Is.SameAs(built));
        if (!farSide.TryGetDataBlob<JumpPointDB>(out var jumpPointDB)) throw new KeyNotFoundException(nameof(JumpPointDB));
        Assert.That(jumpPointDB.DestinationId, Is.EqualTo(gate.OwningEntity!.Id), "linked both ways");
        Assert.That(ship.Manager, Is.SameAs(built), "the ship went through");
    }

    [Test]
    public void SaveLoad_KeepsStubsAndPendingBuilds_AndContinuesExactly()
    {
        var (game, faction) = NewGame(504);
        var sol = Sol(game);
        var jp = JumpPoints(sol).First(j => j.TargetStarId >= 0);
        Survey(game, faction, Anomaly(sol, jp)); // the target build is now pending
        Assert.That(game.Galaxy!.PendingBuildIds, Does.Contain(jp.TargetStarId!.Value));
        string json = Game.Save(game);

        var (loaded, loadedFaction) = Reload(json);
        Assert.That(loaded.Galaxy, Is.Not.Null);
        Assert.That(loaded.Galaxy!.PendingBuildIds, Is.EqualTo(game.Galaxy.PendingBuildIds));
        Assert.That(loaded.Galaxy.Settings.ToString(), Is.EqualTo(game.Galaxy.Settings.ToString()));
        for (int i = 0; i < game.Galaxy.Graph.StarCount; i++)
            Assert.That(loaded.Galaxy.Graph.LinksOf(i), Is.EqualTo(game.Galaxy.Graph.LinksOf(i)));
        Assert.That(JumpPoints(Sol(loaded)).Select(j => (j.TargetStarId, j.IsStub)),
            Is.EqualTo(JumpPoints(sol).Select(j => (j.TargetStarId, j.IsStub))));

        RunDays(game, 2);
        RunDays(loaded, 2);
        Assert.That(Fingerprint(loaded, loadedFaction), Is.EqualTo(Fingerprint(game, faction)));
        Assert.That(loaded.Galaxy.IsBuilt(jp.TargetStarId.Value), Is.True);

        // A save with built procedural systems round-trips too.
        var (again, againFaction) = Reload(Game.Save(loaded));
        Assert.That(Fingerprint(again, againFaction), Is.EqualTo(Fingerprint(loaded, loadedFaction)));
    }

    [Test]
    public void ASaveFromAnotherGeneratorVersion_GivesACleanError()
    {
        var (game, _) = NewGame(505);
        string json = Game.Save(game);
        string marker = $"\"GeneratorVersion\":{GalaxyGraph.GeneratorVersion}";
        Assert.That(json, Does.Contain(marker));
        string other = json.Replace(marker, "\"GeneratorVersion\":1");
        var ex = Assert.Throws<UnsupportedSaveException>(() => GameSetup.LoadSaveJson(other));
        Assert.That(ex!.Message, Does.Contain("galaxy generator version 1"));
    }

    [Test]
    public void ThreadedRun_EqualsSingleThreadedRun_WithALazyBuildDuringTheRun()
    {
        List<string> Run(bool threaded)
        {
            var (game, faction) = NewGame(506);
            // Entity ids are process-wide, so a second game in this process is offset; compare from the game's first id.
            int firstId = game.Systems.SelectMany(s => s.GetAllEntites()).Min(e => e.Id);
            foreach (var system in game.Systems) system.IncrementExternalObserver();
            var sol = Sol(game);
            var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
            ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));   // the galaxy is under test, not the drive
            // The build request comes from inside a step, on a system thread when threaded.
            game.OrderHandler.HandleOrder(ShipJumpAction.Create(ship, JumpPoints(sol).Last()));
            RunDays(game, 3, threaded);
            var lines = Fingerprint(game, faction);
            foreach (int id in game.Galaxy!.BuiltIds)
                lines.Add($"ids {id}: " + string.Join(",", game.Galaxy.SystemFor(id)!.GetAllEntites().Select(e => e.Id - firstId).OrderBy(x => x)));
            lines.Add($"ship in {game.Galaxy.GraphIdOf((StarSystem)ship.Manager!)}");
            return lines;
        }

        var single = Run(false);
        var threaded = Run(true);
        Assert.That(single.Count(l => l.StartsWith("system ")), Is.GreaterThan(2), "the jump built a system");
        Assert.That(threaded, Is.EqualTo(single));
    }

    [Test]
    public void BuildsRequestedInTheSameStep_GiveTheSameGalaxy_WhateverTheRequestOrder()
    {
        List<string> Run(Func<int[], int[]> order)
        {
            var (game, faction) = NewGame(509);
            // Entity ids are process-wide, so a second game in this process is offset; compare from the game's first id.
            int firstId = game.Systems.SelectMany(s => s.GetAllEntites()).Min(e => e.Id);
            var galaxy = game.Galaxy!;
            // A stub target of Sol and its neighbours, so the new systems link to Sol and to each other.
            int a = JumpPoints(Sol(game)).First(j => j.TargetStarId >= 0).TargetStarId!.Value;
            int[] ids = new[] { a }.Concat(galaxy.Graph.ProceduralLinksOf(a)).Distinct().Take(3).ToArray();
            Assert.That(ids, Has.Length.EqualTo(3));
            Assert.That(ids.Any(galaxy.IsBuilt), Is.False);

            // All requests land before the next step boundary; RunPendingBuilds is what the time pulse runs there.
            foreach (int id in order(ids))
                galaxy.RequestBuild(id);
            galaxy.RunPendingBuilds();

            Assert.That(ids.All(galaxy.IsBuilt), Is.True);
            Assert.That(galaxy.PendingBuildIds, Is.Empty);
            var lines = Fingerprint(game, faction);
            foreach (int id in galaxy.BuiltIds)
                lines.Add($"ids {id}: " + string.Join(",", galaxy.SystemFor(id)!.GetAllEntites().Select(e => e.Id - firstId).OrderBy(x => x)));
            foreach (int id in ids)
                foreach (var jp in JumpPoints(galaxy.SystemFor(id)!))
                    lines.Add($"jp {id} -> {jp.TargetStarId}: entity {jp.OwningEntity!.Id - firstId} dest {(jp.DestinationId > 0 ? jp.DestinationId - firstId : 0)}");
            lines.Add("systems " + string.Join(",", game.Systems.Select(s => s.ManagerID)));
            return lines;
        }

        var abc = Run(ids => new[] { ids[0], ids[1], ids[2] });
        var cba = Run(ids => new[] { ids[2], ids[1], ids[0] });
        var bca = Run(ids => new[] { ids[1], ids[2], ids[0] });
        Assert.That(abc.Count(l => l.Contains("dest=") && !l.Contains("dest=stub")), Is.GreaterThan(1), "the new systems are linked in");
        Assert.That(cba, Is.EqualTo(abc));
        Assert.That(bca, Is.EqualTo(abc));
    }

    [Test]
    public void ARandomStart_BuildsAProceduralStartingSystem()
    {
        var mods = GameSetup.FindMods("Data");
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        var store = GameSetup.LoadModStore(paths, mods.Select(m => m.Path), Scenario);
        var options = GameSetup.OptionsFromDefaultStart(store, 507) with { SystemId = "random", BodyId = "" };
        var created = GameSetup.Create(store, options);
        Assert.That(created, Is.Not.Null);
        var id = created!.Game.Galaxy!.GraphIdOf(created.System);
        Assert.That(id, Is.Not.Null.And.GreaterThanOrEqualTo(0), "the start is a procedural star");
    }

    [Test]
    public void NewGameGalaxySettings_ReachTheGraph()
    {
        var mods = GameSetup.FindMods("Data");
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        var store = GameSetup.LoadModStore(paths, mods.Select(m => m.Path), Scenario);
        var galaxy = new GalaxyGraphSettings { Shape = GalaxyShape.Spiral, MinLinks = 2, MaxLinks = 4, AverageLinks = 3, StartingSystemLinks = 3 };
        var options = GameSetup.OptionsFromDefaultStart(store, 508) with { MaxSystems = 300, Galaxy = galaxy };
        var game = GameSetup.Create(store, options)!.Game;
        var graph = game.Galaxy!.Graph;
        Assert.That(graph.StarCount, Is.EqualTo(300 - options.EnabledSystems.Count));
        Assert.That(graph.Settings.Shape, Is.EqualTo(GalaxyShape.Spiral));
        Assert.That(Enumerable.Range(0, graph.StarCount).All(i => graph.ProceduralLinksOf(i).Count >= 2), Is.True);
        Assert.That(graph.Anchor("system-sol").AttachStars.Count, Is.EqualTo(3));
    }

    [TestCase(1)]
    [TestCase(77)]
    [TestCase(503)]
    public void AlphaCentauri_IsOneJumpFromSol_InARealGame_AndSurvivesASave(int seed)
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", seed);
        var game = created.Game;
        var graph = game.Galaxy!.Graph;
        int solId = graph.Anchor("system-sol").Id, alphaId = graph.Anchor("system-alpha-centauri").Id;
        Assert.That(graph.JumpsBetween(solId, alphaId, 20), Is.EqualTo(1));
        var gate = JumpPoints(Sol(game)).Single(j => j.TargetStarId == alphaId);
        var alpha = game.Systems.Single(s => s.ManagerID == "system-alpha-centauri");
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var far), Is.True, "both ends built, so linked");
        Assert.That(far.Manager, Is.SameAs(alpha));
        if (!far.TryGetDataBlob<JumpPointDB>(out var farJumpPointDB)) throw new KeyNotFoundException(nameof(JumpPointDB));
        Assert.That(farJumpPointDB.DestinationId, Is.EqualTo(gate.OwningEntity!.Id));

        var (reloaded, _) = Reload(Game.Save(game));
        var g2 = reloaded.Galaxy!.Graph;
        Assert.That(g2.JumpsBetween(g2.Anchor("system-sol").Id, g2.Anchor("system-alpha-centauri").Id, 20), Is.EqualTo(1));
    }

    /// <summary>Alpha Centauri B orbits A (the pack's star Orbit block): about 23.3 AU, eccentricity about 0.52, not on top of A.</summary>
    [Test]
    public void AlphaCentauriB_OrbitsA()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 1).Game;
        var alpha = game.Systems.Single(s => s.ManagerID == "system-alpha-centauri");
        var stars = alpha.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName, StringComparer.Ordinal).ToList();
        Assert.That(stars, Has.Count.EqualTo(2));
        var (a, b) = (stars[0], stars[1]);
        if (!b.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Parent, Is.SameAs(a));
        Assert.That(orbit.SemiMajorAxis / UniversalConstants.Units.MetersPerAu, Is.EqualTo(23.3).Within(0.01));
        Assert.That(orbit.Eccentricity, Is.EqualTo(0.52).Within(0.01));
        if (!b.TryGetDataBlob<PositionDB>(out var bPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!a.TryGetDataBlob<PositionDB>(out var aPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        double apart = (bPositionDB.AbsolutePosition - aPositionDB.AbsolutePosition).Length() / UniversalConstants.Units.MetersPerAu;
        Assert.That(apart, Is.InRange(23.3 * (1 - 0.52), 23.3 * (1 + 0.52)), "B between its periapsis and apoapsis from A");
    }

    [Test]
    public void ASaveWithoutTheOverrideFields_StillLoads_AndMeansNoOverride()
    {
        // A p2 save has no JumpsFrom/Jumps in its AnchorRecords: it must load and recompute the p2 graph.
        var (game, _) = NewGame(506);
        string json = Game.Save(game);
        string old = System.Text.RegularExpressions.Regex.Replace(json, @",?""(JumpsFrom|Jumps)"":(null|""[^""]*""|\d+)", "");
        Assert.That(old, Does.Not.Contain("JumpsFrom"));
        var (loaded, _) = Reload(old);
        var plain = new GalaxyGraph(game.Settings.MasterSeed, game.Galaxy!.Settings,
            game.Galaxy.AnchorRecords.Select(r => new AnchorRequest(r.Name, r.IsStartingSystem, r.Links)));
        Assert.That(loaded.Galaxy!.Graph.Anchors.Select(a => (a.Name, a.Id, string.Join(",", a.AttachStars))),
            Is.EqualTo(plain.Anchors.Select(a => (a.Name, a.Id, string.Join(",", a.AttachStars)))));
    }
}
