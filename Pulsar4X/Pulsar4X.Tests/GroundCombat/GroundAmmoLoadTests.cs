using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How much ammunition the unit designer gives a gun: its standard load, or what the player sets.</summary>
[TestFixture]
public class GroundAmmoLoadTests
{
    const string Human = "species-human";

    byte[] _start = Array.Empty<byte>();
    int _red;
    Game _game = null!;
    EngineGameServer _server = null!;
    PlayerSession _session;

    ModDataStore Data => _game.StartingGameData;

    [OneTimeSetUp]
    public void AGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        RetiredRoster.AddTo(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _red = created.faction.Id;
        RetiredRoster.TeachAll(created.game);
        _start = Save(created.game);
    }

    [SetUp]
    public void ItsOwnCopy()
    {
        _game = Game.Load(new MemoryStream(_start));
        _server = new EngineGameServer(_game);
        _session = _server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
    }

    [TearDown]
    public void Close() => _server.Dispose();

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    GroundDesignStats Look(string species, IEnumerable<string> parts, params string[] picked)
        => _server.PreviewGroundDesign(_session, new GroundDesignSpec("Test", species, parts.ToList(), 1) { AmmoPickedFor = picked });

    /// <summary>As it is in the data, on the table.</summary>
    static GroundDesignSpec SpecOf(GroundDesignBlueprint design, string name = "Test") => new(name, design.Species, design.Components.ToList(), 0) { CustomHull = design.CustomHull?.Asked };

    /// <summary>The id of a design that is saved with a group of <paramref name="members"/>.</summary>
    string Saved(string name, string species, IEnumerable<string> parts, int members, params string[] picked)
    {
        var result = _server.SubmitCommand(_session, new SaveGroundDesignCommand(_red, new GroundDesignSpec(name, species, parts.ToList(), members) { AmmoPickedFor = picked }));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        return result.CommandId!;
    }

    /// <summary>What a fresh group goes into a battle with.</summary>
    static IReadOnlyDictionary<string, int> BattleAmmo(Game game, string group)
        => GroupState.Fresh(1, game.StartingGameData.GroundGroups[group], 1, new Vec2d(0, 0), 0, 0, game.GroundCombat.Runner).Ammo;

    static GroundAmmoPackView Pack(GroundDesignStats stats, string id) => stats.Ammo.SelectMany(a => a.Packs).Single(p => p.Id == id);
    static IEnumerable<string> Of(string id, int count) => Enumerable.Repeat(id, count);
    IEnumerable<string> WithoutAmmo(string design) => Data.GroundDesigns[design].Components.Where(c => Data.GroundComponents[c] is var p && !(p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0));

    [Test]
    public void AGunThatNothingIsPickedFor_GetsItsStandardLoad()
    {
        var rifleman = Look(Human, new[] { "uniform", "rifle" });
        Assert.That(rifleman.Problem, Is.Empty);
        var rifle = rifleman.Ammo.Single();
        Assert.That((rifle.GunId, rifle.Rounds, rifle.MassKg, rifle.SpaceM3), Is.EqualTo(("rifle", 210, 4.0, 0.0)));
        Assert.That((rifle.BeatsOf(rifle.Rounds), rifle.BeatMinutes), Is.EqualTo((14.0, 5.0)), "15 rounds a beat");
        Assert.That((rifle.Packs.Single().Count, rifle.Packs.Single().Standard), Is.EqualTo((1, 1)));

        var tank = Look("", WithoutAmmo("tank"));
        Assert.That(tank.Problem, Is.Empty);
        Assert.That(tank.Ammo.Select(a => a.GunId), Is.EqualTo(new[] { "tank-gun-75mm", "coaxial-machine-gun" }));
        Assert.That(tank.Ammo[0].Packs.ToDictionary(p => p.Id, p => p.Count), Is.EquivalentTo(new Dictionary<string, int>
        {
            ["shell-rack-75mm-sabot"] = 2, ["shell-rack-75mm-he"] = 1, ["shell-rack-75mm-frag"] = 1, ["shell-rack-75mm"] = 0, ["shell-box-75mm"] = 0,
        }), "each kind it can fire, also those it has none of");
        Assert.That(tank.Ammo[0].SpaceM3, Is.EqualTo(4 * 0.8 * 0.55 * 0.5).Within(1e-9));
        Assert.That(tank.Ammo[1].Packs.Select(p => (p.Id, p.Count)), Is.EqualTo(new[] { ("machine-gun-belts", 1) }), "not the belts of a soldier's machine gun");
    }

