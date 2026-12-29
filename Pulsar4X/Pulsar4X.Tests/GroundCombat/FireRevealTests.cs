using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The chance that aimed fire gives its shooters away, the suppressor against that, and what the playback shows of it.</summary>
[TestFixture]
public class FireRevealTests
{
    const string Slugthrower = "chemical-slugthrower";
    const int Shooter = 1, Target = 101;

    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    GroundFireRevealRulesBlueprint Reveal => _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!.FireReveal!;

    GroundKitDesigner.Kit Make(string template, string preset, params (string Id, double Value)[] changes) => GroundKitDesigner.Make(_data.GroundKitTemplates[template], Spec(template, preset, changes), "test", 1);

    GroundKitSpec Spec(string template, string preset, params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(_data.GroundKitTemplates[template].Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return new GroundKitSpec(preset, template, values);
    }

    double Mm(GroundKitDesigner.Kit kit) => GroundFireReveal.CalibreMm(kit.Part, kit.Rounds, Reveal);

    // ----- the chance -----

    [Test]
    public void TheChance_FallsWithDistance_AndGrowsWithTheCalibre()
    {
        double[] calibres = { 5.56, 7.62, 13, 20, 30, 75, 105 }, ranges = { 30, 100, 300, 600, 1000, 2000 };
        double Chance(double mm, double m) => GroundFireReveal.Chance(mm, 1, m, Reveal);
        foreach (double mm in calibres)
            Assert.That(ranges.Select(m => Chance(mm, m)), Is.Ordered.Descending.And.All.InRange(0.01, Reveal.MostChance), $"{mm} mm");
        foreach (double m in ranges)
            Assert.That(calibres.Select(mm => Chance(mm, m)), Is.Ordered.Ascending, $"{m} m");
        Assert.That(Chance(5.56, 300), Is.LessThan(0.35), "small arms are low");
        Assert.That(Chance(75, 300), Is.GreaterThan(0.75), "tank guns are high");
        Assert.That(GroundFireReveal.Chance(5.56, 0.4, 300, Reveal), Is.EqualTo(0.4 * Chance(5.56, 300)).Within(1e-9));
        Assert.That(GroundFireReveal.Chance(0, 1, 300, Reveal), Is.Zero);
    }

    [Test]
    public void AGunCountsByItsBore_AndALaserByItsPulse()
    {
        Assert.That(Mm(Make(Slugthrower, "Tank cannon", ("He", 0))), Is.EqualTo(105), "its darts are thinner");
        Assert.That(Mm(Make(Slugthrower, "Shotgun")), Is.EqualTo(18.5), "and so are pellets");
        Assert.That(Mm(Make("ground-railgun", "Tank railgun")), Is.EqualTo(60));
        double[] lasers = { Mm(Make("energy-weapon", "Laser rifle")), Mm(Make("energy-weapon", "Vehicle laser")), Mm(Make("energy-weapon", "Laser cannon")) };
        Assert.That(lasers[0], Is.EqualTo(Reveal.LaserMm).Within(1e-9));
        Assert.That(lasers, Is.Ordered.Ascending);
        Assert.That(lasers[2], Is.LessThan(30), "and not by the width of its lens");
        // Stock guns, also one without a template.
        double Stock(string gun) => GroundFireReveal.CalibreMm(_data.GroundComponents[gun], _data.GroundComponents[gun].AlsoFires.Prepend(_data.GroundComponents[gun].Round).Select(r => _data.GroundRounds[r]), Reveal);
        Assert.That((Stock("rifle"), Stock("tank-gun-75mm"), Stock("guided-missile-launcher")), Is.EqualTo((5.56, 75.0, 100.0)));
        _data.GroundComponents["rifle"].TemplateValues.Clear();
        Assert.That(Stock("rifle"), Is.EqualTo(5.56));
    }

    // ----- in a clash -----

    /// <summary>An anti-tank gun that nobody finds by looking fires at trucks that cannot leave, on a plain.</summary>
    static (ClashTestField Field, Func<int, ClashSetup> Setup) Ambush(int steps, double seenShare = 1, string shooter = "anti-tank-gun-team", string design = "anti-tank-gun", double fromM = 1000)
    {
        var field = new ClashTestField(coarse: true);
        field.Rules.Steps = new() { PerBeat = steps, HoldBeats = 100_000 };
        (field.Rules.Drill, field.Rules.Beats, field.Rules.SpotRangeM) = (null, 1, 1e6);
        foreach (var gun in field.Data.GroundDesigns[design].PartsIn(field.Data).Where(p => p.Kind == GroundComponentKind.Gun))
            (gun.FireSeenShare, gun.SpottedShare) = (seenShare, 1e-9);
        field.Renew();
        var terrain = field.Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        var trucks = GroupState.Fresh(Target, field.Data.GroundGroups["supply-column"], 1, new Vec2d(1500 + fromM, 2000), 180, 0, field.Runner);
        trucks = trucks with { Members = trucks.Members.Select(m => m with { Condition = GroundCondition.MobilityOut }).ToList() };
        var guns = GroupState.Fresh(Shooter, field.Data.GroundGroups[shooter], 1, new Vec2d(1500, 2000), 0, 0, field.Runner);
        return (field, seed => new ClashSetup((ulong)seed, 0, terrain, 1.2, new Vec2d(2000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { guns }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { trucks }),
        }));
    }

