using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The posture of a crew: the room that it takes, the hull round it, and designs from before there were postures.</summary>
[TestFixture]
public class GroundCrewTests
{
    ModDataStore _data = null!;
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void AGame() => _start = ArmyTests.NewWorld(retired: false);

    static int Red(Game game) => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.GetName(c.FactionOwnerID) == "Red home").FactionOwnerID;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    static GroundDesignSpec SpecOf(GroundDesignBlueprint design, CrewPosture? posture) => new("Test", design.Species, design.Components.ToList(), 1)
    {
        CustomHull = design.CustomHull?.Asked,
        Fittings = posture is { } set ? new Dictionary<string, IReadOnlyDictionary<string, double>> { ["crewman"] = new Dictionary<string, double> { ["Posture"] = (double)set } } : new Dictionary<string, IReadOnlyDictionary<string, double>>(),
    };

    static GroundComponentBlueprint CrewOf(GroundDesignBlueprint design, ModDataStore data) => design.GearIn(data).First(p => p.Kind == GroundComponentKind.Crew);

    [Test]
    public void APosture_ChangesTheRoomOfTheCrew_AndNothingElseOfThem()
    {
        var by = Enum.GetValues<CrewPosture>().ToDictionary(p => p, p => CrewOf(GroundDesigner.Draft(SpecOf(_data.GroundDesigns["tank"], p), _data, "test", 1), _data));
        var (reclining, sitting, standing) = (by[CrewPosture.Reclining], by[CrewPosture.Sitting], by[CrewPosture.Standing]);
        Assert.That(by.All(p => p.Value.Posture == p.Key), Is.True);
        Assert.That(new[] { reclining.SizeM[2], sitting.SizeM[2], standing.SizeM[2] }, Is.Ordered.Ascending.And.Unique, "height");
        Assert.That(new[] { standing.SizeM[0], sitting.SizeM[0], reclining.SizeM[0] }, Is.Ordered.Ascending.And.Unique, "depth");
        foreach (var crew in by.Values)
            Assert.That((crew.MassKg, crew.HitPoints, crew.CrewSkill, crew.SizeM[1]), Is.EqualTo((sitting.MassKg, sitting.HitPoints, sitting.CrewSkill, sitting.SizeM[1])));
        Assert.That(sitting, Is.SameAs(_data.GroundComponents["crewman"]), "sitting is as it comes");
        Assert.That(GroundDesigner.Draft(SpecOf(_data.GroundDesigns["tank"], CrewPosture.Sitting), _data, "test", 1).Fittings, Is.Empty);
    }

    static readonly string[] _vehicles = { "supply-truck", "troop-carrier", "tank", "self-propelled-howitzer", "anti-air-vehicle", "fighter-jet", "attack-jet" };

    [Test]
    public void EveryStarterVehicle_CanBeBuilt_WithItsCrewInAnyPosture([ValueSource(nameof(_vehicles))] string vehicle) => Assert.Multiple(() =>
    {
        double Height(CrewPosture? posture)
        {
            var design = GroundDesigner.Draft(SpecOf(_data.GroundDesigns[vehicle], posture), _data, "test", 1);
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, $"{vehicle}, {posture}");
            Assert.That(GroundSceneBuilder.Build(design, _data).Roles.Keys, Does.Contain("crewman.1"));
            var view = GroundCustomHull.ViewOf(design.CustomHull!, design.CustomHull!.Spec, design.PartsIn(_data));
            Assert.That(view.Parts.Any(p => p.Overlaps), Is.False, $"{vehicle}, {posture}");
            TestContext.Out.WriteLine(FormattableString.Invariant($"{vehicle}, {posture}: {design.PartsIn(_data).Sum(p => p.MassKg):0} kg, {view.LengthM:0.00} x {view.WidthM:0.00} x {view.HeightM:0.00} m"));
            return view.HeightM;
        }
        Assert.That(Height(null), Is.EqualTo(Height(CrewPosture.Sitting)));
        // Of an aircraft the fin is the highest.
        if (!GroundFlight.IsAircraft(_data.GroundDesigns[vehicle], _data))
            Assert.That(Height(CrewPosture.Standing), Is.GreaterThan(Height(CrewPosture.Reclining)));
    });

    [Test]
    public void ADriverAsHighAsTheGun_IsBesideItsBarrel()
    {
        foreach (var posture in new[] { CrewPosture.Sitting, CrewPosture.Standing })
        {
            var places = GroundDesigner.Draft(SpecOf(_data.GroundDesigns["tank"], posture), _data, "test", 1).CustomHull!.Spec.Places;
            GroundPartPlace driver = places.Single(p => p is { Component: "crewman", Number: 1 }), gun = places.Single(p => p.Component == "tank-gun-75mm");
            Assert.That((driver.XM > gun.XM, Math.Abs(driver.YM - gun.YM) - 0.25 > 0.15), Is.EqualTo((true, true)), $"{posture}: {driver} and {gun}");
        }
    }

    /// <summary>A save from before there were postures, with the small stations and benches of then.</summary>
    [Test]
    public void ASaveWithoutPostures_KeepsItsDesignsAsTheyWere_AndNewOnesSitAtTheirEase()
    {
        const string old = "crewman", bench = "troop-bench";
        var before = new ArmyTests.World(_start).Game;
        var data = before.StartingGameData;
        var now = (Crew: data.GroundComponents[old].SizeM, Bench: data.GroundComponents[bench].SizeM);
        (data.GroundComponents[old].SizeM, data.GroundComponents[bench].SizeM) = (new[] { 0.5, 0.5, 0.8 }, new[] { 2.4, 0.45, 0.9 });
        GroundCustomHull.MakeStock(data);
        string Scene(ModDataStore of, string design) => GroundSceneBuilder.Build(of.GroundDesigns[design], of).Scene.SceneHash;
        var scenes = _vehicles.ToDictionary(v => v, v => Scene(data, v));

        var json = JObject.Parse(Game.Save(before));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        ((JObject)store["GroundKitTemplates"]!).Remove("fitting-crew");
        foreach (string later in new[] { "Fitting", "Posture" })
            ((JObject)store["GroundComponents"]![old]!).Remove(later);
        var game = GameSetup.LoadSaveJson(json.ToString()).Item1;
        // And once more, when it is a save of now.
        foreach (var loaded in new[] { game, GameSetup.LoadSaveJson(Game.Save(game)).Item1 })
        {
            var has = loaded.StartingGameData;
            foreach (string vehicle in _vehicles)
            {
                Assert.That(Scene(has, vehicle), Is.EqualTo(scenes[vehicle]), vehicle);
                Assert.That(CrewOf(has.GroundDesigns[vehicle], has).Posture, Is.EqualTo(CrewPosture.Sitting));
            }
            Assert.That(has.GroundComponents[old].SizeM, Is.EqualTo(now.Crew));
            Assert.That(has.GroundComponents[bench].SizeM, Is.EqualTo(now.Bench));
            Assert.That(CrewOf(has.GroundDesigns["tank"], has).SizeM, Is.EqualTo(new[] { 0.5, 0.5, 0.8 }));
            foreach (var posture in Enum.GetValues<CrewPosture>())
            {
                var made = GroundDesigner.Draft(SpecOf(has.GroundDesigns["tank"], posture), has, "test", 1);
                Assert.That(GroundDesigner.Problem(made, 1, has), Is.Null);
                Assert.That(CrewOf(made, has).Posture, Is.EqualTo(posture));
            }
        }
    }

    /// <summary>The posture is in a faction profile, and a design whose crew a player put nearer together than there is room now is arranged anew.</summary>
    [Test]
    public void AProfile_KeepsThePosture_AndADesignWithItsCrewTooNearTogether()
    {
        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "crew-profiles-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var game = new ArmyTests.World(_start).Game;
            int red = Red(game);
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Crews", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(game, game.Factions[red], folder, profile);
            var stock = game.StartingGameData.GroundDesigns["tank"];
            using (var server = new EngineGameServer(game))
            {
                var session = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = red }).Session!;
                foreach (var (name, posture) in new[] { ("Low tank", CrewPosture.Reclining), ("Crowded tank", (CrewPosture?)null) })
                    Assert.That(server.SubmitCommand(session, new SaveGroundDesignCommand(red, SpecOf(stock, posture) with { Name = name })).Accepted, Is.True);
            }
            var data = FactionProfileStore.Load(folder, profile)!;
            var crowded = data.GroundDesigns.Single(d => d.Name == "Crowded tank");
            string crew = crowded.Components.First(c => c.Contains("crewman"));
            crowded.CustomHull = crowded.CustomHull! with { Places = new[] { new GroundPartPlace(crew, 1, 1, 0.3, 0.6), new GroundPartPlace(crew, 2, 0.45, 0.3, 0.6) } };
            FactionProfileStore.Save(folder, data, profile);

            var next = new ArmyTests.World(_start).Game;
            FactionProfileLibrary.AttachAndApply(next, next.Factions[red], folder, profile);
            var has = next.StartingGameData;
            GroundDesignBlueprint Of(string name) => has.GroundDesigns.Values.Single(d => d.Name == name);
            Assert.That((CrewOf(Of("Low tank"), has).Posture, CrewOf(Of("Crowded tank"), has).Posture), Is.EqualTo((CrewPosture.Reclining, CrewPosture.Sitting)));
            Assert.That(Of("Crowded tank").CustomHull!.Asked.Places, Is.Empty);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>With settings as they are kept: "Posture" for all, "Posture.2" for the second alone.</summary>
    static GroundDesignSpec With(GroundDesignBlueprint design, params (string Key, CrewPosture Posture)[] set)
        => SpecOf(design, null) with { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["crewman"] = set.ToDictionary(s => s.Key, s => (double)s.Posture) } };

    static List<CrewPosture> Postures(GroundDesignBlueprint design, ModDataStore data) => design.GearIn(data).Where(p => p.Kind == GroundComponentKind.Crew).Select(p => p.Posture).ToList();

    static readonly CrewPosture[] _mixed = { CrewPosture.Sitting, CrewPosture.Standing, CrewPosture.Reclining, CrewPosture.Sitting };

    [Test]
    public void EachOfTheCrew_HasAPostureAndARoomOfTheirOwn()
    {
        GroundDesignBlueprint Tank(params (string, CrewPosture)[] set) => GroundDesigner.Draft(With(_data.GroundDesigns["tank"], set), _data, "test", 1);
        var mixed = Tank(("Posture.2", CrewPosture.Standing), ("Posture.3", CrewPosture.Reclining));
        Assert.That(Postures(mixed, _data), Is.EqualTo(_mixed));
        var parts = GroundCustomHull.ViewOf(mixed.CustomHull!, mixed.CustomHull!.Spec, mixed.PartsIn(_data)).Parts.Where(p => p.Place.Component == "crewman").ToList();
        Assert.That(parts.Select(p => p.SizeM[2]), Is.EqualTo(new[] { 1.2, 1.85, 0.95, 1.2 }));
        Assert.That(parts.Select(p => p.SizeM[0]), Is.EqualTo(new[] { 0.85, 0.55, 1.7, 0.85 }));
        // What is shot at, and what the picture draws.
        var modules = GroundSceneBuilder.Build(mixed, _data).Scene.Modules!.Where(m => m.DesignId == "crewman").Select(m => m.SlotId).ToList();
        Assert.That(modules, Is.EquivalentTo(new[] { "crewman.1", "crewman.2", "crewman.3", "crewman.4" }));
        var preview = new ArmyTests.World(_start).Game.GroundCombat.Preview(mixed, out string problem)!;
        Assert.That(problem, Is.Empty);
        Assert.That(Enumerable.Range(1, 4).Select(n => preview.Parts["crewman." + n].Posture), Is.EqualTo(_mixed));

        // One posture for all, as designs had it, still is for all but those with their own.
        Assert.That(Postures(Tank(("Posture", CrewPosture.Reclining)), _data), Is.All.EqualTo(CrewPosture.Reclining));
        var one = Tank(("Posture", CrewPosture.Reclining), ("Posture.4", CrewPosture.Sitting));
        Assert.That(Postures(one, _data), Is.EqualTo(new[] { CrewPosture.Reclining, CrewPosture.Reclining, CrewPosture.Reclining, CrewPosture.Sitting }));
        // Kept only where it says something, and for somebody who is there.
        var needless = Tank(("Posture", CrewPosture.Standing), ("Posture.1", CrewPosture.Standing), ("Posture.2", CrewPosture.Reclining), ("Posture.5", CrewPosture.Sitting));
        Assert.That(needless.Fittings!["crewman"].Keys, Is.EquivalentTo(new[] { "Posture", "Posture.2" }));
        var told = GroundFittings.Told(_data.GroundComponents["crewman"], 4, mixed.Fittings!["crewman"], _data).Facts.Single().Value;
        Assert.That(told.Split('\n').Select(l => l.Split(':')[0]), Is.EquivalentTo(new[] { "2 sitting", "1 standing", "1 reclining" }));
    }

    [Test]
    public void EveryStarterVehicle_CanBeBuilt_WithEachOfItsCrewInAnotherPosture([ValueSource(nameof(_vehicles))] string vehicle) => Assert.Multiple(() =>
    {
        var stock = _data.GroundDesigns[vehicle];
        int crew = stock.Components.Count(c => c == "crewman");
        for (int i = 0; i < Math.Pow(3, crew); i++)
        {
            var postures = Enumerable.Range(0, crew).Select(n => (CrewPosture)(i / (int)Math.Pow(3, n) % 3)).ToList();
            string what = $"{vehicle}: {string.Join(", ", postures)}";
            var design = GroundDesigner.Draft(With(stock, postures.Select((p, n) => ($"Posture.{n + 1}", p)).ToArray()), _data, "test", 1);
            Assert.That(Postures(design, _data), Is.EqualTo(postures));
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, what);
        }
    });

    /// <summary>Through a save and a profile, and in a save from when all of a crew had one posture.</summary>
    [Test]
    public void ThePostureOfEach_IsSaved_AndOldDesignsKeepTheOneOfAll()
    {
        string folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "crew-profiles-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var game = new ArmyTests.World(_start).Game;
            int red = Red(game);
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Crews", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(game, game.Factions[red], folder, profile);
            var stock = game.StartingGameData.GroundDesigns["tank"];
            using (var server = new EngineGameServer(game))
            {
                var session = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = red }).Session!;
                foreach (var spec in new[] { With(stock, ("Posture.2", CrewPosture.Standing), ("Posture.3", CrewPosture.Reclining)) with { Name = "Mixed tank" }, With(stock, ("Posture", CrewPosture.Reclining)) with { Name = "Low tank" } })
                    Assert.That(server.SubmitCommand(session, new SaveGroundDesignCommand(red, spec)).Accepted, Is.True);
            }
            GroundDesignBlueprint Of(Game of, string name) => of.StartingGameData.GroundDesigns.Values.Single(d => d.Name == name);
            void Check(Game of, string what)
            {
                Assert.That(Postures(Of(of, "Mixed tank"), of.StartingGameData), Is.EqualTo(_mixed), what);
                Assert.That(Postures(Of(of, "Low tank"), of.StartingGameData), Is.EqualTo(Enumerable.Repeat(CrewPosture.Reclining, 4)), what);
            }
            Check(game, "saved as a design");
            string scene = GroundSceneBuilder.Build(Of(game, "Mixed tank"), game.StartingGameData).Scene.SceneHash;
            var loaded = GameSetup.LoadSaveJson(Game.Save(game)).Item1;
            Check(loaded, "a save");
            Assert.That(GroundSceneBuilder.Build(Of(loaded, "Mixed tank"), loaded.StartingGameData).Scene.SceneHash, Is.EqualTo(scene), "what is raised and shot at");
            var next = new ArmyTests.World(_start).Game;
            FactionProfileLibrary.AttachAndApply(next, next.Factions[red], folder, profile);
            Check(next, "a profile");

            // The template of a save from before says nothing of each.
            var json = JObject.Parse(Game.Save(game));
            var template = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null)["GroundKitTemplates"]!["fitting-crew"]!;
            Assert.That(((JObject)template["Properties"]![0]!).Remove("Each"), Is.True);
            var old = GameSetup.LoadSaveJson(json.ToString()).Item1;
            Assert.That(Postures(Of(old, "Low tank"), old.StartingGameData), Is.EqualTo(Enumerable.Repeat(CrewPosture.Reclining, 4)));
            Assert.That(old.StartingGameData.GroundKitTemplates["fitting-crew"].Properties.Single().Each, Is.True, "and each can have one now");
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>There is only the body plan of humans in the game data: another makes a taller crew.</summary>
    [Test]
    public void TheCrew_IsAsTallAsThePeopleOfTheFaction()
    {
        var game = new ArmyTests.World(_start).Game;
        var faction = game.Factions.Values.Single(f => f.Id == Red(game));
        Assert.That(game.GroundCombat.CrewHeightM(faction), Is.EqualTo(1.8).Within(1e-9));
        Assert.That(game.GroundCombat.CrewHeightM(null), Is.EqualTo(1.8).Within(1e-9));
        foreach (var station in game.StartingGameData.BodyPlans["human-body"].Stations)
            station.XM *= 1.25;
        Assert.That(game.GroundCombat.CrewHeightM(faction), Is.EqualTo(2.25).Within(1e-9));
    }
}
