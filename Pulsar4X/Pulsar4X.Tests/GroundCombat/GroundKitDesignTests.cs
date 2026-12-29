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

/// <summary>Weapons that players make from the templates of groundKitTemplates.json, from the sliders to a fight.</summary>
[TestFixture]
public class GroundKitDesignTests
{
    const string Slugthrower = "chemical-slugthrower", Laser = "energy-weapon", Railgun = "ground-railgun";

    readonly ModDataStore _data = new();
    byte[] _start = Array.Empty<byte>();
    int _red, _blue;

    [OneTimeSetUp]
    public void TwoFactions()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        RetiredRoster.AddTo(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _red = created.faction.Id;
        _blue = FactionFactory.CreateBasicFaction(created.game, "Blue", "BLU", 0).Id;
        RetiredRoster.TeachAll(created.game);
        _start = Save(created.game);
    }

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    static Game Load(byte[] save) => Game.Load(new MemoryStream(save));

    static PlayerSession Connect(EngineGameServer server, int faction) => server.Connect(new ConnectRequest { PlayerName = "Player " + faction, FactionId = faction }).Session!;

    GroundKitSpec Preset(string template, string preset, string name = "", params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(_data.GroundKitTemplates[template].Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return new GroundKitSpec(name, template, values);
    }

    GroundKitDesigner.Kit Make(string template, string preset, params (string Id, double Value)[] changes)
    {
        var kit = GroundKitDesigner.Make(_data.GroundKitTemplates[template], Preset(template, preset, preset, changes), "test", 1);
        TestContext.Out.WriteLine($"{preset}: {kit.Part.MassKg} kg, {kit.Part.HitPoints} HP, {string.Join(" x ", kit.Part.SizeM)} m, {kit.Part.RoundsPerBeat} a beat, load {string.Join(", ", kit.Part.StandardLoad)} {kit.Problem}");
        foreach (var s in kit.Stats)
            TestContext.Out.WriteLine($"   {s.Section}: {s.Name}: {s.Value}");
        foreach (var a in kit.Ammunition)
            TestContext.Out.WriteLine($"   {a.Name}: {a.Rounds} rounds, {a.MassKg:0.0} kg");
        return kit;
    }

    static GroundRoundBlueprint Round(GroundKitDesigner.Kit kit, string id) => kit.Rounds.Single(r => r.UniqueID == "test-" + id);
    static double MuzzleJ(GroundRoundBlueprint round) => round.MassKg * round.MuzzleSpeedMs * round.MuzzleSpeedMs / 2;

    static IEnumerable<TestCaseData> Presets()
    {
        var data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", data);
        RetiredRoster.AddTo(data);
        return data.GroundKitTemplates.Values.Where(t => t.Kind == "Weapon").SelectMany(t => t.Presets.Select(p => new TestCaseData(t.UniqueID, p.Name)));
    }

    [TestCaseSource(nameof(Presets))]
    public void EveryPreset_CanBeBuilt_AndAllItsPartsAreSound(string template, string preset)
    {
        var kit = Make(template, preset);
        Assert.That(kit.Problem, Is.Empty);
        bool carried = GroundDesigner.ForSoldiers(kit.Part);
        Assert.That(kit.Part.Kind, Is.EqualTo(GroundComponentKind.Gun));
        Assert.That(kit.Part.MassKg, Is.GreaterThan(0));
        // What is for aircraft only does nothing on the ground.
        bool air = kit.Part.AirRangeM > 0 || kit.Part.AirToAirRangeM > 0;
        if (air)
            Assert.That(new[] { kit.Part.AirRounds, kit.Part.AirDeterrence }, Has.All.GreaterThan(0));
        if (!air || kit.Part.RangeM > 0)
            Assert.That(new[] { kit.Part.RangeM, kit.Part.RoundsPerBeat, kit.Part.SpreadMrad, kit.Part.SuppressionPerRound }, Has.All.GreaterThan(0));
        Assert.That(kit.Part.HitPoints > 0, Is.EqualTo(!carried));
        Assert.That(kit.Rounds.Select(r => r.UniqueID), Is.EqualTo(kit.Part.AlsoFires.Prepend(kit.Part.Round)).And.Not.Empty);
        Assert.That(kit.Ammunition.Select(a => a.Round), Is.EqualTo(kit.Rounds.Select(r => r.UniqueID)));
        Assert.That(kit.Ammunition, Has.All.Matches<GroundComponentBlueprint>(a => a.Rounds > 0 && a.MassKg > 0 && GroundDesigner.ForSoldiers(a) == carried));
        Assert.That(kit.Part.StandardLoad.Distinct(), Is.EquivalentTo(kit.Ammunition.Select(a => a.UniqueID)));
        foreach (var round in kit.Rounds)
        {
            Assert.That(round.CartridgeKg, Is.GreaterThan(round.MassKg));
            if (round.Beam == null)
                Assert.That(_data.ParticleMaterials.Keys, Does.Contain(round.Material));
            if (round.Burst != null)
                Assert.That((_data.GroundRounds.ContainsKey(round.Burst.Fragment), round.Burst.DugInShare.Count), Is.EqualTo((true, 4)));
        }
        Assert.That(kit.Stats.Select(s => s.Value + s.Name), Has.None.Contains("{"));
    }

    [Test]
    public void ASlugthrower_IsARifle_ATankCannon_AndAHowitzer()
    {
        // Each near the weapon of its size in the game data.
        var rifle = Make(Slugthrower, "Infantry rifle");
        Assert.That(GroundDesigner.ForSoldiers(rifle.Part), Is.True);
        Assert.That(rifle.Part.MassKg, Is.EqualTo(3.6).Within(0.6));
        Assert.That(rifle.Part.RangeM, Is.EqualTo(800).Within(100));
        Assert.That(Round(rifle, "ball").MuzzleSpeedMs, Is.EqualTo(940).Within(60));
        Assert.That(Round(rifle, "ball").MassKg, Is.EqualTo(0.004).Within(0.0005));
        Assert.That(rifle.Ammunition.Single().Rounds, Is.InRange(150, 300));

        var tank = Make(Slugthrower, "Tank cannon");
        Assert.That(GroundDesigner.ForSoldiers(tank.Part), Is.False);
        Assert.That(tank.Part.MassKg, Is.EqualTo(2400).Within(400));
        Assert.That(tank.Part.RangeM, Is.EqualTo(2500).Within(400));
        Assert.That(tank.Part.Round, Is.EqualTo("test-sabot"));
        Assert.That(Round(tank, "sabot").MassKg, Is.EqualTo(5.8).Within(0.6));
        Assert.That(Round(tank, "sabot").MuzzleSpeedMs, Is.EqualTo(1300).Within(80));
        Assert.That(Round(tank, "sabot").Material, Is.EqualTo("tungsten"));
        Assert.That(Round(tank, "he").Burst!.HitsPerM2, Is.EqualTo(0.0081).Within(0.0005));
        Assert.That(Round(tank, "he").Burst!.BlastKg, Is.EqualTo(2.2).Within(0.1), "the same shell, fired straight");

        var howitzer = Make(Slugthrower, "Howitzer");
        Assert.That((howitzer.Part.Indirect, tank.Part.Indirect), Is.EqualTo((true, false)));
        Assert.That(howitzer.Part.MassKg, Is.EqualTo(1100).Within(200));
        Assert.That(howitzer.Part.RangeM, Is.EqualTo(8000).Within(1000));
        Assert.That(howitzer.Part.MinRangeM, Is.EqualTo(600).Within(100));
        Assert.That(howitzer.Part.DirectRangeM, Is.InRange(500, 1200));
        Assert.That(howitzer.Part.ScatterM, Is.EqualTo(100).Within(15));
        Assert.That(Round(howitzer, "he").Burst!.BlastKg, Is.EqualTo(2.2).Within(0.1));
        Assert.That(Round(howitzer, "smoke").Smoke, Is.EqualTo(40).Within(1));
    }

    [Test]
    public void ASlugthrower_IsASoldiersOrAVehicles_ByItsWeightAndRecoil()
    {
        double kg = 0;
        bool carried = true;
        foreach (double calibre in new[] { 5, 7, 9, 12, 16, 25, 40, 75, 120, 155 })
        {
            var kit = Make(Slugthrower, "Anti-tank gun", ("CalibreMm", calibre), ("RoundsPerMinute", 0.2), ("He", 0));
            Assert.That(kit.Part.MassKg, Is.GreaterThan(kg));
            Assert.That(!carried && GroundDesigner.ForSoldiers(kit.Part), Is.False, "once it is too heavy it stays so");
            (kg, carried) = (kit.Part.MassKg, GroundDesigner.ForSoldiers(kit.Part));
        }
        Assert.That(carried, Is.False);
        // More powder and a longer barrel are faster, and heavier.
        var (weak, strong) = (Make(Slugthrower, "Tank cannon", ("ChargeRatio", 0.2)), Make(Slugthrower, "Tank cannon", ("ChargeRatio", 0.7)));
        Assert.That(Round(strong, "sabot").MuzzleSpeedMs, Is.GreaterThan(1.3 * Round(weak, "sabot").MuzzleSpeedMs));
        Assert.That(strong.Part.MassKg, Is.GreaterThan(weak.Part.MassKg));
        Assert.That(Round(Make(Slugthrower, "Tank cannon", ("BarrelCalibres", 30)), "sabot").MuzzleSpeedMs, Is.LessThan(Round(Make(Slugthrower, "Tank cannon"), "sabot").MuzzleSpeedMs));
        // A loader lets it fire faster, and weighs something.
        Assert.That(Make(Slugthrower, "Tank cannon", ("RoundsPerMinute", 2)).Problem, Does.Contain("by hand"));
        var loader = Make(Slugthrower, "Tank cannon", ("RoundsPerMinute", 2), ("Loading", 1));
        Assert.That((loader.Problem, loader.Part.RoundsPerBeat), Is.EqualTo(("", 10.0)));
        Assert.That(loader.Part.MassKg, Is.GreaterThan(Make(Slugthrower, "Tank cannon").Part.MassKg + 300));
    }

    [Test]
    public void WhatCannotBe_IsRefusedInWords_AndValuesOutOfRangeAreBroughtIn()
    {
        Assert.That(Make(Slugthrower, "Infantry rifle", ("Ball", 0)).Problem, Does.Contain("at least one kind of round"));
        Assert.That(Make(Slugthrower, "Infantry rifle", ("Sabot", 1)).Problem, Does.Contain("Sabot"));
        Assert.That(Make(Slugthrower, "Infantry rifle", ("Indirect", 1)).Problem, Does.Contain("60 mm"));
        Assert.That(Make(Slugthrower, "Howitzer", ("He", 0)).Problem, Does.Contain("to lob"));
        Assert.That(Make(Slugthrower, "Tank cannon", ("Smoke", 1)).Problem, Does.Contain("indirect"));
        Assert.That(Make(Slugthrower, "Tank cannon", ("Ball", 1)).Problem, Does.Contain("40 mm"));
        Assert.That(Make(Laser, "Laser rifle", ("WavelengthNm", 10600), ("ApertureMm", 40)).Problem, Does.Contain("spot"));
        Assert.That(Make(Railgun, "Tank railgun", ("MuzzleMs", 4000)).Problem, Does.Contain("burst"));

        var wild = Make(Slugthrower, "Infantry rifle", ("CalibreMm", -7), ("BarrelCalibres", double.NaN), ("Loading", 99), ("RoundsPerMinute", 1e9));
        Assert.That(wild.Part.TemplateValues["CalibreMm"], Is.EqualTo(4.5));
        Assert.That(wild.Part.TemplateValues["BarrelCalibres"], Is.EqualTo(85));
        Assert.That(wild.Part.TemplateValues["Loading"], Is.EqualTo(2));
        Assert.That(wild.Part.TemplateValues["RoundsPerMinute"], Is.EqualTo(16));
    }

    [Test]
    public void AnEnergyWeapon_IsALaserRifle_AndAVehiclesCannon()
    {
        var rifle = Make(Laser, "Laser rifle");
        Assert.That(GroundDesigner.ForSoldiers(rifle.Part), Is.True);
        Assert.That(rifle.Part.MassKg, Is.EqualTo(5).Within(1));
        var beam = Round(rifle, "pulse").Beam!;
        Assert.That((beam.EnergyJ, beam.DurationS, beam.WavelengthNm), Is.EqualTo((100_000.0, 0.01, 1060.0)));
        Assert.That(beam.SpotRadiusM, Is.InRange(0.003, 0.012));
        Assert.That(beam.ExtinctionPerKm, Is.EqualTo(0.1).Within(0.005));

        var cannon = Make(Laser, "Laser cannon");
        Assert.That(GroundDesigner.ForSoldiers(cannon.Part), Is.False);
        Assert.That(cannon.Part.MassKg, Is.InRange(300, 3000));
        Assert.That(Round(cannon, "pulse").Beam!.EnergyJ, Is.EqualTo(12e6));
        Assert.That(cannon.Part.RangeM, Is.GreaterThan(2 * rifle.Part.RangeM));
        Assert.That(cannon.Part.RoundsPerBeat, Is.EqualTo(6), "a pulse a minute, and one in reserve");

        // Shorter light and a wider mirror make a smaller spot; air takes more out of shorter light.
        var green = Round(Make(Laser, "Laser rifle", ("WavelengthNm", 530)), "pulse").Beam!;
        Assert.That(green.SpotRadiusM, Is.EqualTo(beam.SpotRadiusM / 2).Within(0.1 * beam.SpotRadiusM));
        Assert.That(green.ExtinctionPerKm, Is.GreaterThan(2 * beam.ExtinctionPerKm));
        Assert.That(Round(Make(Laser, "Laser rifle", ("ApertureMm", 120)), "pulse").Beam!.SpotRadiusM, Is.LessThan(beam.SpotRadiusM));
        Assert.That(Make(Laser, "Laser rifle", ("PulsesPerMinute", 12)).Part.MassKg, Is.GreaterThan(rifle.Part.MassKg), "cooling");
    }

    [Test]
    public void ARailgun_IsFasterThanPowder_AndItsRailsHaveToHold()
    {
        var infantry = Make(Railgun, "Heavy-weapons railgun");
        Assert.That(GroundDesigner.ForSoldiers(infantry.Part), Is.True);
        Assert.That(infantry.Part.MassKg, Is.InRange(4, 20));
        var light = Make(Railgun, "Light vehicle railgun");
        var tank = Make(Railgun, "Tank railgun");
        Assert.That((GroundDesigner.ForSoldiers(light.Part), GroundDesigner.ForSoldiers(tank.Part)), Is.EqualTo((false, false)));
        Assert.That(light.Part.MassKg, Is.InRange(150, 700));
        Assert.That(tank.Part.MassKg, Is.InRange(1500, 4000));
        var dart = Round(tank, "tungsten");
        Assert.That(dart.MassKg, Is.InRange(2, 6));
        Assert.That(MuzzleJ(dart), Is.GreaterThan(MuzzleJ(Round(Make(Slugthrower, "Tank cannon"), "sabot"))));
        Assert.That(dart.MuzzleSpeedMs, Is.EqualTo(2200));
        Assert.That(tank.Part.RangeM, Is.GreaterThan(3000));

        var steel = Make(Railgun, "Tank railgun", ("Dart", 1));
        Assert.That(steel.Rounds.Single().Material, Is.EqualTo("hard-steel"));
        Assert.That(steel.Rounds.Single().MassKg, Is.LessThan(dart.MassKg / 2));
        Assert.That(steel.Part.MassKg, Is.LessThan(tank.Part.MassKg));
    }

    [Test]
    public void AModCanAddATemplate_AndOneThatIsWrongSaysWhere()
    {
        var sling = new GroundKitTemplateBlueprint
        {
            UniqueID = "sling", Name = "Sling", Properties = { new() { Id = "StoneKg", Min = 0.1, Max = 1, Default = 0.2 } },
            Formulas = { ["Twice"] = "2 * StoneKg", ["Round"] = "Around", ["Around"] = "Round" },
            Component = JObject.Parse("""{ "MassKg": "=Max(0, Twice)", "RangeM": 50 }"""),
            Rounds = { new() { Id = "stone", Round = JObject.Parse("""{ "Name": "stone of {StoneKg:0.0} kg", "MassKg": "=StoneKg" }"""), Ammunition = JObject.Parse("""{ "Name": "{Name}: stones", "Rounds": "=20 / 2" }""") } },
        };
        var spec = new GroundKitSpec("Shepherd", "sling", new Dictionary<string, double> { ["StoneKg"] = 0.5 });
        var kit = GroundKitDesigner.Make(sling, spec, "x", null);
        Assert.That((kit.Part.MassKg, kit.Rounds[0].Name, kit.Ammunition[0].Name, kit.Ammunition[0].Rounds), Is.EqualTo((1.0, "stone of 0.5 kg", "Shepherd: stones", 10)));
        sling.Component["MassKg"] = "=Nothing + 1";
        Assert.That(() => GroundKitDesigner.Make(sling, spec, "x", null), Throws.ArgumentException.With.Message.Contains("sling").And.Message.Contains("'Nothing'"));
        sling.Component["MassKg"] = "=Around";
        Assert.That(() => GroundKitDesigner.Make(sling, spec, "x", null), Throws.ArgumentException.With.Message.Contains("to work out"));
        sling.Component["MassKg"] = "=1 +* 2";
        Assert.That(() => GroundKitDesigner.Make(sling, spec, "x", null), Throws.ArgumentException.With.Message.Contains("1 +* 2"));
    }

    static readonly string[] _worn = { "helmet", "uniform" };

    /// <summary>A stock design with another gun, and no ammunition named: it gets the gun's standard load.</summary>
    static GroundDesignSpec With(ModDataStore data, string design, string gun, string name, int members)
        => new(name, "", data.GroundDesigns[design].Components.Where(c => data.GroundComponents[c].Kind is not (GroundComponentKind.Gun or GroundComponentKind.Ammunition)).Append(gun).ToList(), members);

    [Test]
    public void ASavedWeapon_GoesOnAUnit_IsBuilt_Fires_AndIsThereAfterALoad_ForItsFactionOnly()
    {
        var game = Load(_start);
        using var server = new EngineGameServer(game);
        var (red, blue) = (Connect(server, _red), Connect(server, _blue));
        string Saved(GameCommand command)
        {
            var result = server.SubmitCommand(red, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }

        var before = server.GetGroundForces(red);
        Assert.That(before.KitTemplates.Select(t => t.Name), Is.EqualTo(new[] { "Chemical Slugthrower", "Energy Weapon", "Railgun",
            "Aircraft and Anti-Aircraft Cannon", "Guided Missile", "Air-to-Ground Missile", "Anti-Aircraft Missile", "Bombs", "Rocket Pod" }));
        Assert.That(before.Fittings.Select(t => t.Name), Is.SupersetOf(new[] { "Combustion Engine", "Gas Turbine", "Electric Drive", "Jet Engine", "Turboshaft Engine", "Rocket Engine", "Propeller", "Jet exhaust" }), "set up on the unit");
        Assert.That(before.Components, Has.None.Matches<GroundComponentView>(c => c.Yours));
        var rifle = Preset(Slugthrower, "Infantry rifle", "Longshot", ("CalibreMm", 7));
        var look = server.PreviewGroundKit(red, rifle);
        Assert.That((look.Problem, look.ForSoldiers), Is.EqualTo(("", true)));
        Assert.That(look.Goods.Values.Sum(), Is.EqualTo(look.MassKg).Within(0.01));
        Assert.That(server.GetGroundForces(red).Components.Count, Is.EqualTo(before.Components.Count), "a look saves nothing");

        var guns = new Dictionary<string, string>
        {
            ["rifle"] = Saved(new SaveGroundKitCommand(_red, rifle)),
            ["beam rifle"] = Saved(new SaveGroundKitCommand(_red, Preset(Laser, "Laser rifle", "Lance"))),
            ["cannon"] = Saved(new SaveGroundKitCommand(_red, Preset(Slugthrower, "Tank cannon", "Long 105"))),
            ["howitzer"] = Saved(new SaveGroundKitCommand(_red, Preset(Slugthrower, "Howitzer", "Field 105"))),
            ["beam cannon"] = Saved(new SaveGroundKitCommand(_red, Preset(Laser, "Laser cannon", "Sunbeam"))),
            ["railgun"] = Saved(new SaveGroundKitCommand(_red, Preset(Railgun, "Tank railgun", "Bolt"))),
        };
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, rifle)).CommandId, Is.EqualTo(guns["rifle"]), "overwritten");
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, rifle with { Name = " " })).RejectionReason, Does.Contain("name"));
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, rifle with { Name = "Other", Template = "none" })).Accepted, Is.False);
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Slugthrower, "Infantry rifle", "Other", ("Sabot", 1)))).RejectionReason, Does.Contain("Sabot"));
        Assert.That(server.SubmitCommand(blue, new SaveGroundKitCommand(_red, rifle with { Name = "Theirs" })).Accepted, Is.False);

        // In the lists the unit designer picks from, and in nobody else's.
        var listed = server.GetGroundForces(red).Components.Where(c => c.Yours).ToDictionary(c => c.Id);
        Assert.That(guns.Values, Is.SubsetOf(listed.Keys));
        Assert.That((listed[guns["rifle"]].Kind, listed[guns["rifle"]].ForSoldiers, listed[guns["rifle"]].Name), Is.EqualTo((GroundPartKind.Gun, true, "Longshot")));
        Assert.That(listed[guns["cannon"]].ForSoldiers, Is.False);
        Assert.That((listed[guns["rifle"]].Template, listed[guns["rifle"]].TemplateValues["CalibreMm"]), Is.EqualTo((Slugthrower, 7.0)));
        Assert.That(server.GetGroundForces(blue).Components, Has.None.Matches<GroundComponentView>(c => c.Yours));

        // On soldiers and in vehicles.
        var data = game.StartingGameData;
        var designs = new Dictionary<string, GroundDesignSpec>
        {
            ["rifle"] = new("Marksmen", "species-human", _worn.Append(guns["rifle"]).ToList(), 6),
            ["beam rifle"] = new("Lancers", "species-human", _worn.Append(guns["beam rifle"]).ToList(), 6),
            ["cannon"] = With(data, "tank", guns["cannon"], "Long tank", 3),
            ["howitzer"] = With(data, "field-howitzer", guns["howitzer"], "Battery", 2),
            ["beam cannon"] = With(data, "tank", guns["beam cannon"], "Sun tank", 3),
            ["railgun"] = With(data, "tank", guns["railgun"], "Bolt tank", 3),
        };
        var ids = new Dictionary<string, string>();
        foreach (var (key, design) in designs)
        {
            var preview = server.PreviewGroundDesign(red, design);
            TestContext.Out.WriteLine($"{key}: {preview.Problem}");
            foreach (var s in preview.Stats.Where(s => s.Section is "Unit" or "Weapons"))
                TestContext.Out.WriteLine($"   {s.Name}: {s.Value}");
            Assert.That(preview.Problem, Is.Empty, key);
            Assert.That(preview.Stats.Where(s => s.Section == "Weapons").Select(s => s.Name), Does.Contain(listed[guns[key]].Name));
            Assert.That(server.PreviewGroundDesign(blue, design).Problem, Does.Contain("another faction"));
            ids[key] = Saved(new SaveGroundDesignCommand(_red, design));
            var shown = game.GroundCombat.Preview(game.GroundCombat.Draft(design), out string wrong);
            Assert.That(shown, Is.Not.Null, wrong);
        }
        Assert.That(server.SubmitCommand(blue, new SaveGroundDesignCommand(_blue, designs["rifle"])).Accepted, Is.False);
        Assert.That(server.PreviewGroundDesign(red, designs["railgun"] with { TestAgainst = "tank" }).Stats.Count(s => s.Section.StartsWith("Its hits on")), Is.EqualTo(1));

        foreach (var played in new[] { game, Load(Save(game)) })
        {
            data = played.StartingGameData;
            Assert.That(data.GroundKitTemplates.Keys, Is.EquivalentTo(_data.GroundKitTemplates.Keys));
            var gun = data.GroundComponents[guns["cannon"]];
            Assert.That((gun.OwnerFactionId, gun.Name, gun.Template), Is.EqualTo(((int?)_red, "Long 105", Slugthrower)));
            Assert.That(data.GroundRounds[gun.Round].OwnerFactionId, Is.EqualTo(_red));
            foreach (var (key, id) in ids)
            {
                var scene = GroundSceneBuilder.Build(data.GroundDesigns[id], data);
                Assert.That(scene.Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(game.StartingGameData.GroundDesigns[id], game.StartingGameData).Scene.SceneHash));
                if (!scene.IsPerson)
                    Assert.That(scene.Roles.Values, Does.Contain(GroundPartRole.Weapon), key);
                var fired = Fired(played.GroundCombat.Runner, data, id);
                TestContext.Out.WriteLine($"{key}: {string.Join(", ", fired.GroupBy(f => f.RoundId).Select(f => $"{f.Sum(s => s.Rounds)} x {data.GroundRounds[f.Key].Name}, {f.Sum(s => s.Hits)} hits"))}");
                Assert.That(fired, Is.Not.Empty, key);
                Assert.That(fired.Select(f => f.RoundId), Has.All.StartsWith(guns[key] + "-"));
                Assert.That(fired.Sum(f => f.Hits), Is.GreaterThan(0), key);
                if (key.StartsWith("beam"))
                    Assert.That(fired, Has.All.Matches<GroupFired>(f => f.BeamShare is > 0 and < 1));
            }
            // A new weapon after the load gets an id of its own.
            using var again = new EngineGameServer(played);
            var next = again.SubmitCommand(Connect(again, _red), new SaveGroundKitCommand(_red, rifle with { Name = "Next" }));
            Assert.That(next.Accepted, Is.True, next.RejectionReason);
            Assert.That(guns.Values, Does.Not.Contain(next.CommandId));
        }
    }

    /// <summary>What a group fires straight at tanks and riflemen 200 m away in some clashes: soldiers who lie still are seldom hit.</summary>
    static List<GroupFired> Fired(ClashRunner runner, ModDataStore data, string group)
    {
        var field = new ClashTestField(coarse: true);
        var terrain = field.Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        GroupState Group(int id, string design, double x, double y, double facing) => GroupState.Fresh(id, data.GroundGroups[design], 1, new Vec2d(x, y), facing, 0, runner);
        var enemies = new[] { Group(101, "tank-squad", 2700, 1950, 180), Group(102, "rifle-section", 2700, 2050, 180) }.Select(g => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, _ => 0) }).ToArray();
        return Enumerable.Range(1, 15).SelectMany(seed => runner.Run(new ClashSetup((ulong)seed, 0, terrain, 1.2, new Vec2d(2500, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { Group(1, group, 2500, 2000, 0) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), enemies),
        })).Events).OfType<GroupFired>().Where(f => f.GroupId == 1).ToList();
    }

    [Test]
    public void ADesignedHowitzer_LobsItsShells_AndLaysSmoke()
    {
        var field = new ClashTestField(coarse: true);
        var data = field.Data;
        var kit = Make(Slugthrower, "Howitzer");
        foreach (var round in kit.Rounds)
            data.GroundRounds[round.UniqueID] = round;
        foreach (var part in kit.Ammunition.Prepend(kit.Part))
            data.GroundComponents[part.UniqueID] = part;
        data.GroundDesigns["battery"] = GroundDesigner.Draft(With(data, "field-howitzer", "test", "Battery", 2), data, "battery", 1);
        Assert.That(GroundDesigner.Problem(data.GroundDesigns["battery"], 2, data), Is.Null);
        Assert.That(data.GroundDesigns["battery"].Components.Where(c => c.StartsWith("test-")).Distinct().Count(), Is.EqualTo(2), "shells of both kinds");
        data.GroundGroups["battery"] = new GroundGroupBlueprint { UniqueID = "battery", Name = "Battery", Members = { ["battery"] = 2 } };
        field.Renew();
        var setup = field.Attack(1, ClashPlan.Frontal);
        var red = setup.Sides[0].Groups.ToList();
        for (int i = 0; i < 2; i++)
            red.Add(GroupState.Fresh(50 + i, data.GroundGroups["battery"], 1, red[0].PositionM + new Vec2d(-600, 100 * i), 0, 0, field.Runner));
        var report = field.Runner.Run(setup with { Sides = new[] { setup.Sides[0] with { Groups = red }, setup.Sides[1] } });
        var shelled = report.Events.OfType<GroupShelled>().Where(s => s.GroupId >= 50 && s.GroupId < 60).ToList();
        TestContext.Out.WriteLine(string.Join("\n", shelled.GroupBy(s => s.RoundId).Select(s => $"{s.Key}: {s.Sum(x => x.Rounds)}")));
        Assert.That(shelled.Select(s => s.RoundId), Does.Contain("test-he"));
    }

    [Test]
    public void ASaveFromBeforeThereWereTemplates_GetsThem_AndItsStockWeaponsAreAsTheyWere()
    {
        var json = JObject.Parse(Game.Save(Load(_start)));
        int removed = 0;
        foreach (var store in json.Descendants().OfType<JObject>().Where(o => o["GroundKitTemplates"] != null).ToList())
        {
            store.Remove("GroundKitTemplates");
            foreach (string kind in new[] { "GroundComponents", "GroundRounds" })
                foreach (var item in store[kind]!.Children<JProperty>().Select(p => p.Value).OfType<JObject>())
                    foreach (string later in new[] { "OwnerFactionId", "Template", "TemplateValues" })
                        item.Remove(later);
            removed++;
        }
        Assert.That(removed, Is.EqualTo(1));
        var (game, _) = GameSetup.LoadSaveJson(json.ToString());
        var data = game.StartingGameData;
        Assert.That(data.GroundKitTemplates.Keys, Is.EquivalentTo(_data.GroundKitTemplates.Keys));
        Assert.That(data.GroundComponents["rifle"], Has.Property("OwnerFactionId").Null.And.Property("Template").EqualTo(Slugthrower).And.Property("MassKg").EqualTo(3.6), "it opens in the designer, and is what it was");
        Assert.That(GroundKitDesigner.Save(game, _red, Preset(Slugthrower, "Infantry rifle", "New rifle"), out string problem), Is.Not.Null, problem);
    }
}