    /// <summary>A stock design put on the table and saved again is what it was, and one whose ammunition is the standard load gets the same without it.</summary>
    [Test]
    public void EveryStockDesign_KeepsItsAmmunitionAndWeight()
    {
        var ownLoad = new List<string>();
        foreach (var (id, design) in Data.GroundDesigns.Where(d => d.Value.OwnerFactionId == null).ToList())
        {
            double kg = design.Components.Sum(c => Data.GroundComponents[c].MassKg);
            var again = _server.PreviewGroundDesign(_session, SpecOf(design));
            Assert.That(again.Problem, Is.Empty, id);
            Assert.That(again.KitKg, Is.EqualTo(ArmyRaising.CostOf(design, Data).KitKg).Within(1e-6), id);
            Assert.That(again.Ammo.SelectMany(a => a.Packs).Sum(p => p.Count), Is.EqualTo(design.Components.Count - WithoutAmmo(id).Count()), id);
            Assert.That(again.Ammo.SelectMany(a => a.Packs), Has.All.Matches<GroundAmmoPackView>(p => p.Most >= p.Count), id);

            string copied = _server.SubmitCommand(_session, new SaveGroundDesignCommand(_red, SpecOf(design, "Copy of " + id))).CommandId!;
            var copy = Data.GroundDesigns[copied];
            Assert.That(copy.Components, Is.EquivalentTo(design.Components), id);
            Assert.That(copy.Components.Sum(c => Data.GroundComponents[c].MassKg), Is.EqualTo(kg).Within(1e-6), id);
            Assert.That(_game.GroundCombat.Runner.FullAmmo(new Dictionary<string, int> { [copy.UniqueID] = 1 }), Is.EquivalentTo(_game.GroundCombat.Runner.FullAmmo(new Dictionary<string, int> { [id] = 1 })), id);
            if (!GroundDesigner.Draft(new GroundDesignSpec("", design.Species, WithoutAmmo(id).ToList(), 0), Data, "x", _red).Components.OrderBy(c => c).SequenceEqual(design.Components.OrderBy(c => c)))
                ownLoad.Add(id);
        }
        Assert.That(ownLoad, Is.EquivalentTo(new[] { "field-howitzer-smoke", "lift-gunship", "patrol-boat", "gunboat", "light-exoskeleton" }), "those with a load of their own");
        Assert.That(BattleAmmo(_game, "tank-squad").Where(a => a.Key.StartsWith("round-75mm") || a.Key == "round-machine-gun").Select(a => (a.Key, a.Value / Data.GroundGroups["tank-squad"].Members["tank"])),
            Is.EquivalentTo(new[] { ("round-75mm-sabot", 30), ("round-75mm-he", 15), ("round-75mm-frag", 15), ("round-machine-gun", 1200) }));
    }

    [Test]
    public void AVehicleWithALighterOrHeavierLoad_WeighsAndFiresThatMuch_AlsoAfterALoad()
    {
        var bare = WithoutAmmo("tank").Append("machine-gun-belts").ToList();
        // The hull is as large as it takes to go round them.
        double Kg(IEnumerable<string> parts) => Look("", parts) is var look ? look.KitKg - look.Hull!.MassKg : 0;
        var light = bare.Append("shell-rack-75mm-he").ToList();
        int most = Pack(Look("", light), "shell-rack-75mm-he").Most;
        TestContext.Out.WriteLine($"{most} racks; {Look("", light).AmmoRoom}");
        Assert.That(most, Is.EqualTo(40), "a hull grows with what is in it, up to a point");
        var heavy = bare.Concat(Of("shell-rack-75mm-he", most)).ToList();
        Assert.That(Look("", light).Problem, Is.Empty);
        Assert.That(Kg(light), Is.EqualTo(Kg(bare) - 2 * 145 - 160).Within(1e-6), "two sabot racks and one of fragmentation shells less than the standard load");
        Assert.That(Look("", heavy).Problem, Is.Empty);
        Assert.That(Kg(heavy), Is.EqualTo(Kg(light) + (most - 1) * 160).Within(1e-6));

        Assert.That(Look("", heavy).Hull!.MassKg, Is.GreaterThan(Look("", light).Hull!.MassKg));

        string lights = Saved("Light load", "", light, 2), heavies = Saved("Heavy load", "", heavy, 2);
        foreach (var game in new[] { _game, Game.Load(new MemoryStream(Save(_game))) })
        {
            Assert.That(game.StartingGameData.GroundDesigns[lights].Components, Is.EquivalentTo(light));
            var few = BattleAmmo(game, lights);
            Assert.That((few["round-75mm-he"], few.ContainsKey("round-75mm-sabot"), few["round-machine-gun"]), Is.EqualTo((30, false, 2400)));
            Assert.That(BattleAmmo(game, heavies)["round-75mm-he"], Is.EqualTo(2 * 15 * most));
        }
    }

