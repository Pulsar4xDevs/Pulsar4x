using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;
using SDL3;
using Vector2 = System.Numerics.Vector2;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Sandworms: their bodies, how they fight from under the sand (<see cref="GroundBurrowRulesBlueprint"/>), and how a playback shows them.</summary>
[TestFixture]
[NonParallelizable]
public class SandwormTests
{
    const int Worm = 1;
    static readonly ClashTestField Field = new();
    static GroundBurrowRulesBlueprint Burrow => Field.Rules.Burrow;
    static readonly string[] Patrol = { "rifle-section", "tank-squad", "rifle-section", "anti-tank-gun-team" };

    /// <summary>A worm in the west against groups round the middle. All of it is deep sand, but for the places that <paramref name="rock"/> names.</summary>
    static ClashSetup Hunt(int seed, string[] prey, Func<Vec2d, bool>? rock = null)
    {
        var terrain = Field.Terrain(seed);
        for (int cell = 0; cell < terrain.Ground.Length; cell++)
        {
            bool bare = rock?.Invoke(terrain.MiddleOf(cell)) == true;
            (terrain.Ground[cell], terrain.RegolithM[cell], terrain.Cover[cell], terrain.ObstacleM[cell]) = (bare ? SurfaceKind.Rock : SurfaceKind.Sand, bare ? 0 : 6, 0, 0);
        }
        var crest = terrain.CrestM;
        var groups = prey.Select((id, i) => GroupState.Fresh(101 + i, Field.Data.GroundGroups[id], 1, crest + new Vec2d(0, 200 * i - 100 * (prey.Length - 1)), 180, 1, Field.Runner)).ToList();
        return new ClashSetup(SeedTree.Root(seed), 0, terrain, 1.225, crest, new[]
        {
            new ClashSide("Worms", ClashPlan.Frontal, new Vec2d(0, crest.Y), new[] { GroupState.Fresh(Worm, Field.Data.GroundGroups[SpiceHarvesting.WormGroupId], 1, crest + new Vec2d(-2300, 0), 0, 0, Field.Runner) }),
            new ClashSide("Prey", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), groups),
        });
    }

    static List<string> Log(ClashReport report) => ClashLog.Lines(report, Field.Data).Select(l => l.Text).ToList();

    // ----- the body -----

    [Test]
    public void ItsBody_IsAChainOfSegments_EachAPartThatCanBeHit()
    {
        var design = Field.Data.GroundDesigns[SpiceHarvesting.WormDesignId];
        var parts = design.PartsIn(Field.Data).ToList();
        var target = GroundSceneBuilder.Build(design, Field.Data);
        var hull = target.Scene.Hull!;
        var places = target.Scene.Geometry3D!.Modules;
        var rings = places.Where(p => parts.First(c => p.SlotId.StartsWith(c.UniqueID + ".")).Kind == GroundComponentKind.RunningGear).OrderByDescending(p => p.CenterM.X).ToList();

        Assert.That(rings, Has.Count.EqualTo(12));
        for (int i = 1; i < rings.Count; i++)
            Assert.That(rings[i - 1].CenterM.X - rings[i - 1].HalfExtentsM.X, Is.GreaterThan(rings[i].CenterM.X + rings[i].HalfExtentsM.X), "one behind the other, with room between them for a joint");
        Assert.That(places.Single(p => p.SlotId.StartsWith("sandworm-maws")).CenterM.X, Is.GreaterThan(rings[0].CenterM.X), "the mouth first");
        Assert.That(target.Roles.Values.Count(r => r == GroundPartRole.Crew), Is.EqualTo(5), "what it dies without is spread along it");
        foreach (var part in places)
            for (int end = -1; end <= 1; end += 2)
            {
                double x = part.CenterM.X + end * part.HalfExtentsM.X;
                int next = hull.Stations.ToList().FindIndex(s => s.XM >= x);
                Assert.That(next, Is.GreaterThan(0), part.SlotId);
                var (a, b) = (hull.Stations[next - 1], hull.Stations[next]);
                double radius = a.HalfWidthM + (b.HalfWidthM - a.HalfWidthM) * (x - a.XM) / (b.XM - a.XM);
                double corner = Math.Sqrt(Math.Pow(Math.Abs(part.CenterM.Y) + part.HalfExtentsM.Y, 2) + Math.Pow(Math.Abs(part.CenterM.Z) + part.HalfExtentsM.Z, 2));
                Assert.That(corner, Is.LessThan(radius), $"{part.SlotId} is inside its hide");
            }
    }

    [Test]
    public void ItIsFarLarger_ThanAnythingElseOnTheGround()
    {
        double Mass(string id) => Field.Data.GroundDesigns[id].PartsIn(Field.Data).Sum(p => p.MassKg);
        var (tall, _, _, _) = ClashRunner.SizeOf(GroundSceneBuilder.Build(Field.Data.GroundDesigns[SpiceHarvesting.WormDesignId], Field.Data));
        var hull = GroundSceneBuilder.Build(Field.Data.GroundDesigns[SpiceHarvesting.WormDesignId], Field.Data).Scene.Hull!;
        Assert.That(hull.Stations[^1].XM - hull.Stations[0].XM, Is.EqualTo(210).Within(1e-6));
        Assert.That(tall, Is.EqualTo(22).Within(1e-6));
        Assert.That(Mass(SpiceHarvesting.WormDesignId), Is.InRange(40e6, 60e6));
        Assert.That(Field.Data.GroundDesigns.Keys.Where(d => d != SpiceHarvesting.WormDesignId).Max(Mass), Is.LessThan(Mass(SpiceHarvesting.WormDesignId) / 50));
        Assert.That(Field.Data.GroundDesigns[SpiceHarvesting.WormDesignId].PartsIn(Field.Data).Any(p => p.Kind == GroundComponentKind.Crew || p.Wheels > 0), Is.False, "nobody sits in it, and it has no wheels or tracks");
    }

    [Test]
    public void SmallArmsDoNothingToIt_AndNoSingleShotKillsIt()
    {
        DuelRow Side(string round) => Field.Runner.Sampler is var sampler ? new DuelTables().Get(Field.Data.GroundRounds[round], Field.Data.GroundDesigns[SpiceHarvesting.WormDesignId], sampler).Row(GroundAspect.Side, GroundExposure.Open, 1, Field.Runner.Rules) : null!;
        const GroundCondition any = GroundCondition.Out | GroundCondition.CrewHurt | GroundCondition.MobilityOut | GroundCondition.WeaponOut;
        foreach (string round in new[] { "round-rifle", "round-machine-gun", "round-30mm-ap" })
            Assert.That(Side(round).ShareWithAny(any), Is.Zero, round);
        foreach (string round in new[] { "round-105mm-sabot", "round-guided-missile", "round-top-attack" })
        {
            TestContext.Out.WriteLine($"{round}: hurts it with {Side(round).ShareWithAny(GroundCondition.CrewHurt):P1} of its hits, cripples it with {Side(round).ShareWithAny(GroundCondition.MobilityOut):P1}");
            Assert.That(Side(round).ShareWithAny(GroundCondition.CrewHurt), Is.InRange(0.01, 0.5), round);
            Assert.That(Side(round).ShareWithAny(GroundCondition.Out), Is.Zero, round);
        }
    }

    // ----- the hunt -----

    [Test]
    public void UnderTheSand_NobodyShootsAtIt_AndItComesUpToAttack()
    {
        int attacks = 0, taken = 0, fire = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var report = Field.Runner.Run(Hunt(seed, Patrol.Append("field-howitzer-section").Where(Field.Data.GroundGroups.ContainsKey).ToArray()));
            bool under = false;
            double lastUp = double.NegativeInfinity;
            foreach (var e in report.Events)
                switch (e)
                {
                    case GroupDived x:
                        Assert.That(under, Is.False);
                        under = true;
                        break;
                    case GroupSurfaced x:
                        Assert.That(under, Is.True, "it does not come up twice");
                        Assert.That((x.Beat + x.At - lastUp) * report.BeatMinutes, Is.GreaterThanOrEqualTo(Burrow.BetweenMinutes - 1e-6), "between two attacks it takes its time");
                        (under, lastUp) = (false, x.Beat + x.At);
                        attacks++;
                        break;
                    case GroupFired { TargetId: Worm }:
                    case GroupShelled { TargetId: Worm }:
                        Assert.That(under, Is.False, "there is nothing to aim at");
                        fire++;
                        break;
                    case GroupEngulfed x:
                        taken += x.Swallowed + x.Crushed;
                        break;
                }
            Assert.That(report.Events.OfType<GroupDived>().First().Beat, Is.Zero, "it begins under the sand");
            Assert.That(report.Events.OfType<GroupFired>().Any(f => f.GroupId == Worm), Is.False);
        }
        TestContext.Out.WriteLine($"{attacks} attacks took {taken}; {fire} times somebody fired at it");
        Assert.That(attacks, Is.GreaterThan(12));
        Assert.That(taken, Is.GreaterThan(attacks));
        Assert.That(fire, Is.GreaterThan(0), "while it is up it is fair game");
    }

    [Test]
    public void WhenItHasFed_ItGoesAway()
    {
        var reports = Enumerable.Range(1, 12).Select(seed => Field.Runner.Run(Hunt(seed, Patrol))).ToList();
        foreach (var report in reports)
            Assert.That(report.Events.OfType<GroupEngulfed>().Count(e => e.Swallowed > 0), Is.LessThanOrEqualTo(Burrow.MostMeals));
        Assert.That(reports.SelectMany(Log), Has.Some.Contains("it has fed"));
    }

    [Test]
    public void ItNeverLeavesTheSand_SoRockIsSafe()
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var setup = Hunt(seed, Patrol, at => at.X > 2200);
            var report = Field.Runner.Run(setup);
            Assert.That(report.Events.OfType<GroupSurfaced>(), Is.Empty);
            foreach (var moved in report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Worm))
                Assert.That(setup.Terrain.Ground[setup.Terrain.CellAt(moved.ToM)], Is.EqualTo(SurfaceKind.Sand));
            Assert.That(ClashTestField.Out(report.Sides[1]), Is.Zero);
        }
    }

    [Test]
    public void ItGoesRoundARock_AndItsWayIsInTheReport()
    {
        var crest = Hunt(5, Patrol).Terrain.CrestM;
        var setup = Hunt(5, Patrol, at => Math.Abs(at.X - crest.X + 1000) < 200 && Math.Abs(at.Y - crest.Y) < 500);
        var moves = Field.Runner.Run(setup).Events.OfType<GroupMoved>().Where(m => m.GroupId == Worm && m.Way != null).ToList();
        Assert.That(moves.SelectMany(m => m.Way!).Any(p => Math.Abs(p.PlaceM.Y - crest.Y) >= 500), Is.True, "round its end");
        foreach (var moved in moves)
        {
            Assert.That((moved.Way![0].PlaceM, moved.Way[^1].PlaceM), Is.EqualTo((moved.FromM, moved.ToM)));
            foreach (var (from, to) in moved.Way.Zip(moved.Way.Skip(1)))
            {
                Assert.That(to.At, Is.InRange(from.At, 1 + 1e-9));
                for (double share = 0; share <= 1; share += 0.05)
                    Assert.That(setup.Terrain.Ground[setup.Terrain.CellAt(from.PlaceM + (to.PlaceM - from.PlaceM) * share)], Is.EqualTo(SurfaceKind.Sand));
            }
        }
    }

    [Test]
    public void ThoseWhoSeeWormsign_RunForTheRock()
    {
        int ran = 0;
        for (int seed = 1; seed <= 8; seed++)
        {
            var crest = Hunt(seed, Patrol).Terrain.CrestM;
            var report = Field.Runner.Run(Hunt(seed, Patrol, at => Math.Abs(at.X - crest.X - 300) < 150));
            var sign = report.Events.OfType<WormsignSeen>().ToList();
            Assert.That(sign, Is.Not.Empty);
            ran += report.Events.OfType<GroupActed>().Count(a => a.Action == GroupAction.SeekRock);
            Assert.That(Log(report), Has.Some.StartsWith("Wormsign!"));
        }
        Assert.That(ran, Is.GreaterThan(0));
    }

    [Test]
    public void WithoutSand_ItLiesOnTheGround_AndCrawls()
    {
        var report = Field.Runner.Run(Hunt(3, Patrol, _ => true));
        Assert.That(report.Events.OfType<GroupDived>(), Is.Empty);
        double way = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Worm).Sum(m => (m.ToM - m.FromM).Length);
        Assert.That(way / (48 * report.BeatMinutes * 60), Is.LessThan(0.5), "metres a second");
    }

    [Test]
    public void ItsClash_PlaysBackToTheState_ThatItEndedIn_WhicheverGroupCameFirst()
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var report = Field.Runner.Run(Hunt(seed, Patrol));
            var frames = ClashPlayback.Frames(report, Field.Rules.Beats);
            Assert.That(frames[0].Single(g => g.State.Id == Worm).Buried, Is.True);
            var end = report.Sides.SelectMany(s => s.End).ToDictionary(g => g.Id);
            foreach (var g in frames[^1])
                Assert.That((g.State.PositionM, g.State.Withdrawn, g.State.CountWithAny(GroundCondition.Out)), Is.EqualTo((end[g.State.Id].PositionM, end[g.State.Id].Withdrawn, end[g.State.Id].CountWithAny(GroundCondition.Out))));
            Assert.That(ClashLog.Lines(report, Field.Data).SelectMany(l => l.Hits).Order(), Is.EqualTo(report.Events.Select((e, i) => (e, i)).Where(e => e.e is MemberHit).Select(e => e.i)), "the log has every hit once");
            var backwards = Field.NewRunner(backwards: true).Run(Hunt(seed, Patrol));
            Assert.That(backwards.Sides[1].End.Select(g => (g.PositionM, g.CountWithAny(GroundCondition.Out))), Is.EqualTo(report.Sides[1].End.Select(g => (g.PositionM, g.CountWithAny(GroundCondition.Out)))));
            Assert.That(backwards.Sides[0].End[0].PositionM, Is.EqualTo(report.Sides[0].End[0].PositionM));
        }
        var hit = Enumerable.Range(1, 9).SelectMany(seed => Field.Runner.Run(Hunt(seed, Patrol)).Events).OfType<MemberHit>().First(h => h.ByGroupId == Worm);
        Assert.That(Field.Runner.Replay(hit, Array.Empty<DuelTable>(), out string problem), Is.Null);
        Assert.That(problem, Does.Contain("swallowed or crushed"));
    }

    // ----- on Arrakis -----

    /// <summary>A worm comes for a convoy on Arrakis, and the battle goes on until it is over.</summary>
    static (Game Game, int Faction, int Battle, List<Entity> WormsAfter) OnArrakis()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        var game = created.Game;
        using var scope = game.EnterScope();
        var arrakis = CanopusSpiceTests.Arrakis(game);
        var colony = ColonyFactory.CreateColony(created.Faction, created.Faction.Blob<Factions.FactionInfoDB>().Species.First(), arrakis);
        var surface = Galaxy.BodySurfaces.SurfaceFor(arrakis);
        var site = Enumerable.Range(0, 4000).Select(i => BodySurface.FibonacciPoint(i, 4000)).Select(p => new RoutePoint(Math.Asin(p.z) * 180 / Math.PI, Math.Atan2(p.y, p.x) * 180 / Math.PI))
            .First(p => surface.Sample(p.LatitudeDeg, p.LongitudeDeg).Kind == SurfaceKind.Sand);
        var now = game.TimePulse.GameGlobalDateTime;
        var convoy = GroundArmies.Place(created.Faction.Id, arrakis, site, "Harvester convoy",
            GroundArmies.Fresh(game, new Dictionary<string, int> { [SpiceHarvesting.HarvesterGroupId] = 1, ["tank-squad"] = 2, ["rifle-section"] = 2 }), ArmyPosture.Defend, colony.Id, now);
        SpiceHarvesting.SpawnSandwormNear(game, arrakis, convoy, now);
        Entity? battle = null;
        for (int hours = 1; hours <= 24 * 12; hours++)
        {
            arrakis.Manager.ManagerSubpulses.ProcessSystem(now.AddHours(hours));
            battle ??= arrakis.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().FirstOrDefault();
            if (battle?.Blob<GroundBattleDB>().Battle.Over == true)
                break;
        }
        Assert.That(battle, Is.Not.Null);
        Assert.That(battle!.Blob<GroundBattleDB>().Battle.Over, Is.True, "it does not go on for ever");
        return (game, created.Faction.Id, battle.Id, arrakis.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.FactionOwnerID != created.Faction.Id).ToList());
    }

    [Test]
    public void OnArrakis_ItAttacksFromTheSand_AndIsGoneAfterTheBattle()
    {
        var (game, faction, battle, worms) = OnArrakis();
        using var scope = game.EnterScope();
        Assert.That(worms, Is.Empty, "it goes back under the sand, and does not stay as an army");
        using var screen = new HeadlessClient(game, faction);
        var clash = screen.Client.GetGroundClash(battle, 0);
        Assert.That(clash.Reason, Is.Empty);
        foreach (var line in clash.Log.Take(60))
            TestContext.Out.WriteLine($"{line.Beat}: {line.Text}");
        int worm = clash.Groups.ToList().FindIndex(g => g.Kind == GroundUnitKind.Sandworm);
        Assert.That(clash.Groups[worm].Beast!.Rings, Is.EqualTo(12));
        Assert.That(clash.Frames[0][worm].Buried, Is.True);
        Assert.That(clash.Breaches, Is.Not.Empty);
    }

    [Test]
    public void TheDesigners_OpenWithItsParts()
    {
        var (game, faction, _, _) = OnArrakis();
        using var screen = new HeadlessClient(game, faction);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        Assert.That(GroundForcesSource.Get(screen.Client).Components.Count(c => c.Kind == GroundPartKind.Nerve), Is.EqualTo(1));
        var panel = DesignPanel.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, "sandworm-ganglion");
        screen.Frame(3);
        panel.OpenDesigner(DesignTabs.GroundUnit, SpiceHarvesting.WormDesignId);
        screen.Frame(3);
        panel.CloseDesigner();
        panel.SetActive(false);
        screen.Frame();
    }

    // ----- the playback -----

    /// <summary>A worm that goes east, then north, and comes up at a group for half of the third beat.</summary>
    static GroundClashPlayer Player()
    {
        static GroundGroupFrame At(double x, double y, bool spotted, bool buried, int fit = 1) => new(x, y, 0, true, spotted, false, fit, 0, 100, 0, "steady", "", Array.Empty<GroundCountView>(), Array.Empty<GroundCountView>()) { Buried = buried, Motion = GroundMotion.Advancing };
        const int columns = 60, rows = 40, cells = columns * rows;
        var girth = new[] { new GroundGirthView(0, 8), new GroundGirthView(30, 11), new GroundGirthView(150, 9), new GroundGirthView(210, 1.5) };
        var clash = GroundClashView.None(1, 0, "") with
        {
            BeatMinutes = 5, ObjectiveXM = 1500, ObjectiveYM = 1000, ObjectiveRadiusM = 100,
            Map = new GroundMapView(columns, rows, 50, Enumerable.Range(0, cells).Select(i => 4 * MathF.Sin(i % columns / 3f) + 3 * MathF.Cos(i / columns / 2f)).ToArray(), new float[cells], Enumerable.Repeat(SurfaceKind.Sand, cells).ToArray(), new float[cells], new int[cells], new int[cells]),
            Groups = new[] { new GroundGroupView(1, "worm", "", 0, GroundUnitKind.Sandworm, 1) { Beast = new GroundBeastView(210, 12, girth) }, new GroundGroupView(2, "tanks", "", 1, GroundUnitKind.Armour, 4) },
            Frames = new[]
            {
                new[] { At(300, 600, false, true), At(1400, 1100, true, false, 4) }, new[] { At(900, 600, false, true), At(1400, 1100, true, false, 4) }, new[] { At(1200, 900, false, true), At(1400, 1100, true, false, 4) },
                new[] { At(1500, 1200, false, true), At(1400, 1100, true, false, 2) }, new[] { At(1500, 1700, false, true), At(1400, 1100, true, false, 2) },
            },
            Breaches = new[] { new GroundBreachView(0, 1, 2.3, 2.8, 1400, 1100, 2) },
        };
        return new GroundClashPlayer(clash);
    }

    [Test]
    public void ItsSegments_FollowTheWayThatItCame()
    {
        var player = Player();
        var behind = Enumerable.Range(0, 14).Select(i => i * 15.0).ToArray();
        // It has just turned off to the north-east.
        var lies = player.WormLies(0, 1.2, behind);
        Assert.That(Vector2.Distance(lies[0], player.WormAt(0, 1.2)), Is.LessThan(0.01));
        for (int i = 1; i < lies.Length; i++)
            Assert.That(Vector2.Distance(lies[i - 1], lies[i]), Is.InRange(13.5, 15.01), "no ring gets longer");
        Assert.That(lies[^1].Y, Is.EqualTo(600).Within(0.01), "its tail is still on the way to the east");
        Assert.That(lies[0].Y, Is.GreaterThan(650));
        Assert.That(player.WormLies(0, 0.1, behind)[^1].X, Is.EqualTo(360 - 195).Within(0.5), "straight back from where it began");
    }

    [Test]
    public void ItsEnemies_SeeItsDust_AndItselfOnlyWhileItIsUp()
    {
        var player = Player();
        player.SeenBy = 1;
        bool Seen(double at)
        {
            player.Seek(at);
            return player.Shown().Any(g => g.Index == 0 && !g.LastSeen);
        }
        Assert.That(new[] { 0.5, 1.5, 2.2, 2.9, 3.5 }.Select(Seen), Is.All.False);
        Assert.That(new[] { 2.31, 2.5, 2.79 }.Select(Seen), Is.All.True);
        player.Seek(1.5);
        var dust = player.Wormsign().ToList();
        Assert.That(dust, Has.Count.GreaterThan(20));
        var (x, y) = dust[0].At;
        Assert.That(Vector2.Distance(new((float)x, (float)y), player.WormAt(0, 1.5)), Is.LessThan(20));
        player.SeenBy = 0;
        Assert.That(Seen(1.5), Is.True, "its own side knows where it is");
    }

    [Test]
    public void TheScene_ShowsARidge_ThenTheWormOverItsPrey()
    {
        var player = Player();
        var scene = new GroundScene3D(player);
        uint[] Picture(double at)
        {
            player.Seek(at);
            scene.Camera.Resize(new Vector2(640, 400));
            scene.Camera.Look(player.WormAt(0, at), -60, 24, 500);
            scene.Paint(640, 400, (float)(at % 1), 1, null, -1);
            return (uint[])scene.Picture.Pixels.Clone();
        }
        // Red, green and blue of the lowest byte up; the gums are the only thing there that is so red.
        int Gums(uint[] picture) => picture.Count(p => (p & 255) > 60 && (p & 255) > 2 * ((p >> 8) & 255) && (p & 255) > 2 * ((p >> 16) & 255));
        for (double at = 0; at <= 4; at += 0.07)
            Picture(at);
        Assert.That(scene.Groups, Does.ContainKey(0));
        Assert.That(Gums(Picture(1.5)), Is.LessThan(20), "under the sand");
        Assert.That(Enumerable.Range(0, 8).Max(i => Gums(Picture(2.32 + 0.03 * i))), Is.GreaterThan(20), "its mouth is open");
    }

    // ----- pictures -----

    /// <summary>Pictures to look at, of a clash on Arrakis and of each stage of an attack. Run by name, with a folder for them in SANDWORM_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void Pictures()
    {
        string folder = Environment.GetEnvironmentVariable("SANDWORM_PICTURES") ?? Path.Combine(Path.GetTempPath(), "sandworm-pictures");
        Directory.CreateDirectory(folder);
        const int width = 1600, height = 1000;
        void Draw(GroundClashPlayer player, string name, double at, float yaw, float pitch, float distance, Vector2? look = null)
        {
            var scene = new GroundScene3D(player);
            player.Seek(at);
            scene.Camera.Resize(new Vector2(width, height));
            int worm = player.Clash.Groups.ToList().FindIndex(g => g.Beast != null);
            scene.Camera.Look(look ?? player.WormAt(worm, at), yaw, pitch, distance);
            scene.Paint(width, height, (float)(at % 1), 3, null, -1);
            Save(scene.Picture.Pixels, width, height, Path.Combine(folder, name + ".png"));
        }
        var (game, faction, battle, _) = OnArrakis();
        using var screen = new HeadlessClient(game, faction, 1920, 1080);
        var clash = screen.Client.GetGroundClash(battle, 0);
        var real = new GroundClashPlayer(clash);
        var breach = clash.Breaches[0];
        double lasts = Math.Min(breach.To, breach.From + 0.6) - breach.From;
        Draw(real, "1-wormsign", Math.Max(0.3, breach.From - 0.12), -70, 22, 900);
        foreach (var (name, share) in new[] { ("2-bursts-out", 0.1), ("3-rises", 0.24), ("4-arches-over", 0.5), ("5-dives", 0.78) })
            Draw(real, name, breach.From + share * lasts, -75, 14, 520);
        Draw(real, "6-maw", breach.From + 0.34 * lasts, 10, 5, 330);
        Draw(real, "7-overview", breach.From + 0.4 * lasts, -90, 40, 2600);
        Draw(Player(), "8-ridge-bends", 1.25, -60, 35, 800);
        var window = GroundBattleWindow.GetInstance();
        window.Open(battle, 0);
        foreach (var (name, at) in new[] { ("9-map-wormsign", Math.Max(0.3, breach.From - 0.1)), ("10-map-attack", breach.From + 0.1) })
        {
            screen.Frame(2);
            ((GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!).Seek(at);
            screen.Frame(4);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        window.SetActive(false);
    }

    static void Save(uint[] pixels, int width, int height, string path)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        var surface = SDL.CreateSurfaceFrom(width, height, SDL.PixelFormat.ABGR8888, handle.AddrOfPinnedObject(), width * 4);
        Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
        SDL.DestroySurface(surface);
        handle.Free();
    }
}
