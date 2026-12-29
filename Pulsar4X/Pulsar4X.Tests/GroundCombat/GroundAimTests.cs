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
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How well people are aimed at by distance, the gunner's sight and the commander's optics of vehicles, and guns whose own scope and support do not count.</summary>
[TestFixture]
public class GroundAimTests
{
    const string Slugthrower = "chemical-slugthrower", Sight = "gun-sight", Periscope = "commander-periscope";
    const double Ballistic = 3, Tripod = 2;

    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    GroundClashRulesBlueprint Rules => _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
    GroundCrewRulesBlueprint Crew => _data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!.Crew;

    /// <summary>The error about where the target is that a gun without any spread hits with.</summary>
    static double ErrorM(double range, GroundClashRulesBlueprint rules, bool person = true, double share = 1, bool moved = false)
        => Math.Sqrt(-1 / (2 * Math.PI * Math.Log(1 - ClashState.HitChance(1, new GroundComponentBlueprint { PlaceErrorShare = share }, new GroundRoundBlueprint(), range, person, moved, rules))));

    GroundKitSpec Spec(string preset, params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(_data.GroundKitTemplates[Slugthrower].Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return new GroundKitSpec(preset, Slugthrower, values);
    }

    GroundKitDesigner.Kit Make(GroundKitSpec spec) => GroundKitDesigner.Make(_data.GroundKitTemplates[Slugthrower], spec, "test", 1);

    GroundDesignBlueprint Draft(params string[] parts) => GroundDesigner.Draft(new GroundDesignSpec("Test", "", parts, 1), _data, "test", 1);
    string[] Tank(params string[] extra) => _data.GroundDesigns["tank"].Components.Where(c => c is not (Sight or Periscope)).Concat(extra).ToArray();

    [Test]
    public void TheErrorAboutWherePeopleAre_ShrinksWithTheDistance_DownToALeast()
    {
        double full = Rules.PersonPlaceErrorM, fullAt = Rules.PersonPlaceErrorFullAtM, least = Rules.PersonPlaceErrorLeastM;
        Assert.That(least, Is.GreaterThan(0).And.LessThan(full));
        Assert.That(new[] { fullAt, 2 * fullAt }.Select(m => ErrorM(m, Rules)), Has.All.EqualTo(full).Within(1e-6), "far off as before");
        Assert.That(ErrorM(0.9 * fullAt, Rules), Is.EqualTo(0.9 * full).Within(1e-6));
        Assert.That(new[] { 10, fullAt * least / full }.Select(m => ErrorM(m, Rules)), Has.All.EqualTo(least).Within(1e-6));
        Assert.That(new[] { 10, 300, fullAt, 2 * fullAt }.Select(m => ErrorM(m, Rules, person: false)), Has.All.EqualTo(Rules.VehiclePlaceErrorM).Within(1e-6), "vehicles");
        Rules.PersonPlaceErrorFullAtM = 0;
        Assert.That(new[] { 10, 300, 2 * fullAt }.Select(m => ErrorM(m, Rules)), Has.All.EqualTo(full).Within(1e-6), "data without it");
    }

    [Test]
    public void AGunThatNoSoldierCanCarry_HasNoScopeOrSupport_AndTheyCountForNothing()
    {
        foreach (string preset in new[] { "Autocannon", "Tank cannon", "Howitzer" })
        {
            var (plain, with) = (Make(Spec(preset, ("Optics", 0), ("Support", 0))), Make(Spec(preset, ("Optics", Ballistic), ("Support", Tripod))));
            Assert.That(JToken.DeepEquals(JObject.FromObject(with.Part), JObject.FromObject(plain.Part)), Is.True, preset + ": weight, goods, spread and all");
            Assert.That(with.Stats, Is.EqualTo(plain.Stats), preset);
        }
        var (bare, scoped) = (Make(Spec("Infantry rifle")), Make(Spec("Infantry rifle", ("Optics", Ballistic), ("Support", 1))));
        Assert.That(scoped.Part.MassKg, Is.GreaterThan(bare.Part.MassKg));
        Assert.That(scoped.Part.PlaceErrorShare, Is.LessThan(1));
        Assert.That(scoped.Part.ExtraGoods.Values.Sum(), Is.GreaterThan(0));
    }

    /// <summary>The gun alone a soldier could carry, so its tripod can be set; with it he cannot, and on a vehicle the tripod weighs and does nothing.</summary>
    [Test]
    public void ALightGunMadeTooHeavyByItsTripod_IsAVehiclesGun_WithoutIt()
    {
        var length = Enumerable.Range(40, 120).First(l => GroundDesigner.ForSoldiers(Make(Spec("Anti-materiel rifle", ("Optics", 0), ("Support", 0), ("BarrelCalibres", l))).Part) && !GroundDesigner.ForSoldiers(Make(Spec("Anti-materiel rifle", ("Optics", 0), ("Support", Tripod), ("BarrelCalibres", l))).Part));
        var (bare, heavy) = (Make(Spec("Anti-materiel rifle", ("Optics", 0), ("Support", 0), ("BarrelCalibres", length))), Make(Spec("Anti-materiel rifle", ("Optics", 0), ("Support", Tripod), ("BarrelCalibres", length))));
        Assert.That((heavy.Part.MassKg, heavy.Part.PlaceErrorShare, heavy.Part.MovingSpreadMrad), Is.EqualTo((bare.Part.MassKg, 1.0, 0.0)));
        Assert.That(heavy.Part.TemplateValues["Support"], Is.EqualTo(Tripod), "still there to be taken off");
        Assert.That(heavy.Stats.Single(s => s.Name == "Optics and support").Value, Does.Contain("too heavy for a soldier"));
    }

    [Test]
    public void AGunnersSight_HelpsAllGunsFromAHalt_AndTheBetterOfTwoCounts()
    {
        double share = _data.GroundComponents[Sight].PlaceErrorShare;
        Assert.That(share, Is.EqualTo(0.5));
        double[] Shares(params string[] parts) => new ClashRunner(Tanks(parts), new DuelTables(), null!).PieceOf("mine").Weapons.Select(w => w.Gun.PlaceErrorShare).ToArray();
        Assert.That(Shares(Tank()), Is.EqualTo(new[] { 1.0, 1.0 }), "cannon and machine gun, as before");
        Assert.That(Shares(Tank(Sight)), Is.EqualTo(new[] { share, share }));
        Assert.That(Shares(Tank(Periscope)), Is.EqualTo(new[] { 1.0, 1.0 }), "that one is for spotting");
        Assert.That(ErrorM(2000, Rules, share: share), Is.EqualTo(Rules.PersonPlaceErrorM * share).Within(1e-6));
        Assert.That(ErrorM(2000, Rules, share: share, moved: true), Is.EqualTo(Rules.PersonPlaceErrorM).Within(1e-6));

        var sight = new[] { _data.GroundComponents[Sight] };
        double Aimed(double own) => GroundGunMounts.Aimed(new GroundComponentBlueprint { PlaceErrorShare = own }, sight).PlaceErrorShare;
        Assert.That((Aimed(1), Aimed(0.7), Aimed(0.3)), Is.EqualTo((share, share, 0.3)));
        Assert.That(_data.GroundComponents["tank-gun-75mm"].PlaceErrorShare, Is.EqualTo(1), "the gun of the game data is as it was");

        ModDataStore Tanks(string[] parts)
        {
            _data.GroundDesigns["mine"] = Draft(parts);
            return _data;
        }
    }

    [Test]
    public void AGunnersSight_StandsOnTheGun_AndGoesOnlyWhereThereIsOne()
    {
        var tank = Draft(Tank(Sight));
        Assert.That(GroundDesigner.Problem(tank, 1, _data), Is.Null);
        var places = tank.CustomHull!.Spec.Places;
        var (gun, sight) = (places.Single(p => p.Component == "tank-gun-75mm"), places.Single(p => p.Component == Sight));
        Assert.That(sight.ZM, Is.GreaterThan(gun.ZM));
        Assert.That(GroundCustomHull.MountOf(tank.CustomHull, tank.PartsIn(_data), _data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull)!.SlotIds, Has.Member(Sight + ".1"));
        string? With(string design)
        {
            var one = JObject.FromObject(_data.GroundDesigns[design]).ToObject<GroundDesignBlueprint>()!;
            one.Components.Add(Sight);
            return GroundDesigner.Problem(one, 1, _data);
        }
        Assert.That(With("supply-truck"), Does.Contain("Add a gun"));
        Assert.That(With("fighter-jet"), Does.Contain("aircraft"));
        Assert.That(GroundDesigner.Problem(Draft(Tank(Sight, Sight)), 1, _data), Is.Not.Null, "one is enough");
    }

    [Test]
    public void OpticsAreForTheCommander_AndDoHalfWithoutOne()
    {
        double optics = _data.GroundComponents[Periscope].SpotsShare, half = Crew.OpticsShareWithoutCommander, bonus = Crew.CommanderSightShare;
        Assert.That(half, Is.EqualTo(0.5));
        GroundCrewWork Of(int crew) => GroundCrewWork.Of(Enumerable.Repeat("crewman", crew).Append("autocannon-30mm").Append("tank-engine").Select(c => _data.GroundComponents[c]).ToList(), false, Crew);
        Assert.That((Of(2).HasCommander(0), Of(3).HasCommander(0)), Is.EqualTo((false, true)));
        Assert.That(Of(3).Sight(optics, 0, Crew), Is.EqualTo(optics * bonus).Within(1e-9));
        Assert.That(Of(2).Sight(optics, 0, Crew), Is.EqualTo(1 + (optics - 1) * half).Within(1e-9));
        Assert.That(Of(3).Sight(optics, 1, Crew), Is.EqualTo(Of(2).Sight(optics, 0, Crew)), "one of three is hurt");
        Assert.That((Of(2).Sight(1, 0, Crew), Of(3).Sight(1, 0, Crew)), Is.EqualTo((1.0, bonus)), "without optics: plain eyes, and those of the commander");
        Assert.That(default(GroundCrewWork).Sight(optics, 0, Crew), Is.EqualTo(optics), "soldiers and aircraft");
        Crew.OpticsShareWithoutCommander = 1;
        Assert.That(Of(2).Sight(optics, 0, Crew), Is.EqualTo(optics), "as in data from before");
    }

    /// <summary>Whoever can shoot at soldiers from a vehicle of its own class has a sight, and one of the crew for the optics that it carries.</summary>
    [Test]
    public void TheStockVehicles_HaveSomebodyForTheirOptics()
    {
        foreach (var design in _data.GroundDesigns.Values.Where(d => d.Species == "" && !d.Deleted))
        {
            var parts = design.PartsIn(_data).ToList();
            var work = GroundCrewWork.Of(parts, false, Crew);
            if (work.Crew > 0 && parts.Any(p => p.UniqueID is Periscope or "scout-optics"))
                Assert.That(work.HasCommander(0), Is.True, design.UniqueID);
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, design.UniqueID);
        }
        foreach (string design in new[] { "troop-carrier", "tank", "patrol-boat", "gunboat", "hovercraft", "amphibious-carrier" })
            Assert.That(_data.GroundDesigns[design].Components, Has.Member(Sight), design);
    }