    /// <summary>A weak engine is slower with more ammunition.</summary>
    [Test]
    public void ALoadTooHeavyForTheEngine_SlowsTheVehicle()
    {
        var engine = Data.GroundComponents["carrier-engine"];
        var bare = WithoutAmmo("troop-carrier").ToList();
        engine.HaulsKg = bare.Sum(c => Data.GroundComponents[c].MassKg) + 2 * 135;
        double Speed(int belts) => ClashRunner.SpeedOf(GroundDesigner.Draft(new GroundDesignSpec("", "", bare.Concat(Of("shell-box-30mm-ap", belts)).ToList(), 0), Data, "x", _red)
            .Components.Select(c => Data.GroundComponents[c]).ToList(), false, _game.GroundCombat.Rules.Clash!);
        double full = _game.GroundCombat.Rules.Clash!.VehicleSpeedMs;
        Assert.That((Speed(1), Speed(2)), Is.EqualTo((full, full)));
        Assert.That(Speed(4), Is.LessThan(full));
        Assert.That(Speed(6), Is.LessThan(Speed(4)));
    }

    [Test]
    public void ASoldiersExtraAmmunition_CountsAsEquipment_ByWeight()
    {
        string[] gunner = { "uniform", "light-machine-gun" };
        var one = Look(Human, gunner.Append("light-machine-gun-belts"));
        var belts = Pack(one, "light-machine-gun-belts");
        Assert.That((one.Problem, belts.Count, belts.Most), Is.EqualTo(("", 1, 3)), "two more are 24 of the 25 kg");
        var three = Look(Human, gunner.Concat(Of("light-machine-gun-belts", 3)));
        Assert.That((three.Problem, three.Ammo.Single().Rounds, three.KitKg), Is.EqualTo(("", 1200, one.KitKg + 24)));
        Assert.That(three.Stats.Single(s => s.Name == "A soldier can carry").Value, Is.EqualTo("2 items and 25 kg; 2 and 1 kg left, with 24 kg of extra ammunition"));
        Assert.That(three.AmmoRoom, Does.Contain("24 of the 25 kg"));
        Assert.That(Look(Human, gunner.Concat(Of("light-machine-gun-belts", 4))).Problem, Is.EqualTo("A soldier carries at most 25 kg of equipment and ammunition beyond the standard load, and this one has 36 kg."));
        // The rest of what is carried takes its share, but never the standard load.
        Assert.That(Pack(Look(Human, gunner.Append("supply-pack")), "light-machine-gun-belts").Most, Is.EqualTo(1));
        Assert.That(BattleAmmo(_game, Saved("Heavy gunner", Human, gunner.Concat(Of("light-machine-gun-belts", 3)), 4))["round-machine-gun"], Is.EqualTo(4 * 1200));
    }

    /// <summary>No ammunition at all is something to see on the table, and nothing to save: a design without any that is saved gets the standard load.</summary>
    [Test]
    public void AGunThatIsToHaveNone_StaysEmpty_AndIsNotSaved()
    {
        string[] rifleman = { "uniform", "rifle" };
        var empty = Look(Human, rifleman, "rifle");
        Assert.That((empty.Problem, empty.Ammo.Single().Rounds, empty.KitKg), Is.EqualTo(("The Rifle has no ammunition. Load some, or take the gun off.", 0, Look(Human, rifleman).KitKg - 4)));
        var refused = _server.SubmitCommand(_session, new SaveGroundDesignCommand(_red, new GroundDesignSpec("Empty", Human, rifleman, 1) { AmmoPickedFor = new[] { "rifle" } }));
        Assert.That((refused.Accepted, refused.RejectionReason), Is.EqualTo((false, empty.Problem)));
        string loaded = Saved("Loaded", Human, rifleman, 1);
        Assert.That(Data.GroundDesigns[loaded].Components,Is.EqualTo(rifleman.Append("rifle-magazines")));

        // Each gun by itself: the machine gun is empty, and the main gun has its standard load.
        var tank = Look("", WithoutAmmo("tank"), "coaxial-machine-gun");
        Assert.That(tank.Problem, Does.StartWith("The Coaxial machine gun has no ammunition"));
        Assert.That(tank.Ammo.Select(a => a.Rounds), Is.EqualTo(new[] { 60, 0 }));
    }
}
