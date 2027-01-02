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
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Heavy and light tracks are one part: what of it waits for Heavy Ordnance, and how saves and profiles with the two parts come over to it.</summary>
[TestFixture]
public class GroundTrackMergeTests
{
    const string Track = "tank-track", Light = "light-track", Ordnance = "tech-heavy-ordnance";

    byte[] _start = null!;
    int _player;

    [OneTimeSetUp]
    public void EarlyTechStart()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        using var bytes = new MemoryStream();
        Game.Save(created.game, bytes);
        (_start, _player) = (bytes.ToArray(), created.faction.Id);
    }

    Game Load() => Game.Load(new MemoryStream(_start));

    static List<GroundComponentBlueprint> Tracks(GroundDesignBlueprint design, ModDataStore data) => design.GearIn(data).Where(GroundHullLayout.IsTrack).ToList();
    static double Kg(GroundDesignBlueprint design, ModDataStore data) => design.PartsIn(data).Sum(p => p.MassKg);
    static double KPa(GroundDesignBlueprint design, ModDataStore data) => GroundGoing.PressureKPa(design.PartsIn(data).ToList());

    /// <summary>The stock carrier with these tracks, as a design of the player's.</summary>
    static GroundDesignSpec Carrier(ModDataStore data, string name, string[] tracks, Dictionary<string, Dictionary<string, double>> set, params GroundPartPlace[] places)
    {
        var stock = data.GroundDesigns["troop-carrier"];
        return new GroundDesignSpec(name, "", stock.Components.Where(c => c != Track).Concat(tracks).ToList(), 1)
        {
            CustomHull = stock.CustomHull!.Asked! with { Material = "steel", Places = places },
            Fittings = set.ToDictionary(s => s.Key, s => (IReadOnlyDictionary<string, double>)s.Value),
        };
    }

    [Test]
    public void WideAndHeavySets_WaitForHeavyOrdnance_AndLightOnesDoNot()
    {
        var game = Load();
        var part = game.StartingGameData.GroundComponents[Track];
        string? Lacks(params (string Id, double Value)[] set) => GroundTech.Lacks(part, set.ToDictionary(s => s.Id, s => s.Value), game, _player);
        Assert.That(part.NeedsTech, Is.Empty);
        Assert.That(Lacks(("BuildPercent", 35)), Is.Null);
        Assert.That(Lacks(("WheelPercent", 90), ("WidthPercent", 95), ("BuildPercent", 37)), Is.Null, "the set of the stock carrier");
        Assert.That(Lacks(), Is.EqualTo("Weight of a track set over 2,000 kg: Requires Heavy Ordnance"));
        Assert.That(Lacks(("BuildPercent", 30), ("WidthPercent", 105)), Is.EqualTo("Track width over 100 %: Requires Heavy Ordnance"));
        Assert.That(GroundTech.LacksOf(part, new Dictionary<string, double> { ["BuildPercent"] = 35, ["BuildPercent.2"] = 100 }, game, _player, 2).Single().Reason, Does.StartWith("Weight of a track set"), "each set for itself");
        Assert.That(GroundTech.OutOfSight(game, _player), Does.Not.Contain(Track), "it can be set lighter, so it is on the list");
        Assert.That(GroundTech.Lacks(part, null, game, game.GameMasterFaction.Id), Is.Null, "the Space Master");

        var known = game.Factions[_player].Need<FactionInfoDB>().Data;
        known.Unlock(Ordnance);
        known.IncrementTechLevel(Ordnance);
        Assert.That((Lacks(), Lacks(("WidthPercent", 200))), Is.EqualTo(((string?)null, (string?)null)), "the first level opens all of it");
        foreach (string stock in new[] { "tank", "troop-carrier", "self-propelled-howitzer" })
            Assert.That(GroundDesigner.Problem(game.StartingGameData.GroundDesigns[stock], 1, game.StartingGameData), Is.Null, stock);
    }

    /// <summary>A save from before there was one part: the designs are on the new one with their weight, size and pressure, and both kinds on one vehicle stay apart.</summary>
    [Test]
    public void ASaveWithLightTracks_ComesOverToTheOnePart()
    {
        var game = Load();
        var data = game.StartingGameData;
        int n = 0;
        GroundDesignBlueprint Made(string name, string[] tracks, Dictionary<string, Dictionary<string, double>> set, params GroundPartPlace[] places)
        {
            var design = GroundDesigner.Draft(Carrier(data, name, tracks, set, places), data, $"design-{_player}-{100 + ++n}", _player);
            data.GroundDesigns[design.UniqueID] = design;
            return design;
        }
        var before = new[]
        {
            Made("plain", new[] { Light }, new()),
            Made("adjusted", new[] { Light }, new() { [Light] = new() { ["Wheels"] = 7, ["WidthPercent"] = 130, ["WheelPercent"] = 110, ["HeightPercent"] = 120, ["Rollers"] = 1, ["Drive"] = 1 } }),
            Made("placed", new[] { Light, Light }, new() { [Light] = new() { ["Wheels"] = 3, ["WidthPercent.2"] = 150 } }, new(Light, 1, 1.7, 1.4, 0), new(Light, 3, -1.7, 1.4, 0)),
            Made("both", new[] { Track, Light }, new() { [Track] = new() { ["Wheels"] = 3, ["WidthPercent"] = 120 }, [Light] = new() { ["Wheels"] = 4 } }, new(Track, 1, 2, 1.5, 0), new(Light, 1, -2, 1.5, 0)),
            Made("too many", Enumerable.Repeat(Track, 3).Concat(Enumerable.Repeat(Light, 2)).ToArray(), new()),
        };
        Assert.That(before.Take(4).Select(d => GroundDesigner.Problem(d, 1, data)), Is.All.Null);

        // As it was written then: without the setting, and with the tech on the part.
        var json = JObject.Parse(Game.Save(game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        var fitting = (JObject)store["GroundKitTemplates"]!["fitting-track"]!;
        fitting["Properties"]!.Single(p => (string?)p["Id"] == "BuildPercent").Remove();
        fitting.Remove("Limits");
        foreach (string formula in new[] { "MassKg", "HitPoints" })
            fitting["Formulas"]![formula] = ((string)fitting["Formulas"]![formula]!).Replace("* Build ", "").Replace("* (0.46 + 0.54 * Build) ", "");
        ((JObject)store["GroundComponents"]!)[Track]!["Name"] = "Heavy tracks";
        ((JObject)store["GroundComponents"]!)[Track]!["NeedsTech"] = Ordnance;
        ((JObject)store["GroundComponents"]!)[Light]!["Superseded"] = false;
        ((JObject)store["GroundComponents"]!).Remove("spice-processor");

        var loaded = GameSetup.LoadSaveJson(json.ToString()).Item1;
        var again = GameSetup.LoadSaveJson(Game.Save(loaded)).Item1;
        foreach (var now in new[] { loaded.StartingGameData, again.StartingGameData })
        {
            Assert.That((now.GroundComponents[Track].Name, now.GroundComponents[Track].NeedsTech, now.GroundComponents[Light].Superseded), Is.EqualTo(("Tracks", "", true)));
            Assert.That(now.GroundComponents.Keys, Does.Contain("spice-processor"));
            foreach (var was in before.Take(4))
            {
                var design = now.GroundDesigns[was.UniqueID];
                Assert.That(design.Components, Does.Not.Contain(Light), was.Name);
                Assert.That(GroundDesigner.Problem(design, 1, now), Is.Null, was.Name);
                var (old, its) = (Tracks(was, data), Tracks(design, now));
                TestContext.Out.WriteLine($"{was.Name}: {Kg(was, data):0} kg, {KPa(was, data):0.0} kPa -> {Kg(design, now):0} kg, {KPa(design, now):0.0} kPa; {string.Join(", ", design.Fittings![Track])}");
                Assert.That(its.Select(t => t.Wheels), Is.EqualTo(old.Select(t => t.Wheels)), was.Name);
                Assert.That(its.Select(t => (t.Rollers, t.RearDrive)), Is.EqualTo(old.Select(t => (t.Rollers, t.RearDrive))), was.Name);
                Assert.That(its.Select(t => t.MassKg / old[its.IndexOf(t)].MassKg), Is.All.EqualTo(1).Within(0.005), was.Name);
                Assert.That(its.SelectMany(t => t.SizeM).Zip(old.SelectMany(t => t.SizeM), (a, b) => a / b), Is.All.EqualTo(1).Within(0.04), was.Name);
                Assert.That(Kg(design, now), Is.EqualTo(Kg(was, data)).Within(1).Percent, was.Name);
                Assert.That(KPa(design, now), Is.EqualTo(KPa(was, data)).Within(2).Percent, was.Name);
            }
            // Where the player put the sets, under their new numbers.
            Assert.That(now.GroundDesigns[before[2].UniqueID].CustomHull!.Asked!.Places, Is.EqualTo(new GroundPartPlace[] { new(Track, 1, 1.7, 1.4, 0), new(Track, 3, -1.7, 1.4, 0) }));
            Assert.That(now.GroundDesigns[before[3].UniqueID].CustomHull!.Asked!.Places, Is.EqualTo(new GroundPartPlace[] { new(Track, 1, 2, 1.5, 0), new(Track, 3, -2, 1.5, 0) }));
            Assert.That(now.GroundDesigns[before[4].UniqueID].Components.Count(c => c == Light), Is.EqualTo(2), "one part has at most four sets");
        }
    }

    [Test]
    public void AProfileWithLightTracks_ComesOverToTheOnePart()
    {
        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "track-merge-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var game = Load();
            var known = game.Factions[_player].Need<FactionInfoDB>().Data;
            known.Unlock(Ordnance);
            known.IncrementTechLevel(Ordnance);
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Lighters", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(game, game.Factions[_player], folder, profile);
            using (var server = new EngineGameServer(game))
            {
                var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = _player }).Session!;
                var saved = server.SubmitCommand(session, new SaveGroundDesignCommand(_player, Carrier(game.StartingGameData, "Old carrier", new[] { Light }, new() { [Light] = new() { ["Wheels"] = 8 } }, new GroundPartPlace(Light, 1, 0.3, 1.5, 0))));
                Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
            }
            var was = game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Old carrier");
            Assert.That(FactionProfileStore.Load(folder, profile)!.GroundDesigns.Single().Components, Does.Contain(Light));

            var next = Load();
            var learnt = next.Factions[_player].Need<FactionInfoDB>().Data;
            learnt.Unlock(Ordnance);
            learnt.IncrementTechLevel(Ordnance);
            FactionProfileLibrary.AttachAndApply(next, next.Factions[_player], folder, profile);
            var data = next.StartingGameData;
            var now = data.GroundDesigns.Values.Single(d => d.Name == "Old carrier");
            Assert.That((now.Components.Count(c => c == Track), now.Components.Contains(Light)), Is.EqualTo((1, false)));
            Assert.That(Tracks(now, data).Select(t => t.Wheels), Is.EqualTo(new[] { 8, 8 }));
            Assert.That(now.CustomHull!.Asked!.Places.Single(), Is.EqualTo(new GroundPartPlace(Track, 1, 0.3, 1.5, 0)));
            Assert.That(Kg(now, data), Is.EqualTo(Kg(was, game.StartingGameData)).Within(1).Percent);
        }
        finally { Directory.Delete(folder, true); }
    }
}