    static List<GroupSpotted> GaveAway(ClashReport report) => report.Events.OfType<GroupSpotted>().Where(s => s.ByFire).ToList();

    /// <summary>However many steps the beat has, and so however many volleys, as many shooters are spotted as the rule says for the rounds they fired.</summary>
    [TestCase(1, 1.0)]
    [TestCase(5, 1.0)]
    [TestCase(1, 0.4)]
    [TestCase(5, 0.4)]
    public void FireGivesItsShootersAway_AsOftenInStepsAsInWholeBeats(int steps, double seenShare)
    {
        const int seeds = 600;
        var (field, setup) = Ambush(steps, seenShare);
        var gun = field.Data.GroundDesigns["anti-tank-gun"].PartsIn(field.Data).Single(p => p.Kind == GroundComponentKind.Gun);
        double chance = GroundFireReveal.Chance(75, seenShare, 1000, field.Rules.FireReveal!), expected = 0;
        int seen = 0, guns = field.Data.GroundGroups["anti-tank-gun-team"] is { } team ? GroupState.Fresh(1, team, 1, default, 0, 0, field.Runner).Members.Sum(m => m.Count) : 0;
        for (int seed = 1; seed <= seeds; seed++)
        {
            var report = field.Runner.Run(setup(seed));
            var gave = GaveAway(report);
            Assert.That(gave, Has.Count.LessThanOrEqualTo(1));
            Assert.That(gave, Has.All.Matches<GroupSpotted>(s => s is { GroupId: Shooter, Seen: true, At: >= 0 and <= 1 }));
            seen += gave.Count;
            int rounds = report.Events.OfType<GroupFired>().Where(f => f.GroupId == Shooter).Sum(f => f.Rounds);
            expected += (1 - Math.Pow(1 - chance, rounds / (guns * gun.RoundsPerBeat))) / seeds;
        }
        TestContext.Out.WriteLine(FormattableString.Invariant($"{steps} steps, share {seenShare}: {(double)seen / seeds:0.000}, expected {expected:0.000}"));
        Assert.That(expected, Is.GreaterThan(0.1));
        Assert.That((double)seen / seeds, Is.EqualTo(expected).Within(0.07));
    }

    [Test]
    public void LobbedShells_GiveNobodyAway_NorDoesDataWithoutTheRule()
    {
        var (field, setup) = Ambush(5, shooter: "field-howitzer-battery", design: "field-howitzer", fromM: 2500);
        var reports = Enumerable.Range(1, 30).Select(s => field.Runner.Run(setup(s))).ToList();
        Assert.That(reports.Sum(r => r.Events.OfType<GroupShelled>().Count()), Is.GreaterThan(0));
        Assert.That(reports.SelectMany(GaveAway), Is.Empty);

        (field, setup) = Ambush(5);
        field.Rules.FireReveal = null;
        reports = Enumerable.Range(1, 30).Select(s => field.Runner.Run(setup(s))).ToList();
        Assert.That(reports.Sum(r => r.Events.OfType<GroupFired>().Count()), Is.GreaterThan(0));
        Assert.That(reports.SelectMany(GaveAway), Is.Empty);
    }

