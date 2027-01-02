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
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Components that a player adjusts on the unit itself, tracks and wheels that come in pairs, and what research does for the gear that nobody designs.</summary>
[TestFixture]
public class GroundFittingTests
{
    readonly ModDataStore _data = new();
    byte[] _start = Array.Empty<byte>();
    int _red;

    /// <summary>A game in a save from when there was a track for each road wheel, and when a rotor had no number of blades; and a profile from then, and from when the shortest track had 5 road wheels and was there once.</summary>
    [Test]
    public void ATrackCountedByItsRoadWheels_IsOneSetWithAsMany_InASaveAndInAProfile()
    {
        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "track-profiles-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var game = Load(_start);
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Trackers", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(game, game.Factions[_red], folder, profile);
            using (var server = new EngineGameServer(game))
            {
                var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
                Assert.That(server.SubmitCommand(red, new SaveGroundDesignCommand(_red, Spec(game.StartingGameData, "tank", "Long tank", null, ("tank-track", "Wheels.1", 9), ("tank-track", "WidthPercent.1", 120)))).Accepted, Is.True);
            }

            // As it was written then: 9 road wheels were 9 tracks, and the stock tank's 6 were 6.
            var json = JObject.Parse(Game.Save(game));
            var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
            foreach (var design in ((JObject)store["GroundDesigns"]!).Properties().Select(p => p.Value).OfType<JObject>())
                foreach (var one in design["Components"]!.Where(c => (string?)c is "tank-track" or "light-track").ToList())
                    for (int more = (string?)design["Name"] == "Long tank" ? 8 : 5; more > 0; more--)
                        one.AddAfterSelf((string?)one);
            foreach (var design in ((JObject)store["GroundDesigns"]!).Properties().Select(p => p.Value).OfType<JObject>().Where(d => (string?)d["Name"] == "Long tank"))
                design["Fittings"]!["tank-track"] = new JObject { ["WidthPercent"] = 120 };
            var templates = (JObject)store["GroundKitTemplates"]!;
            var fitting = (JObject)templates["fitting-track"]!;
            foreach (var later in fitting["Properties"]!.Where(p => (string?)p["Id"] is not ("WidthPercent" or "WheelPercent")).ToList())
                later.Remove();
            fitting["Formulas"]!["Wheels"] = "Count";
            fitting["Pair"] = new JObject { ["OldPair"] = 6, ["Further"] = 2, ["Least"] = 2, ["Most"] = 12, ["Text"] = "{Wheels:0} road wheels a side" };
            ((JArray)templates["fitting-rotor"]!["Properties"]!).Last!.Remove();
            ((JObject)store["GroundComponents"]!["main-rotor"]!).Remove("Blades");
            var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
            int[] Wheels(ModDataStore of, string name) => Tracks(of.GroundDesigns.Values.Single(d => d.UniqueID == name || d.Name == name), of).Select(t => t.Wheels).ToArray();
            foreach (string stock in new[] { "tank", "troop-carrier", "self-propelled-howitzer" })
                Assert.That(Wheels(data, stock), Is.EqualTo(new[] { 6, 6 }), stock);
            Assert.That(Wheels(data, "Long tank"), Is.EqualTo(new[] { 9, 9 }));
            var long_ = data.GroundDesigns.Values.Single(d => d.Name == "Long tank");
            Assert.That((long_.Components.Count(c => c == "tank-track"), Tracks(long_, data)[0].SizeM[1]), Is.EqualTo((1, 0.456)).Within(1e-9), "one set, as wide as it was");
            Assert.That(data.GroundComponents["main-rotor"].Blades, Is.EqualTo(4));
            var again = GameSetup.LoadSaveJson(Game.Save(GameSetup.LoadSaveJson(json.ToString()).Item1)).Item1.StartingGameData;
            Assert.That((Wheels(again, "tank"), Wheels(again, "Long tank")), Is.EqualTo((new[] { 6, 6 }, new[] { 9, 9 })), "counted anew only once");

            var old = FactionProfileStore.Load(folder, profile)!;
            var saved = old.GroundDesigns.Single(d => d.Name == "Long tank");
            Assert.That((saved.CountsTrackSets, saved.CountsRoadWheels), Is.EqualTo((true, true)));
            saved.Fittings = new();
            foreach (var (countsRoadWheels, tracks) in new[] { (true, 9), (false, 5) })
            {
                (saved.CountsTrackSets, saved.CountsRoadWheels) = (false, countsRoadWheels);
                saved.Components.RemoveAll(c => c.Contains("tank-track"));
                saved.Components.AddRange(Enumerable.Repeat("tank-track", tracks));
                FactionProfileStore.Save(folder, old, profile);
                var next = Load(_start);
                FactionProfileLibrary.AttachAndApply(next, next.Factions[_red], folder, profile);
                Assert.That(Wheels(next.StartingGameData, "Long tank"), Is.EqualTo(new[] { 9, 9 }));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>More blades lift more, weigh more and are a little slower. Four are the rotor of the game data.</summary>
    [Test]
    public void ARotor_HasTwoToSixBlades()
    {
        var usual = _data.GroundComponents["main-rotor"];
        GroundComponentBlueprint With(int blades) => new GroundDesignBlueprint { Components = { "main-rotor" }, Fittings = new() { ["main-rotor"] = new() { ["Blades"] = blades } } }.GearIn(_data).Single();
        var all = Enumerable.Range(2, 5).Select(With).ToList();
        foreach (var r in all)
            TestContext.Out.WriteLine($"{r.Blades} blades: lifts {r.LiftKg} kg, {r.MassKg} kg, {r.AirSpeedMs} m/s, {r.HitPoints} hit points");
        Assert.That(all.Select(r => r.Blades), Is.EqualTo(new[] { 2, 3, 4, 5, 6 }));
        Assert.That(all.Select(r => r.LiftKg), Is.Ordered.Ascending.And.Unique);
        Assert.That(all.Select(r => r.MassKg), Is.Ordered.Ascending.And.Unique);
        Assert.That(all.Select(r => r.AirSpeedMs), Is.Ordered.Descending.And.Unique);
        Assert.That((all[2].LiftKg, all[2].MassKg, all[2].AirSpeedMs, all[2].HitPoints, all[2].Blades), Is.EqualTo((usual.LiftKg, usual.MassKg, usual.AirSpeedMs, usual.HitPoints, usual.Blades)));
    }

    /// <summary>Wheels in front and a short track behind them, clear of one another.</summary>
    [TestCase(2), TestCase(4)]
    public void AHalfTrack_HasItsAxleInFrontOfItsTracks(int wheels)
    {
        var parts = _data.GroundDesigns["troop-carrier"].Components.Where(c => c != "tank-track").Append("truck-axle").Append("tank-track");
        var design = Draft("troop-carrier", parts, ("tank-track", "Wheels", wheels));
        Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null);
        var places = design.CustomHull!.Spec.Places;
        var (axle, track) = (places.Single(p => p.Component == "truck-axle"), places.First(p => p.Component == "tank-track"));
        var gear = design.GearIn(_data).ToList();
        double Half(string id) => gear.First(p => p.UniqueID == id).SizeM[0] / 2;
        Assert.That(axle.XM - Half("truck-axle"), Is.GreaterThan(track.XM + Half("tank-track")));
    }

    GroundClashRulesBlueprint Rules => _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;

    [OneTimeSetUp]
    public void AGame()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _red = created.faction.Id;
        _start = Save(created.game);
    }

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    static Game Load(byte[] save) => Game.Load(new MemoryStream(save));

