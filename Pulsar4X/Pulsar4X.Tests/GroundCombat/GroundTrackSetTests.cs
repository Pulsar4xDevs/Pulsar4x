using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Vehicles with several sets of tracks: where each set stands, its own settings, what it weighs and carries, and what the loss of one does.</summary>
[TestFixture]
public class GroundTrackSetTests
{
    const string Track = "tank-track";
    readonly ModDataStore _data = new();

    [OneTimeSetUp]
    public void Basemod() => new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);

    /// <summary>The stock tank with so many sets of tracks.</summary>
    /// <param name="set">Settings of its tracks: "WidthPercent" for all sets, "WidthPercent.2" for the second.</param>
    /// <param name="at">Where the player put the left track of a set.</param>
    GroundDesignBlueprint Tank(int sets, Dictionary<string, double>? set = null, params (int Set, double XM, double YM)[] at)
    {
        var stock = _data.GroundDesigns["tank"];
        return GroundDesigner.Draft(new GroundDesignSpec("Test", "", stock.Components.Where(c => c != Track).Concat(Enumerable.Repeat(Track, sets)).ToList(), 1)
        {
            CustomHull = stock.CustomHull!.Asked! with { Places = at.Select(a => new GroundPartPlace(Track, 2 * a.Set - 1, a.XM, a.YM, 0)).ToList() },
            Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { [Track] = set ?? new() },
            AmmoPickedFor = stock.Components.Where(c => _data.GroundComponents[c].Kind == GroundComponentKind.Gun).ToList(),
        }, _data, "test", 1);
    }

    List<GroundPlacedPartView> Tracks(GroundDesignBlueprint design)
        => GroundCustomHull.ViewOf(design.CustomHull!, design.CustomHull!.Spec, design.PartsIn(_data)).Parts.Where(p => p.Place.Component == Track).ToList();

    double KPa(GroundDesignBlueprint design) => GroundGoing.PressureKPa(design.PartsIn(_data).ToList());
    double Kg(GroundDesignBlueprint design) => design.PartsIn(_data).Sum(p => p.MassKg);
    static double Foot(GroundPlacedPartView track) => track.Place.ZM - track.SizeM[2] / 2;

    /// <summary>Left and right alike, all on the same ground and clear of one another.</summary>
    void IsSound(GroundDesignBlueprint design, int sets, string what)
    {
        Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, what);
        var tracks = Tracks(design);
        Assert.That(tracks.Select(t => t.Set), Is.EqualTo(Enumerable.Range(1, sets).SelectMany(s => new[] { s, s })), what);
        Assert.That(tracks.Any(t => t.Overlaps), Is.False, what);
        foreach (var set in tracks.GroupBy(t => t.Set).Select(s => s.ToList()))
        {
            Assert.That((set[0].Place.XM, set[0].Place.YM, set[0].Place.ZM), Is.EqualTo((set[1].Place.XM, -set[1].Place.YM, set[1].Place.ZM)), what);
            Assert.That(set[0].Place.YM, Is.Positive, what);
            Assert.That(set[0].SizeM, Is.EqualTo(set[1].SizeM), what);
        }
        Assert.That(tracks.Max(Foot) - tracks.Min(Foot), Is.LessThan(0.003), what);
    }

    [Test]
    public void TheStockTank_HasOneSet_BesideItsHull_AtTheUsualPressure()
    {
        var tank = Tank(1);
        IsSound(tank, 1, "stock");
        Assert.That(Foot(Tracks(tank)[0]), Is.Zero.Within(0.003), "on the floor of the hull");
        Assert.That(KPa(tank), Is.EqualTo(KPa(_data.GroundDesigns["tank"])).Within(1e-6));
        Assert.That(KPa(tank), Is.EqualTo(120.6).Within(1).Percent, "the usual one of tracks in groundCombat.json");
    }

    /// <summary>As on the Object 279: four tracks side by side under the hull.</summary>
    [TestCase(2), TestCase(3), TestCase(4)]
    public void FurtherSets_StandInsideTheFirst_UnderTheHull(int sets)
    {
        var (one, more) = (Tank(1), Tank(sets));
        IsSound(more, sets, $"{sets} sets");
        var left = Tracks(more).Where(t => t.Place.YM > 0).ToList();
        Assert.That(left.Select(t => t.Place.YM), Is.Ordered.Descending);
        Assert.That(left.All(t => t.Place.ZM + t.SizeM[2] / 2 < 0), Is.True, "under the floor");
        Assert.That(more.CustomHull!.Hull.Hull!.Blocks.Where(b => b.Name.StartsWith("track frame")).Select(b => b.Open), Is.EqualTo(new[] { true }), "one frame round them, that is not drawn");
        Assert.That(GroundSceneBuilder.Build(more, _data).Roles.Keys.Count(k => k.StartsWith(Track)), Is.EqualTo(2 * sets));

        double track = _data.GroundComponents[Track].MassKg;
        Assert.That(more.GearIn(_data).Where(p => p.UniqueID == Track).Sum(p => p.MassKg), Is.EqualTo(2 * sets * track).Within(1e-6));
        Assert.That(Kg(more), Is.GreaterThan(Kg(one) + (2 * sets - 2) * track));
        Assert.That(ArmyRaising.CostOf(more, _data).KitKg, Is.GreaterThan(ArmyRaising.CostOf(one, _data).KitKg));
        Assert.That(KPa(more), Is.LessThan(KPa(one)));
        // The same ground under each track.
        Assert.That(KPa(more) / KPa(one), Is.EqualTo(Kg(more) / Kg(one) / sets).Within(1e-6));
    }

    [Test]
    public void SetsInLine_StandBesideTheHull()
    {
        var at = Tracks(Tank(1))[0];
        double half = at.SizeM[0] / 2 + 0.1;
        var tank = Tank(2, null, (1, half, at.Place.YM), (2, -half, at.Place.YM));
        IsSound(tank, 2, "in line");
        Assert.That(Tracks(tank).Select(t => t.Place.XM), Is.EqualTo(new[] { half, half, -half, -half }).Within(0.001));
        Assert.That(Foot(Tracks(tank)[0]), Is.Zero.Within(0.003));
        Assert.That(tank.CustomHull!.Hull.Hull!.Blocks.Any(b => b.Name.StartsWith("track frame")), Is.False);
    }

    [Test]
    public void ASetThatIsMoved_TakesItsOtherSideAlong_AndNeverMeetsItself()
    {
        var at = Tracks(Tank(1))[0].Place;
        var back = Tank(1, null, (1, at.XM - 0.5, at.YM + 0.2));
        IsSound(back, 1, "back and out");
        Assert.That(Tracks(back)[0].Place.XM, Is.EqualTo(at.XM - 0.5).Within(0.001));
        Assert.That(Tracks(back)[0].Place.YM, Is.EqualTo(at.YM + 0.2).Within(0.001));
        Assert.That(Foot(Tracks(back)[0]), Is.Zero.Within(0.003), "still beside the hull");

        var inwards = Tank(1, null, (1, at.XM, 0));
        IsSound(inwards, 1, "to the middle");
        Assert.That(Tracks(inwards)[0].Place.YM - Tracks(inwards)[0].SizeM[1] / 2, Is.EqualTo(0.15).Within(0.002), "a gap between the sides");
        Assert.That(Foot(Tracks(inwards)[0]), Is.LessThan(-0.5), "under the hull");
    }

    /// <summary>Two sets that the player puts into one another are said to be, by their sets.</summary>
    [Test]
    public void SetsInOnePlace_AreFlagged()
    {
        var tank = Tank(2, null, (1, 0, 1), (2, 0.3, 1.1));
        Assert.That(GroundDesigner.Problem(tank, 1, _data), Does.Contain("set 1").And.Contain("set 2").And.Contain("in the same place"));
    }

    [Test]
    public void ASettingOfOneSet_IsOfThatSetOnly()
    {
        var usual = Tracks(Tank(2));
        var tank = Tank(2, new() { ["Wheels.2"] = 4, ["WidthPercent.2"] = 150, ["HeightPercent.1"] = 120 });
        IsSound(tank, 2, "own settings");
        var gear = tank.GearIn(_data).Where(p => p.UniqueID == Track).ToList();
        Assert.That(gear.Select(g => g.Wheels), Is.EqualTo(new[] { 6, 6, 4, 4 }));
        var sizes = Tracks(tank).Select(t => t.SizeM).ToList();
        Assert.That(sizes[0].Take(2), Is.EqualTo(usual[0].SizeM.Take(2)));
        Assert.That(sizes[2][1], Is.EqualTo(1.5 * usual[2].SizeM[1]).Within(0.002));
        Assert.That(sizes[2][0], Is.LessThan(usual[2].SizeM[0]));
        Assert.That(sizes[0][2], Is.EqualTo(1.2 * usual[0].SizeM[2]).Within(0.002));
        Assert.That(sizes[2][2], Is.EqualTo(usual[2].SizeM[2]));
        var facts = GroundFittings.Told(_data.GroundComponents[Track], 2, tank.Fittings![Track].ToDictionary(v => v.Key, v => v.Value), _data).Facts;
        Assert.That(facts.Select(f => f.Value), Has.Some.Contains("Set 1: ").And.Some.Contains("Set 2: "));
    }

    [Test]
    public void AtMostFourSets_OfAKind()
        => Assert.That(GroundDesigner.Problem(Tank(5), 1, _data), Is.Not.Null.And.Not.Empty);

    /// <summary>More ground under it for its length, but not as much as with more road wheels; and it weighs more.</summary>
    [Test]
    public void ALongerTrack_SpreadsTheWeight_LessThanOneWithMoreWheels()
    {
        var (usual, longer) = (Tank(1), Tank(1, new() { ["LengthPercent"] = 150 }));
        IsSound(longer, 1, "longer");
        double size = Tracks(usual)[0].SizeM[0];
        Assert.That(Tracks(longer)[0].SizeM[0], Is.EqualTo(1.5 * size).Within(0.01));
        var wheels = Enumerable.Range(7, 6).Select(n => Tank(1, new() { ["Wheels"] = n })).First(t => Tracks(t)[0].SizeM[0] >= 1.5 * size - 0.01);
        Assert.That(new[] { KPa(wheels), KPa(longer), KPa(usual) }, Is.Ordered.Ascending.And.Unique);
        Assert.That(Kg(longer), Is.GreaterThan(Kg(usual)));
    }

    [Test]
    public void AHigherTrack_UnderTheHull_LiftsIt()
        => Assert.That(Foot(Tracks(Tank(2, new() { ["HeightPercent"] = 150 }))[0]), Is.LessThan(Foot(Tracks(Tank(2))[0]) - 0.1));

    /// <summary>They follow from the road wheels and the length of the track, and nobody sets them.</summary>
    [TestCase(6, 100, 3), TestCase(2, 100, 1), TestCase(4, 100, 2), TestCase(12, 100, 6), TestCase(6, 180, 5), TestCase(2, 180, 2), TestCase(12, 180, 9)]
    public void ReturnRollers_GoByRoadWheelsAndLength(int wheels, double length, int rollers)
    {
        var track = Tank(1, new() { ["Wheels"] = wheels, ["LengthPercent"] = length }).GearIn(_data).First(p => p.UniqueID == Track);
        Assert.That(GroundDesignPreview.ReturnRollers(track), Is.EqualTo(rollers));
        Assert.That(GroundFittings.TemplateOf(track, _data)!.Properties.Select(p => p.Id), Has.None.EqualTo("Rollers").And.None.EqualTo("Drive"));
    }

    /// <summary>Saves and profiles from when return rollers and the end of the sprocket were set, on tracks and on the light tracks before them: they load, and those values are dropped.</summary>
    [Test]
    public void OldSavesAndProfiles_WithRollersAndASprocketEnd_Load_AndDropThem()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var start = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(start, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(start), 12345))!.Value;
        var (game, player) = (created.game, created.faction.Id);
        var data = game.StartingGameData;
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);

        var stock = data.GroundDesigns["troop-carrier"];
        GroundDesignSpec Of(string name, params string[] tracks) => new(name, "", stock.Components.Where(c => c != Track).Concat(tracks).ToList(), 1) { CustomHull = stock.CustomHull!.Asked! with { Material = "steel" } };
        var specs = new[] { Of("heavy", Track, Track), Of("light", "light-track"), Of("both", Track, "light-track") };
        foreach (var spec in specs)
            data.GroundDesigns[$"design-{player}-{spec.Name}"] = GroundDesigner.Draft(spec, data, $"design-{player}-{spec.Name}", player);
        Dictionary<string, double> Old() => new() { ["Rollers"] = 6, ["Drive"] = 1, ["Rollers.2"] = 0, ["Drive.2"] = 0 };
        void IsClean(GroundDesignBlueprint design, ModDataStore now, GroundDesignBlueprint was, string what)
        {
            Assert.That(GroundDesigner.Problem(design, 1, now), Is.Null, what);
            Assert.That(design.Components, Does.Not.Contain("light-track"), what);
            Assert.That(design.Fittings!.SelectMany(f => f.Value.Keys).Where(k => k.StartsWith("Rollers") || k.StartsWith("Drive")), Is.Empty, what);
            Assert.That(design.PartsIn(now).Sum(p => p.MassKg), Is.EqualTo(was.PartsIn(data).Sum(p => p.MassKg)).Within(0.5).Percent, what);
        }

        // As it was written then.
        var json = JObject.Parse(Game.Save(game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        var fitting = (JObject)store["GroundKitTemplates"]!["fitting-track"]!;
        foreach (var (id, usual) in new[] { ("Rollers", 3), ("Drive", 0) })
            ((JArray)fitting["Properties"]!).Add(new JObject { ["Id"] = id, ["Name"] = id, ["Min"] = 0, ["Max"] = 6, ["Step"] = 1, ["Default"] = usual, ["Each"] = true });
        fitting["Formulas"]!["MassKg"] = ((string)fitting["Formulas"]!["MassKg"]!)[..^1] + " + 0.01 * (Rollers - 3))";
        (fitting["Component"]!["Rollers"], fitting["Component"]!["RearDrive"]) = ("=Rollers", "=Drive = 1");
        foreach (string id in new[] { Track, "light-track" })
            (store["GroundComponents"]![id]!["Rollers"], store["GroundComponents"]![id]!["RearDrive"]) = (3, false);
        foreach (var spec in specs)
            store["GroundDesigns"]![$"design-{player}-{spec.Name}"]!["Fittings"] = JObject.FromObject(spec.Components.Where(c => c is Track or "light-track").Distinct().ToDictionary(c => c, _ => Old()));
        var loaded = GameSetup.LoadSaveJson(json.ToString()).Item1;
        foreach (var now in new[] { loaded.StartingGameData, GameSetup.LoadSaveJson(Game.Save(loaded)).Item1.StartingGameData })
        {
            Assert.That(now.GroundKitTemplates["fitting-track"].Properties.Select(p => p.Id), Is.EqualTo(_data.GroundKitTemplates["fitting-track"].Properties.Select(p => p.Id)));
            foreach (var spec in specs)
                IsClean(now.GroundDesigns[$"design-{player}-{spec.Name}"], now, data.GroundDesigns[$"design-{player}-{spec.Name}"], spec.Name);
            Assert.That(now.GroundDesigns["tank"].PartsIn(now).Sum(p => p.MassKg), Is.EqualTo(Kg(_data.GroundDesigns["tank"])).Within(1e-6), "stock");
        }

        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "track-rollers-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            Game WithTech()
            {
                var fresh = Game.Load(new MemoryStream(bytes.ToArray()));
                var known = fresh.Factions[player].Need<FactionInfoDB>().Data;
                known.Unlock("tech-heavy-ordnance");
                known.IncrementTechLevel("tech-heavy-ordnance");
                return fresh;
            }
            var first = WithTech();
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Rollers", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(first, first.Factions[player], folder, profile);
            using (var server = new EngineGameServer(first))
            {
                var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = player }).Session!;
                foreach (var spec in specs)
                    Assert.That(server.SubmitCommand(session, new SaveGroundDesignCommand(player, spec)).RejectionReason, Is.Null.Or.Empty, spec.Name);
            }
            var old = FactionProfileStore.Load(folder, profile)!;
            Assert.That(old.GroundDesigns, Has.Count.EqualTo(specs.Length));
            foreach (var saved in old.GroundDesigns)
                saved.Fittings = saved.Components.Where(c => c is Track or "light-track").Distinct().ToDictionary(c => c, _ => Old());
            FactionProfileStore.Save(folder, old, profile);

            var next = WithTech();
            FactionProfileLibrary.AttachAndApply(next, next.Factions[player], folder, profile);
            foreach (var spec in specs)
                IsClean(next.StartingGameData.GroundDesigns.Values.Single(d => d.Name == spec.Name), next.StartingGameData, data.GroundDesigns[$"design-{player}-{spec.Name}"], "profile, " + spec.Name);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>What was the light track is this one, set narrower, on smaller wheels and lighter built.</summary>
    [Test]
    public void ALighterBuild_WeighsLess_AndTakesFewerHits_OnTheSameGround()
    {
        GroundComponentBlueprint At(double build) => Tank(1, new() { ["BuildPercent"] = build }).GearIn(_data).First(p => p.UniqueID == Track);
        var (light, heavy) = (At(40), At(100));
        Assert.That(heavy, Is.SameAs(_data.GroundComponents[Track]));
        Assert.That(light.MassKg, Is.EqualTo(0.4 * heavy.MassKg).Within(0.1));
        Assert.That(light.HitPoints, Is.LessThan(heavy.HitPoints));
        Assert.That(light.SizeM, Is.EqualTo(heavy.SizeM));

        var (old, carrier) = (_data.GroundComponents["light-track"], _data.GroundDesigns["troop-carrier"]);
        var now = carrier.GearIn(_data).Where(p => p.UniqueID == Track).ToList();
        Assert.That(now, Has.Count.EqualTo(2));
        Assert.That(now[0].MassKg, Is.EqualTo(old.MassKg).Within(1).Percent);
        Assert.That(now[0].HitPoints, Is.EqualTo(old.HitPoints));
        Assert.That(now[0].SizeM, Is.EqualTo(old.SizeM).Within(0.03));
        Assert.That(old.Superseded, Is.True, "the designer does not offer it");
        TestContext.Out.WriteLine($"carrier {Kg(carrier) / 1000:0.00} t, {KPa(carrier):0.0} kPa; tank {Kg(_data.GroundDesigns["tank"]) / 1000:0.00} t, {KPa(_data.GroundDesigns["tank"]):0.0} kPa");
        TestContext.Out.WriteLine($"tank with two sets {Kg(Tank(2)) / 1000:0.00} t, {KPa(Tank(2)):0.0} kPa; howitzer {Kg(_data.GroundDesigns["self-propelled-howitzer"]) / 1000:0.00} t, {KPa(_data.GroundDesigns["self-propelled-howitzer"]):0.0} kPa");
    }

    [Test]
    public void WithSeveralSets_OneTrackLessSlowsIt_AndNoneOnOneSideStopsIt()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        GroundCondition Of(int sets, params int[] lost) => GroundConditions.Classify(GroundSceneBuilder.Build(Tank(sets), _data),
            lost.Select(n => new ComponentDamage($"{Track}.{n}", 1, 0.5f, false)).ToList(), rules);
        const GroundCondition limps = GroundCondition.TrackOut, stands = GroundCondition.TrackOut | GroundCondition.MobilityOut;

        Assert.That(Of(1, 1), Is.EqualTo(GroundCondition.MobilityOut), "the only one on that side");
        Assert.That(Of(2), Is.EqualTo(GroundCondition.NoEffect));
        Assert.That(Of(2, 1), Is.EqualTo(limps));
        Assert.That(Of(2, 4), Is.EqualTo(limps));
        Assert.That(Of(2, 1, 2), Is.EqualTo(limps), "one left on each side");
        Assert.That(Of(2, 1, 3), Is.EqualTo(stands), "both on the left");
        Assert.That(Of(3, 1, 3), Is.EqualTo(limps));
        Assert.That(Of(3, 2, 4, 6), Is.EqualTo(stands));

        Assert.That(GroundConditions.Add(limps, GroundCondition.WeaponOut), Is.EqualTo(limps | GroundCondition.WeaponOut));
        Assert.That(GroundConditions.Add(limps, limps), Is.EqualTo(stands), "which one it was is not known, so a second hit stops it");
        Assert.That(stands & ~GroundConditions.Repairable, Is.EqualTo(GroundCondition.NoEffect), "mechanics put both right");
        Assert.That((int)(stands | GroundCondition.Out | GroundCondition.Catastrophic), Is.LessThan(GroundConditions.Combinations));
    }
}
