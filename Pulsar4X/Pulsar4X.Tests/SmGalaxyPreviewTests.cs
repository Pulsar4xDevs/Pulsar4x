using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

/// <summary>
/// The SM galaxy browser's engine side: the read-only snapshot of the live lazy galaxy, and the detached preview. Jon:
/// nothing done in SM may change the real game; back in normal mode the galaxy, built systems, saves and later
/// generation must be exactly as if SM had never looked.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SmGalaxyPreviewTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";
    static string ModsPath => Path.GetFullPath("Data");

    static Game NewGame(int seed) => GameSetup.NewFromScenario("Data", Scenario, seed).Game;

    static void RunDays(Game game, int days)
    {
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = false;
        var target = game.TimePulse.GameGlobalDateTime.AddDays(days);
        for (int step = 0; step < 50 * days && game.TimePulse.GameGlobalDateTime < target; step++)
        {
            game.TimePulse.TimeStep(target);
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
    }

    static int SolId(Game game) => game.Galaxy!.Graph.Anchor("system-sol").Id;

    /// <summary>An unbuilt procedural star next to Sol, and another one link further out.</summary>
    static (int Near, int Far) TwoUnbuiltStars(Game game)
    {
        var graph = game.Galaxy!.Graph;
        int near = graph.LinksOf(SolId(game)).First(id => id >= 0 && !game.Galaxy.IsBuilt(id));
        int far = graph.LinksOf(near).First(id => id >= 0 && id != near && !game.Galaxy.IsBuilt(id));
        return (near, far);
    }

    /// <summary>
    /// The preview as text for comparing with a build made at another moment: everything, map ids and orbits included,
    /// except the date and the map's positions, which move with the clock (<see cref="SmPreviewMapTests"/> compares those at the same
    /// moment).
    /// </summary>
    static string Json(SmSystemPreview preview) => JsonConvert.SerializeObject(
        preview with { Date = default, Map = preview.Map.Select(m => m with { Position = null }).ToList() }, Formatting.Indented);

    // ---- read-only snapshot ---------------------------------------------------------------

    [Test]
    public void Snapshot_ListsEveryGraphStar_WithLinksAndBuiltState_AndSolAsHome()
    {
        var game = NewGame(611);
        var galaxy = game.Galaxy!;
        var snapshot = new EngineSmGalaxySource(() => game).Snapshot()!;

        Assert.That(snapshot.Stars, Has.Count.EqualTo(galaxy.Graph.StarCount + galaxy.Graph.Anchors.Count));
        Assert.That(snapshot.HomeId, Is.EqualTo(SolId(game)));
        foreach (var star in snapshot.Stars)
        {
            Assert.That(star.Links, Is.EqualTo(galaxy.Graph.LinksOf(star.Id)), "links of " + star.Id);
            Assert.That(star.IsBuilt, Is.EqualTo(galaxy.IsBuilt(star.Id)), "built " + star.Id);
            Assert.That(star.Name, Is.Not.Empty);
        }
        Assert.That(snapshot.Stars.Where(s => s.IsBuilt).Select(s => s.Id), Is.EquivalentTo(galaxy.BuiltIds));
    }

    [Test]
    public void Snapshot_DistancesMatchTheEnginesBreadthFirstSearch()
    {
        var game = NewGame(612);
        var graph = game.Galaxy!.Graph;
        var snapshot = new EngineSmGalaxySource(() => game).Snapshot()!;
        int sol = SolId(game);
        var distances = SmGalaxyBrowserModel.JumpDistances(snapshot, sol);
        foreach (var star in snapshot.Stars)
        {
            int? expected = graph.JumpsBetween(sol, star.Id, snapshot.Stars.Count);
            Assert.That(distances.TryGetValue(star.Id, out int d) ? d : (int?)null, Is.EqualTo(expected), "star " + star.Id);
        }
    }

    [Test]
    public void TakingSnapshots_LeavesTheSaveByteIdentical()
    {
        var game = NewGame(613);
        string before = Game.Save(game);
        var source = new EngineSmGalaxySource(() => game, clock: () => 0);
        source.Snapshot();
        new EngineSmGalaxySource(() => game).Snapshot();
        Assert.That(Game.Save(game), Is.EqualTo(before));
    }

    [Test]
    public void UnbuiltStarsAreListedByNumber_UntilAPreviewShowsTheRealName()
    {
        var game = NewGame(614);
        var (near, far) = TwoUnbuiltStars(game);
        var source = new EngineSmGalaxySource(() => game, () => ModsPath, clock: () => 0);
        string NameOf(int id) => source.Snapshot()!.Stars.Single(s => s.Id == id).Name;
        Assert.That(NameOf(near), Is.EqualTo("Star " + near));
        Assert.That(NameOf(far), Is.EqualTo("Star " + far));

        var preview = source.BeginPreview(near, out _)!.GetAwaiter().GetResult();
        Assert.That(preview.Name, Does.Not.StartWith("Star "));
        Assert.That(NameOf(near), Is.EqualTo(preview.Name), "the list takes the name from the preview");
        Assert.That(NameOf(far), Is.EqualTo("Star " + far));

        game.Galaxy!.RequestBuild(near);
        RunDays(game, 1);
        Assert.That(game.Galaxy.SystemFor(near)!.NameDB.DefaultName, Is.EqualTo(preview.Name), "the previewed name is the built name");
        Assert.That(NameOf(near), Is.EqualTo(preview.Name));
    }

    // ---- detached preview -----------------------------------------------------------------

    [Test]
    public void PreviewThenBuildingForReal_GivesTheSameSystem()
    {
        var game = NewGame(615);
        var (near, _) = TwoUnbuiltStars(game);
        var task = new EngineSmGalaxySource(() => game, () => ModsPath).BeginPreview(near, out var refusal);
        Assert.That(refusal, Is.Null);
        var preview = task!.GetAwaiter().GetResult();
        Assert.That(preview.Bodies, Is.Not.Empty, "the preview generated a system");
        Assert.That(game.Galaxy!.IsBuilt(near), Is.False, "previewing does not build the star in the live game");

        game.Galaxy.RequestBuild(near);
        RunDays(game, 1);
        var real = SmSystemPreviewExtractor.Extract(game, near);
        Assert.That(Json(preview), Is.EqualTo(Json(real)));
    }

    [Test]
    public void Preview_LeavesTheLiveGamesSaveByteIdentical()
    {
        var game = NewGame(616);
        var (near, far) = TwoUnbuiltStars(game);
        string before = Game.Save(game);
        int nextIdBefore = game.NextEntityID;
        var builtBefore = game.Galaxy!.BuiltIds.ToList();
        int systemsBefore = game.Systems.Count;

        var source = new EngineSmGalaxySource(() => game, () => ModsPath);
        source.BeginPreview(near, out _)!.GetAwaiter().GetResult();
        source.BeginPreview(far, out _)!.GetAwaiter().GetResult();

        Assert.That(game.NextEntityID, Is.EqualTo(nextIdBefore), "no ids were taken from the live game's counter");
        Assert.That(game.Galaxy.BuiltIds, Is.EqualTo(builtBefore));
        Assert.That(game.Galaxy.PendingBuildIds, Is.Empty, "nothing was queued");
        Assert.That(game.Systems.Count, Is.EqualTo(systemsBefore), "no system was added to the live game");
        Assert.That(Game.Save(game), Is.EqualTo(before), "the save is byte-identical with and without the previews");
    }

    [Test]
    public void AfterAPreview_TheNextBuiltSystemAndTheRunOnAreTheSame()
    {
        string start = Game.Save(NewGame(619));

        string Run(bool preview, out string system, out SmSystemPreview? previewed)
        {
            var game = Game.Load(start);
            var (near, far) = TwoUnbuiltStars(game);
            previewed = null;
            if (preview)
            {
                var source = new EngineSmGalaxySource(() => game, () => ModsPath);
                previewed = source.BeginPreview(near, out _)!.GetAwaiter().GetResult();
                source.BeginPreview(far, out _)!.GetAwaiter().GetResult();
            }
            game.Galaxy!.RequestBuild(near);
            RunDays(game, 2);
            system = Json(SmSystemPreviewExtractor.Extract(game, near));
            return Comparable(Game.Save(game));
        }

        string with = Run(true, out var systemWith, out var previewed);
        string without = Run(false, out var systemWithout, out _);
        Assert.That(systemWith, Is.EqualTo(systemWithout), "the next built system is the same");
        Assert.That(Json(previewed!), Is.EqualTo(systemWith), "and it is what the preview showed");
        Assert.That(with, Is.EqualTo(without), "the save after building and running on is the same");
    }

    /// <summary>
    /// Two separate games never save byte-identically, preview or not: a load and a run mint identity Guids (the
    /// allowed Guid.NewGuid sites in DeterministicGenerationTests) and the save records wall-clock processing times.
    /// Guids are numbered by first appearance and those timings blanked; everything else, entity ids and RNG state
    /// included, must match exactly. <see cref="TwoRunsWithoutAnyPreview_NeedTheSameNormalising"/> is the control.
    /// </summary>
    static string Comparable(string save)
    {
        var seen = new System.Collections.Generic.Dictionary<string, int>();
        string text = GuidPattern.Replace(save, m =>
        {
            if (!seen.TryGetValue(m.Value, out int n)) seen[m.Value] = n = seen.Count;
            return "guid#" + n;
        });
        return TimingPattern.Replace(text, m => m.Groups[1].Value + "\"-\"");
    }

    static readonly System.Text.RegularExpressions.Regex GuidPattern =
        new("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}");

    static readonly System.Text.RegularExpressions.Regex TimingPattern =
        new("(\"(?:Last(?:Processing|Subtick)Time|(?:Last|Total)PassMicroseconds)\":)(?:\"[^\"]*\"|[0-9.E+-]+)");

    [Test]
    public void TwoRunsWithoutAnyPreview_NeedTheSameNormalising()
    {
        // The control for the test above: the normalising is needed even when SM never looked.
        string start = Game.Save(NewGame(619));
        string Run()
        {
            var game = Game.Load(start);
            var (near, _) = TwoUnbuiltStars(game);
            game.Galaxy!.RequestBuild(near);
            RunDays(game, 2);
            return Game.Save(game);
        }
        string a = Run(), b = Run();
        Assert.That(Comparable(a), Is.EqualTo(Comparable(b)));
        TestContext.WriteLine(a == b ? "raw saves equal" : "raw saves differ (identity Guids / timings) even with no preview");
    }

    [Test]
    public void GeneratingInThisLoadContext_NoLongerShiftsTheLiveGamesIds()
    {
        // The id counters belong to each game (docs/plans/per-game-state.md), so the preview's work can be done on a
        // copy of the save in this load context: the copy takes ids from its own counters, the live game's stay put.
        var live = NewGame(620);
        var (near, _) = TwoUnbuiltStars(live);
        string before = Game.Save(live);
        int nextId = live.NextEntityID;
        int cargoId = live.EntityIDCounter;

        var copyIds = System.Threading.Tasks.Task.Run(() =>
        {
            var copy = Game.Load(before);
            copy.Galaxy!.RequestBuild(near);
            copy.Galaxy.RunPendingBuilds();
            Assert.That(copy.Galaxy.IsBuilt(near), Is.True);
            return copy.NextEntityID;
        }).GetAwaiter().GetResult();

        Assert.That(copyIds, Is.GreaterThan(nextId), "the copy took ids to build the system");
        Assert.That(live.NextEntityID, Is.EqualTo(nextId), "none of them came from the live game's entity counter");
        Assert.That(live.EntityIDCounter, Is.EqualTo(cargoId), "nor its cargo counter");
        Assert.That(Game.Save(live), Is.EqualTo(before), "the live game's save is unchanged");
    }

    [Test]
    public void Preview_IsRefusedForBuiltAndAnchoredStars()
    {
        var game = NewGame(617);
        var source = new EngineSmGalaxySource(() => game, () => ModsPath);
        Assert.That(source.BeginPreview(SolId(game), out var anchored), Is.Null);
        Assert.That(anchored, Does.Contain("Anchored"));
        Assert.That(source.BeginPreview(int.MaxValue, out var missing), Is.Null);
        Assert.That(missing, Is.Not.Null);
    }

    [Test]
    [Explicit("Known limit: the preview's load context is not collected after Game.Load; see SmSystemPreviewIsolation.RunIsolated.")]
    public void ThePreviewContext_IsUnloadedAfterwards()
    {
        var game = NewGame(618);
        var (near, _) = TwoUnbuiltStars(game);
        SmSystemPreviewIsolation.RunIsolated(Game.Save(game), ModsPath, near, out var context);
        for (int i = 0; i < 20 && context.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.That(context.IsAlive, Is.False, "the throwaway copy of the engine was released");
    }
}