    static Dictionary<string, IReadOnlyDictionary<string, double>> Set(params (string Part, string Property, double Value)[] values)
        => values.GroupBy(v => v.Part).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, double>)g.ToDictionary(v => v.Property, v => v.Value));

    static GroundDesignSpec Spec(ModDataStore data, string design, string name, IEnumerable<string>? components = null, params (string Part, string Property, double Value)[] values)
        => new(name, data.GroundDesigns[design].Species, (components ?? data.GroundDesigns[design].Components).ToList(), 1) { CustomHull = data.GroundDesigns[design].CustomHull?.Asked, Fittings = Over(data.GroundDesigns[design].Fittings, Set(values)), AmmoPickedFor = data.GroundDesigns[design].Components.Where(c => data.GroundComponents[c].Kind == GroundComponentKind.Gun).ToList() };

    /// <summary>A part that is set here has these settings only; the others stay as the stock design has them.</summary>
    static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Over(IEnumerable<KeyValuePair<string, Dictionary<string, double>>>? stock, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> set)
        => (stock ?? new Dictionary<string, Dictionary<string, double>>()).Where(s => !set.ContainsKey(s.Key)).Select(s => KeyValuePair.Create(s.Key, (IReadOnlyDictionary<string, double>)s.Value)).Concat(set).ToDictionary(s => s.Key, s => s.Value);

    GroundDesignBlueprint Draft(string design, IEnumerable<string>? components = null, params (string Part, string Property, double Value)[] values)
        => GroundDesigner.Draft(Spec(_data, design, "Test", components, values), _data, "test", 1);

    static List<GroundComponentBlueprint> Tracks(GroundDesignBlueprint design, ModDataStore data) => design.GearIn(data).Where(p => p.Wheels > 0).ToList();

    [Test]
    public void ATrack_IsASet_WithAsManyRoadWheelsOnEachSideAsItIsSetTo()
    {
        GroundComponentBlueprint? before = null;
        double tonnes = 0, pressure = double.PositiveInfinity;
        for (int count = 2; count <= 12; count++)
        {
            var design = Draft("tank", null, ("tank-track", "Wheels", count));
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, $"{count}");
            var tracks = Tracks(design, _data);
            Assert.That(tracks.Select(t => t.Wheels), Is.EqualTo(new[] { count, count }), "both sides alike");
            var parts = design.PartsIn(_data).ToList();
            double kg = parts.Sum(p => p.MassKg), now = GroundGoing.PressureKPa(parts);
            TestContext.Out.WriteLine($"{count}: {tracks[0].Wheels} wheels, {tracks[0].SizeM[0]} m, {tracks[0].MassKg} kg each, {kg / 1000:0.0} t in all, {now:0} kPa");
            Assert.That((tracks[0].SizeM[0], tracks[0].MassKg, tracks[0].HitPoints), Is.GreaterThan((before?.SizeM[0] ?? 0, before?.MassKg ?? 0, before?.HitPoints ?? 0)));
            Assert.That(kg, Is.GreaterThan(tonnes));
            Assert.That(now, Is.LessThan(pressure), "more track on the ground");
            (before, tonnes, pressure) = (tracks[0], kg, now);
        }
        Assert.That(new[] { 1, 13 }.Select(n => Tracks(Draft("tank", null, ("tank-track", "Wheels", n)), _data)[0].Wheels), Is.EqualTo(new[] { 2, 12 }), "brought to what it can be");
    }

    /// <summary>One on each side of the hull, level with the other, clear of it and of all that is in it.</summary>
    [TestCase("tank", "tank-track")]
    [TestCase("troop-carrier", "tank-track")]
    [TestCase("self-propelled-howitzer", "tank-track")]
    public void TheTracks_AreOnBothSidesOfTheHull(string design, string track)
    {
        foreach (int count in new[] { 2, 6, 9 })
        {
            var draft = Draft(design, null, (track, "Wheels", count));
            var scene = GroundSceneBuilder.Build(draft, _data);
            var boxes = draft.CustomHull!.Spec.Places.Where(p => p.Component == track).ToList();
            Assert.That(boxes, Has.Count.EqualTo(2));
            Assert.That(boxes[0].YM, Is.EqualTo(-boxes[1].YM).Within(0.002));
            Assert.That(boxes[0].YM, Is.Not.Zero);
            Assert.That((boxes[0].XM, boxes[0].ZM), Is.EqualTo((boxes[1].XM, boxes[1].ZM)));
            Assert.That(GroundDesigner.Problem(draft, 1, _data), Is.Null, "nothing in the way of anything else");
            Assert.That(scene.Roles.Keys, Is.SupersetOf(new[] { track + ".1", track + ".2" }));
        }
    }

    [Test]
    public void TheStarters_HaveOnePairOfTracksOfSixWheels_AndAreAsHeavyAsTheyWere()
    {
        foreach (var (design, track) in new[] { ("tank", "tank-track"), ("troop-carrier", "light-track"), ("self-propelled-howitzer", "tank-track") })
        {
            var stock = _data.GroundDesigns[design];
            var tracks = Tracks(stock, _data);
            Assert.That(tracks.Select(t => t.Wheels), Is.EqualTo(new[] { 6, 6 }), design);
            // The carrier had the light tracks that there were then.
            Assert.That(tracks[0].MassKg, Is.EqualTo(_data.GroundComponents[track].MassKg).Within(0.5).Percent, design);
            Assert.That(tracks[0].HitPoints, Is.EqualTo(_data.GroundComponents[track].HitPoints).Within(1), design);
            Assert.That(tracks[0].SizeM, Is.EqualTo(_data.GroundComponents[track].SizeM).Within(0.03), design);
        }
        // The sandworm has a body of its own, and nothing that is set.
        foreach (var design in _data.GroundDesigns.Values.Where(d => d.UniqueID != "sandworm"))
        {
            Assert.That(design.Fittings, Is.Not.Null, design.UniqueID);
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, design.UniqueID);
        }
    }

    [Test]
    public void AWiderTrack_DoesBetterOnSoftGround_AndThatIsHowFastItGoes()
    {
        var (narrow, wide) = (Draft("tank", null, ("tank-track", "WidthPercent", 70)), Draft("tank", null, ("tank-track", "WidthPercent", 140)));
        double Speed(GroundDesignBlueprint design, SurfaceKind ground)
        {
            var parts = design.PartsIn(_data).ToList();
            return GroundGoing.Share(GroundMobility.Tracks, ground, 0, 0, Rules, GroundGoing.PressureOf(parts, Rules));
        }
        Assert.That(GroundGoing.PressureKPa(wide.PartsIn(_data).ToList()), Is.LessThan(0.7 * GroundGoing.PressureKPa(narrow.PartsIn(_data).ToList())));
        Assert.That(Speed(wide, SurfaceKind.Sand), Is.GreaterThan(1.1 * Speed(narrow, SurfaceKind.Sand)));
        Assert.That(Speed(wide, SurfaceKind.Lowland), Is.EqualTo(Speed(narrow, SurfaceKind.Lowland)), "firm ground carries both");
    }

    /// <summary>Settings of each kind of component, and the figure of the unit that they change.</summary>
    [TestCase("supply-truck", "truck-axle", "TyrePercent", 200)]
    [TestCase("supply-truck", "ammunition-crate", "FillPercent", 150)]
    [TestCase("troop-carrier", "troop-bench", "Seats", 8)]
    [TestCase("landing-ship", "vehicle-deck", "DeckT", 60)]
    [TestCase("troop-carrier", "smoke-dischargers", "Salvos", 3)]
    [TestCase("tank", "shell-rack-75mm-sabot", "FillPercent", 150)]
    [TestCase("anti-air-vehicle", "air-search-radar", "AperturePercent", 150)]
    [TestCase("tank", "gun-sight", "AperturePercent", 150)]
    [TestCase("fighter-jet", "swept-wing", "SpanPercent", 120)]
    [TestCase("attack-jet", "aircraft-wing", "ChordPercent", 120)]
    [TestCase("attack-rotorcraft", "main-rotor", "Blades", 6)]
    public void ASetting_ChangesTheUnit(string design, string part, string property, double value)
    {
        var (before, after) = (Draft(design), Draft(design, null, (part, property, value)));
        Assert.That(GroundDesigner.Problem(after, 1, _data), Is.Null);
        double Of(GroundDesignBlueprint d, Func<GroundComponentBlueprint, double> figure) => d.PartsIn(_data).Sum(figure);
        Func<GroundComponentBlueprint, double> changed = part switch
        {
            "truck-axle" => p => p.WheelWideM,
            "ammunition-crate" => ClashRunner.SuppliesOf,
            "troop-bench" => p => p.Seats,
            "vehicle-deck" => p => p.DeckKg,
            "smoke-dischargers" => p => p.SelfSmokeCharges,
            "shell-rack-75mm-sabot" => p => p.Rounds,
            "air-search-radar" => p => p.SpotsShare,
            "gun-sight" => p => 1 - p.PlaceErrorShare,
            _ => p => p.LiftKg,
        };
        Assert.That(Of(after, changed), Is.GreaterThan(Of(before, changed)));
        Assert.That(Of(after, p => p.MassKg), Is.GreaterThan(Of(before, p => p.MassKg)));
        Assert.That(after.Fittings!.Keys, Is.EquivalentTo(_data.GroundDesigns[design].Fittings!.Keys.Append(part)));
        Assert.That(_data.GroundDesigns[design].Fittings!.Keys, Does.Not.Contain(part), "the stock one is as it was");
    }

    [Test]
    public void WornArmour_IsAsThickAsItIsSet()
    {
        var parts = _data.GroundDesigns["rifle-soldier"].Components.Append("rifle-plates").ToList();
        var thick = Draft("rifle-soldier", parts, ("rifle-plates", "ThicknessPercent", 150)).GearIn(_data).Single(p => p.UniqueID == "rifle-plates");
        var usual = _data.GroundComponents["rifle-plates"];
        Assert.That(thick.Layers.Select(l => l.ThicknessMm), Is.EqualTo(usual.Layers.Select(l => 1.5 * l.ThicknessMm)).Within(1e-9));
        Assert.That(thick.MassKg, Is.EqualTo(1.5 * usual.MassKg).Within(0.01));
    }

    /// <summary>Every setting of every component at both of its ends, alone: the figures are sound, and as it comes it is the very component of the game data.</summary>
    [Test]
    public void EverySetting_IsSoundFromEndToEnd()
    {
        foreach (var part in _data.GroundComponents.Values.Where(c => c.Fitting != ""))
        {
            var template = GroundFittings.TemplateOf(part, _data)!;
            GroundDesignBlueprint With(Dictionary<string, double> values) => new() { Components = { part.UniqueID }, Fittings = new() { [part.UniqueID] = values } };
            Assert.That(With(new()).GearIn(_data).First(), Is.SameAs(part));
            foreach (var property in template.Properties)
                foreach (double value in property.Toggle ? new[] { 0.0, 1 } : new[] { property.Min, property.Max })
                {
                    var made = With(new() { [property.Id] = value }).GearIn(_data).First();
                    string what = $"{part.UniqueID}, {property.Id} {value}";
                    // A plain exhaust is in the weight of its engine.
                    Assert.That(made.MassKg, part.MassKg > 0 ? Is.GreaterThan(0) : Is.GreaterThanOrEqualTo(0), what);
                    Assert.That(made.HitPoints > 0, Is.EqualTo(part.HitPoints > 0), what);
                    Assert.That(made.SizeM.Select(s => s > 0), Is.EqualTo(part.SizeM.Select(s => s > 0)), what);
                    Assert.That(GroundFittings.Told(part, 2, new Dictionary<string, double> { [property.Id] = value }, _data).Facts.Select(f => f.Name + f.Value), Has.None.Contains("{").And.None.Contains("NaN"), what);
                }
        }
    }

    [Test]
    public void WhatIsSet_IsSavedWithTheDesign_AndInTheFactionsProfile()
    {
        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "fitting-profiles-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var game = Load(_start);
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Fitters", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(game, game.Factions[_red], folder, profile);
            using var server = new EngineGameServer(game);
            var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
            var spec = Spec(game.StartingGameData, "tank", "Wide tank", null, ("tank-track", "Wheels", 8), ("tank-track", "WidthPercent", 130), ("shell-rack-75mm-he", "FillPercent", 1000));
            var look = server.PreviewGroundDesign(red, spec);
            Assert.That(look.Problem, Is.Empty);
            Assert.That(look.Fitted.Single(f => f.Id == "tank-track").Text, Is.EqualTo("8 road wheels a side, 6.3 m long and 494 mm wide"));
            var saved = server.SubmitCommand(red, new SaveGroundDesignCommand(_red, spec));
            Assert.That(saved.Accepted, Is.True, saved.RejectionReason);

            var view = server.GetGroundForces(red).Designs.Single(d => d.Id == saved.CommandId);
            Assert.That((view.Fittings["tank-track"]["WidthPercent"], view.Fittings["shell-rack-75mm-he"]["FillPercent"]), Is.EqualTo((130.0, 200.0)), "brought to what it can be");

            var next = Load(_start);
            FactionProfileLibrary.AttachAndApply(next, next.Factions[_red], folder, profile);
            foreach (var data in new[] { Load(Save(game)).StartingGameData, next.StartingGameData })
            {
                var made = data.GroundDesigns.Values.Single(d => d.Name == "Wide tank");
                var tracks = Tracks(made, data);
                Assert.That(tracks.Select(t => t.Wheels), Is.EqualTo(new[] { 8, 8 }));
                Assert.That(tracks[0].SizeM[1], Is.EqualTo(1.3 * data.GroundComponents["tank-track"].SizeM[1]).Within(0.001));
                Assert.That(GroundSceneBuilder.Build(made, data).Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(game.StartingGameData.GroundDesigns[saved.CommandId!], game.StartingGameData).Scene.SceneHash));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A save from before this has the designs without fittings, and components that name none. They stay what they were, and the designer reads them as pairs.</summary>
    [Test]
    public void ADesignFromBefore_StaysAsItWas_AndTheDesignerReadsItsTracksAsAPair()
    {
        var json = JObject.Parse(Game.Save(Load(_start)));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        foreach (var design in ((JObject)store["GroundDesigns"]!).Properties().Select(p => p.Value).OfType<JObject>())
        {
            design.Remove("Fittings");
            // One component on each side.
            foreach (var track in design["Components"]!.Where(c => (string?)c is "tank-track" or "light-track").ToList())
                track.AddAfterSelf((string?)track);
        }
        foreach (var part in ((JObject)store["GroundComponents"]!).Properties().Select(p => p.Value).OfType<JObject>())
            foreach (string later in new[] { "Fitting", "Techs", "Wheels", "WheelM", "WheelWideM", "BladeM", "LayerShare", "CrewSkill", "SelfSmokeShare" })
                part.Remove(later);
        var templates = (JObject)store["GroundKitTemplates"]!;
        foreach (var template in templates.Properties().Where(p => p.Name.StartsWith("fitting-")).ToList())
            template.Remove();
        var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        var tank = data.GroundDesigns["tank"];
        Assert.That(tank.Fittings, Is.Null);
        Assert.That(data.GroundComponents["tank-track"].Fitting, Is.EqualTo("fitting-track"), "new designs can be adjusted");
        Assert.That(tank.GearIn(data).Count(p => p.UniqueID == "tank-track"), Is.EqualTo(2));
        Assert.That(tank.PartsIn(data).Sum(p => p.MassKg), Is.EqualTo(_data.GroundDesigns["tank"].PartsIn(_data).Sum(p => p.MassKg)).Within(1));
        Assert.That(GroundSceneBuilder.Build(tank, data).Roles.Keys, Is.SupersetOf(new[] { "tank-track.1", "tank-track.2" }));

        // Two tracks are a set; an odd one gets its other side.
        int Renewed(int count) => GroundFittings.Renewed(Enumerable.Repeat("tank-track", count).ToList(), data).Count;
        Assert.That(new[] { 1, 2, 3, 4, 8, 12 }.Select(Renewed), Is.EqualTo(new[] { 1, 1, 2, 2, 4, 4 }));
        Assert.That(GroundFittings.Renewed(new[] { "gun-wheel", "gun-wheel", "crewman" }, data), Is.EqualTo(new[] { "gun-wheel", "crewman" }));
        Assert.That(GroundFittings.Renewed(new[] { "truck-axle", "truck-axle" }, data), Has.Count.EqualTo(2), "axles were one across the vehicle before too");
    }

    static readonly string[] _fixed = { "medical-kit", "field-glasses", "field-hospital", "field-toolkit", "breaching-kit", "smoke-grenades", "crewman" };

    [TestCaseSource(nameof(_fixed))]
    public void ATech_MakesFixedGearBetter_AndSaysSo(string id)
    {
        var part = _data.GroundComponents[id];
        Assert.That((part.Fitting, part.Template), Is.EqualTo((id == "crewman" ? "fitting-crew" : "", "")), "nobody designs it: a crew has only its posture");
        Assert.That(part.Techs, Is.Not.Empty);
        Assert.That(part.With(null), Is.SameAs(part));
        foreach (var tech in part.Techs)
        {
            Assert.That(_data.Techs.Keys, Does.Contain(tech.Tech));
            Assert.That(GroundTech.Figures, Does.Contain(tech.Property));
            double Of(int level)
            {
                var known = part.With(new Dictionary<string, int> { [tech.Tech] = level });
                Assert.That((known.MassKg, known.UniqueID), Is.EqualTo((part.MassKg, part.UniqueID)));
                return tech.Property switch
                {
                    "MedicalCare" => known.MedicalCare, "RepairSkill" => known.RepairSkill, "SpotsShare" => known.SpotsShare,
                    "SelfSmokeShare" => known.SelfSmokeShare, "CrewSkill" => known.CrewSkill, _ => known.Charge!.TntKg,
                };
            }
            Assert.That(new[] { Of(0), Of(1), Of(2), Of(5) }, Is.Ordered.Ascending.And.Unique);
            Assert.That(GroundTech.Told(part, new Dictionary<string, int> { [tech.Tech] = 1 }, _data).Single(t => t.Name.StartsWith(_data.Techs[tech.Tech].Name)).Value, Does.Contain("without it").And.Contain("At level 2"));
        }
    }

    /// <summary>The figures that a fight reads from a unit, for a faction that has the techs and one that has not.</summary>
    [Test]
    public void WhatAFactionKnows_GoesIntoTheFightWithItsUnits()
    {
        var game = Load(_start);
        var data = game.StartingGameData;
        var info = game.Factions[_red].Need<FactionInfoDB>();
        var techs = _fixed.SelectMany(f => data.GroundComponents[f].Techs).Select(t => t.Tech).Distinct().ToList();
        foreach (string tech in techs.Where(t => !info.Data.Techs.ContainsKey(t)))
            info.Data.Unlock(tech);
        Assert.That(info.Data.Techs.Keys, Is.SupersetOf(techs));
        var before = GroundTech.LevelsOf(game, _red);
        int had = before?.GetValueOrDefault("tech-field-medicine") ?? 0;
        info.Data.IncrementTechLevel("tech-field-medicine");
        info.Data.IncrementTechLevel("tech-crew-drill");
        var after = GroundTech.LevelsOf(game, _red)!;
        Assert.That(after["tech-field-medicine"], Is.EqualTo(had + 1));

        var runner = game.GroundCombat.Runner;
        string tank = "tank";
        double Skill(IReadOnlyDictionary<string, int>? levels) => data.GroundDesigns[tank].PartsIn(data).Select(p => p.With(levels)).Where(p => p.Kind == GroundComponentKind.Crew).Average(p => p.CrewSkill);
        Assert.That(Skill(after), Is.GreaterThan(Skill(before)));
        Assert.That(runner.PieceOf(tank, after), Is.Not.SameAs(runner.PieceOf(tank)));
        Assert.That(runner.PieceOf(tank, null), Is.SameAs(runner.PieceOf(tank)));

        using var server = new EngineGameServer(game);
        var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
        var medic = new GroundDesignSpec("Medic", "species-human", new[] { "uniform", "medical-kit" }, 1);
        // What the fight reads: medics, eyes and smoke.
        foreach (string tech in new[] { "tech-ground-optics", "tech-ground-obscurants" })
            info.Data.IncrementTechLevel(tech);
        after = GroundTech.LevelsOf(game, _red)!;
        string Saved(GroundDesignSpec spec)
        {
            var result = server.SubmitCommand(red, new SaveGroundDesignCommand(_red, spec));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        string medics = Saved(medic), scouts = Saved(new GroundDesignSpec("Scout", "species-human", new[] { "uniform", "rifle", "rifle-magazines", "field-glasses", "smoke-grenades" }, 1));
        runner = game.GroundCombat.Runner;
        Assert.That(runner.PieceOf(medics, after).MedicalCare, Is.GreaterThan(runner.PieceOf(medics).MedicalCare));
        Assert.That((runner.PieceOf(scouts, after).Sight, runner.PieceOf(scouts, after).SelfSmokeShare), Is.GreaterThan((runner.PieceOf(scouts).Sight, runner.PieceOf(scouts).SelfSmokeShare)));
        Assert.That(GroupState.Fresh(1, data.GroundGroups.Values.First(), 1, default, 0, 0, runner).Equipped(game, _red).Techs, Is.EquivalentTo(after));
        Assert.That(server.PreviewGroundDesign(red, medic).Stats.Where(s => s.Section == "Technology").Select(s => s.Name), Has.Some.Contains("Medical kit"));
    }

    /// <summary>A save from before there were rations gets the pack and the box, with their sliders, and its own things stay.</summary>
    [Test]
    public void ASaveFromBeforeRations_GetsThem_AndAnAircraftHasNoUseForThem()
    {
        var json = JObject.Parse(Game.Save(Load(_start)));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        foreach (string id in new[] { "ration-pack", "ration-box" })
        {
            Assert.That(((JObject)store["GroundComponents"]!).Remove(id), Is.True);
            Assert.That(((JObject)store["GroundKitTemplates"]!).Remove("fitting-" + id), Is.True);
        }
        foreach (var part in ((JObject)store["GroundComponents"]!).Properties().Select(p => p.Value).OfType<JObject>())
            part.Remove("RationsKg");
        var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        Assert.That((data.GroundComponents["ration-pack"].RationsKg, data.GroundComponents["ration-box"].RationsKg, data.GroundComponents["supply-rack"].RationsKg), Is.EqualTo((8.0, 60.0, 0.0)));
        Assert.That(new[] { "ration-pack", "ration-box" }.All(id => GroundFittings.TemplateOf(data.GroundComponents[id], data) != null), Is.True);
        Assert.That(data.GroundDesigns.Values.Where(d => d.OwnerFactionId == null).SelectMany(d => d.PartsIn(data)).Sum(p => p.RationsKg), Is.Zero, "no stock design has any");

        var jet = Draft("fighter-jet", _data.GroundDesigns["fighter-jet"].Components.Append("ration-box"));
        Assert.That(GroundDesigner.Problem(jet, 1, _data), Is.EqualTo("Ration box is for a unit on the ground: the crew of an aircraft eats at its base. Take it off."));
    }
}