    /// <summary>A save from before all this: people are easier to hit close by there too, a sight can be had, and what it has stays as it was.</summary>
    [Test]
    public void AnOldSave_GetsTheNewAim_AndKeepsItsDesignsAndItsRuleForOptics()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        var (game, faction) = (created.game, created.faction);
        var heavy = Spec("Autocannon", ("Optics", Ballistic), ("Support", Tripod));
        var stats = GroundKitDesigner.Stats(game, faction.Id, heavy);
        Assert.That(stats.Hidden, Is.EquivalentTo(new[] { "Optics", "Support", "Suppressor" }), "what the window leaves out");
        Assert.That(stats.Goods, Is.EqualTo(GroundKitDesigner.Stats(game, faction.Id, Spec("Autocannon")).Goods), "nor do they cost anything");
        Assert.That(GroundKitDesigner.Stats(game, faction.Id, Spec("Infantry rifle")).Hidden, Is.Empty);

        var json = JObject.Parse(Game.Save(game));
        var old = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        foreach (var rules in ((JObject)old["GroundCombatRules"]!).PropertyValues().OfType<JObject>())
        {
            Assert.That(((JObject)rules["Clash"]!).Remove("PersonPlaceErrorFullAtM") && ((JObject)rules["Clash"]!).Remove("PersonPlaceErrorLeastM"), Is.True);
            Assert.That(((JObject)rules["Battle"]!["Crew"]!).Remove("OpticsShareWithoutCommander"), Is.True);
        }
        foreach (var property in old["GroundKitTemplates"]![Slugthrower]!["Properties"]!.OfType<JObject>())
            property.Remove("When");
        Assert.That(((JObject)old["GroundKitTemplates"]!).Remove("fitting-gun-sight") && ((JObject)old["GroundComponents"]!).Remove(Sight), Is.True);
        foreach (var design in ((JObject)old["GroundDesigns"]!).PropertyValues().OfType<JObject>())
            foreach (var one in design["Components"]!.Where(c => (string?)c == Sight).ToList())
                one.Remove();
        var had = ((JObject)old["GroundDesigns"]!).Properties().Where(p => p.Value is JObject).ToDictionary(p => p.Name, p => p.Value["Components"]!.Select(c => (string)c!).ToList());