    [Test]
    public void ASuppressor_LeavesLessOfWhatFiringAddsToTheNextLook()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        Assert.That(GroundFireReveal.SpotShare(1, rules), Is.EqualTo(rules.FiringSpotShare), "as before");
        Assert.That(GroundFireReveal.SpotShare(0.4, rules), Is.EqualTo(1.6).Within(1e-9));
    }

    // ----- the suppressor -----

    [Test]
    public void ASuppressor_IsForSmallArms_AndCostsALittle()
    {
        foreach (string preset in new[] { "Infantry rifle", "Assault rifle", "Marksman rifle", "Sniper rifle", "Machine gun", "Anti-materiel rifle" })
        {
            var (bare, quiet) = (Make(Slugthrower, preset).Part, Make(Slugthrower, preset, ("Suppressor", 1)).Part);
            Assert.That(bare.FireSeenShare, Is.EqualTo(1), preset);
            Assert.That(quiet.FireSeenShare, Is.EqualTo(0.4), preset);
            Assert.That(quiet.MassKg - bare.MassKg, Is.InRange(0.4, 2.5), preset);
            Assert.That(quiet.ExtraGoods.Values.Sum() - bare.ExtraGoods.Values.Sum(), Is.EqualTo(0.5).Within(1e-9), preset);
            Assert.That(quiet.SuppressionPerRound, Is.EqualTo(0.85 * bare.SuppressionPerRound).Within(1e-9), preset);
            Assert.That((quiet.RangeM, quiet.SpreadMrad, quiet.RoundsPerBeat, quiet.PlaceErrorShare), Is.EqualTo((bare.RangeM, bare.SpreadMrad, bare.RoundsPerBeat, bare.PlaceErrorShare)), preset);
        }
        // Too wide, too heavy, or a howitzer: it changes nothing at all.
        foreach (string preset in new[] { "Shotgun", "Autocannon", "Tank cannon", "Howitzer" })
            Assert.That(JToken.DeepEquals(JObject.FromObject(Make(Slugthrower, preset, ("Suppressor", 1)).Part), JObject.FromObject(Make(Slugthrower, preset).Part)), Is.True, preset);
    }

    // ----- the playback -----

    [Test]
    public void ThePlayback_KnowsWhenInTheBeatFireGaveSomebodyAway()
    {
        var (field, setup) = Ambush(5);
        int found = 0;
        foreach (var report in Enumerable.Range(1, 40).Select(s => field.Runner.Run(setup(s))))
        {
            var end = ClashPlayback.Frames(report, 1)[1].Single(g => g.State.Id == Shooter);
            Assert.That(end.FoundAt, Is.EqualTo(GaveAway(report).SingleOrDefault()?.At));
            if (end.FoundAt == null)
                continue;
            found++;
            Assert.That(end.Spotted, Is.True);
            Assert.That(ClashLog.Write(report, field.Data), Does.Contain("gives itself away by its fire"));
        }
        Assert.That(found, Is.GreaterThan(5));
    }

    /// <summary>Group 1 is given away by its fire at 0.4 of the first beat, and stays in sight. Group 2 is in the second beat, and is lost again before that is over. Group 3 is found by a look in the first.</summary>
    static GroundClashPlayer Player()
    {
        GroundGroupFrame Group(double x, bool spotted = false, double? foundAt = null)
            => new(x, 0, 0, true, spotted, false, 5, 0, 100, 0, "steady", "holds", Array.Empty<GroundCountView>(), Array.Empty<GroundCountView>()) { FoundAt = foundAt };
        var frames = new[]
        {
            new[] { Group(0), Group(100), Group(200), Group(300) },
            new[] { Group(0), Group(101, true, 0.4), Group(201), Group(301, true, 0) },
            new[] { Group(0), Group(102, true), Group(202, false, 0.7), Group(302, true) },
            new[] { Group(0), Group(103, true), Group(203), Group(303, true) },
        };
        var groups = Enumerable.Range(0, 4).Select(i => new GroundGroupView(i, "group " + i, "", i == 0 ? 0 : 1, GroundUnitKind.Infantry, 5)).ToArray();
        var log = new[] { new GroundLogLine(0, 1, 0, "1 fires", Array.Empty<GroundLogHit>()), new GroundLogLine(1, 2, 0, "2 fires", Array.Empty<GroundLogHit>()), new GroundLogLine(2, 2, 0, "2 fires on", Array.Empty<GroundLogHit>()) };
        return new GroundClashPlayer(GroundClashView.None(1, 0, "") with { BeatMinutes = 5, Groups = groups, Frames = frames, Log = log }) { SeenBy = 0 };
    }

    [Test]
    public void AnEnemyGivenAwayByItsFire_IsShownFromThenOn()
    {
        var player = Player();
        (int, bool)[] Seen(double at)
        {
            player.Seek(at);
            return player.Shown().Select(g => (g.Index, g.LastSeen)).ToArray();
        }
        Assert.That(Seen(0.3), Is.EqualTo(new[] { (0, false), (3, false) }), "the one found by a look from the start of the beat, as before");
        Assert.That((player.Hidden(1, 0), player.State(1)), Is.EqualTo((true, (GroundGroupFrame?)null)));
        Assert.That(Seen(0.5), Is.EqualTo(new[] { (0, false), (1, false), (3, false) }));
        Assert.That((player.Hidden(1, 0), player.State(1)!.XM), Is.EqualTo((false, 100.0)));
        Assert.That(Seen(1.5), Is.EqualTo(new[] { (0, false), (1, false), (3, false) }));
        Assert.That(Seen(1.8), Is.EqualTo(new[] { (0, false), (1, false), (2, false), (3, false) }), "though it is lost again in the same beat");
        Assert.That(Seen(2), Is.EqualTo(new[] { (0, false), (1, false), (2, true), (3, false) }), "then where it was last seen");
        Assert.That(player.Shown()[2].XM, Is.EqualTo(202));
        Assert.That(Seen(3), Is.EqualTo(new[] { (0, false), (1, false), (2, true), (3, false) }), "at the end");
        Assert.That(player.Clash.Log.Select(l => player.LineText(l)), Is.EqualTo(new[] { "1 fires", "2 fires", "An unseen enemy fires at group 0: no hits." }));
        player.SeenBy = null;
        Assert.That(Seen(0), Has.Length.EqualTo(4), "all units");
    }

    // ----- older saves -----

    [Test]
    public void AnOldSave_GetsTheRuleAndTheSuppressor_AndKeepsItsWeapons()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        var (game, faction) = (created.game, created.faction);
        string mine = GroundKitDesigner.Save(game, faction.Id, Spec(Slugthrower, "Assault rifle") with { Name = "Old rifle" }, out string problem)!;
        Assert.That(problem, Is.Empty);
        Assert.That(GroundKitDesigner.Stats(game, faction.Id, Spec(Slugthrower, "Autocannon")).Hidden, Has.Member("Suppressor"));
        Assert.That(GroundKitDesigner.Stats(game, faction.Id, Spec(Slugthrower, "Shotgun")).Hidden, Is.EqualTo(new[] { "Suppressor" }));

        var json = JObject.Parse(Game.Save(game));
        var old = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        foreach (var rules in ((JObject)old["GroundCombatRules"]!).PropertyValues().OfType<JObject>())
            Assert.That(((JObject)rules["Clash"]!).Remove("FireReveal"), Is.True);
        old["GroundKitTemplates"]![Slugthrower]!["Properties"]!.Single(p => (string?)p["Id"] == "Suppressor").Remove();
        foreach (var part in ((JObject)old["GroundComponents"]!).PropertyValues().OfType<JObject>())
        {
            part.Remove("FireSeenShare");
            (part["TemplateValues"] as JObject)?.Remove("Suppressor");
        }
        double massKg = (double)old["GroundComponents"]![mine]!["MassKg"]!;

        foreach (var loaded in new[] { GameSetup.LoadSaveJson(json.ToString()).Item1, GameSetup.LoadSaveJson(Game.Save(GameSetup.LoadSaveJson(json.ToString()).Item1)).Item1 })
        {
            var data = loaded.StartingGameData;
            var reveal = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!.FireReveal;
            Assert.That(JToken.DeepEquals(JObject.FromObject(reveal!), JObject.FromObject(Reveal)), Is.True);
            var rifle = data.GroundComponents[mine];
            Assert.That((rifle.MassKg, rifle.FireSeenShare, rifle.TemplateValues["CalibreMm"]), Is.EqualTo((massKg, 1.0, 5.5)));
            var again = GroundKitDesigner.Stats(loaded, faction.Id, new GroundKitSpec("Old rifle", Slugthrower, rifle.TemplateValues));
            Assert.That((again.Problem, again.MassKg), Is.EqualTo(("", massKg)), "it opens as it was");
            var quiet = GroundKitDesigner.Stats(loaded, faction.Id, Spec(Slugthrower, "Assault rifle", ("Suppressor", 1)));
            Assert.That((quiet.Problem, quiet.Hidden.Count), Is.EqualTo(("", 0)));
            Assert.That(quiet.MassKg, Is.GreaterThan(massKg));
            Assert.That(new ClashRunner(data, new DuelTables(), null!).PieceOf("rifle-soldier").Weapons.Select(w => (w.SeenMm, w.Gun.FireSeenShare)), Has.All.EqualTo((5.56, 1.0)));
        }
    }
}