        foreach (var loaded in new[] { GameSetup.LoadSaveJson(json.ToString()).Item1, GameSetup.LoadSaveJson(Game.Save(GameSetup.LoadSaveJson(json.ToString()).Item1)).Item1 })
        {
            var data = loaded.StartingGameData;
            var rules = data.GroundCombatRules[CoreIds.GroundCombatRules];
            Assert.That((rules.Clash!.PersonPlaceErrorFullAtM, rules.Clash.PersonPlaceErrorLeastM), Is.EqualTo((Rules.PersonPlaceErrorFullAtM, Rules.PersonPlaceErrorLeastM)));
            Assert.That(rules.Battle!.Crew.OpticsShareWithoutCommander, Is.EqualTo(1));
            Assert.That(GroundKitDesigner.Stats(loaded, faction.Id, heavy).Hidden, Is.EquivalentTo(new[] { "Optics", "Support", "Suppressor" }));
            Assert.That(data.GroundDesigns["tank"].Components, Is.EqualTo(had["tank"]));
            Assert.That(GroundDesigner.Problem(data.GroundDesigns["tank"], 1, data), Is.Null);
            Assert.That(new ClashRunner(data, new DuelTables(), null!).PieceOf("tank").Weapons.Select(w => w.Gun.PlaceErrorShare), Has.All.EqualTo(1));
            var sighted = GroundDesigner.Draft(new GroundDesignSpec("Test", "", had["tank"].Append(Sight).ToList(), 1) { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { [Sight] = new Dictionary<string, double> { ["AperturePercent"] = 200 } } }, data, "test", 1);
            Assert.That(GroundDesigner.Problem(sighted, 1, data), Is.Null, "a sight can be had");
            Assert.That(sighted.PartsIn(data).Single(p => GroundGunMounts.IsSight(p)).PlaceErrorShare, Is.LessThan(0.5), "a larger one");
        }
    }
}
