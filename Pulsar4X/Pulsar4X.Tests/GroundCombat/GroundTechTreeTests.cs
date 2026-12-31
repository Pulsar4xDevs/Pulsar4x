using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What research ground kit, its settings and its hulls wait for, who knows how much of it at the start, and that a mod cannot ask for a tech that is not there.</summary>
[TestFixture]
public class GroundTechTreeTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech", WarpTech = "Pulsar4x.Scenario.WarpTechStart";
    static readonly string[] Blocs = { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" };

    readonly Dictionary<string, (byte[] Save, int Player)> _starts = new();
    readonly ModDataStore _data = new();

    [OneTimeSetUp]
    public void BothStarts()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        foreach (string scenario in new[] { EarlyTech, WarpTech })
        {
            ModsState.RefreshModsList("Data");
            var mods = ModsState.AvailableMods;
            var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
            var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenario);
            var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
            using var bytes = new MemoryStream();
            Game.Save(created.game, bytes);
            _starts[scenario] = (bytes.ToArray(), created.faction.Id);
        }
    }

    (Game Game, int Player) Load(string scenario) => (Game.Load(new MemoryStream(_starts[scenario].Save)), _starts[scenario].Player);

    static FactionDataStore Knows(Game game, int faction) => game.Factions[faction].Need<FactionInfoDB>().Data;

    static int LevelOf(Game game, int faction, string tech) => Knows(game, faction).Techs.TryGetValue(tech, out var known) ? known.Level : 0;

    static void Learn(Game game, int faction, string tech, int levels = 1)
    {
        Knows(game, faction).Unlock(tech);
        for (int i = 0; i < levels; i++)
            Knows(game, faction).IncrementTechLevel(tech);
    }

    static GroundKitSpec Kit(string template, params (string Id, double Value)[] values) => new("Test", template, values.ToDictionary(v => v.Id, v => v.Value));

    static string Problem(Game game, int faction, GroundKitSpec spec) => GroundKitDesigner.Stats(game, faction, spec).Problem;

    /// <summary>What it waits for, when that can be researched already.</summary>
    static string Waits(Game game, int faction, GroundKitSpec spec) => GroundKitDesigner.Stats(game, faction, spec).NeedsResearch;

    static List<string> OpenGroups(Game game, int faction)
        => game.StartingGameData.GroundGroups.Values.Where(g => g.OwnerFactionId == null && GroundDesigner.NotResearched(g, game, faction) == null).Select(g => g.UniqueID).ToList();

    [Test]
    public void EarlyTechPlayer_StartsWithRiflemen_AndTheRestWaitsForResearch()
    {
        var (game, player) = Load(EarlyTech);
        game.Settings.FreeArmies = true;
        Assert.That(OpenGroups(game, player), Is.EquivalentTo(new[] { "rifle-section", "supply-column", "fuel-column", "landing-ship-squad" }), "riflemen, the plain steel trucks that bring their ammunition and fuel, and the ship that takes both across the sea");

        using var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = player }).Session!;
        var forces = server.GetGroundForces(session);
        string Locked(string group) => forces.GroupDesigns.Single(g => g.Id == group).Locked;
        Assert.Multiple(() =>
        {
            Assert.That(Locked("rifle-section"), Is.Empty);
            foreach (string group in new[] { "tank-squad", "troop-carrier-squad", "self-propelled-battery" })
                Assert.That(Locked(group), Does.Contain("Requires Heavy Ordnance"), group);
            foreach (string group in new[] { "fighter-jet-flight", "attack-jet-flight" })
                Assert.That(Locked(group), Does.Contain("Requires "), group);
            Assert.That(Locked("anti-air-section"), Does.Contain("Requires "));
            foreach (var gun in forces.Components.Where(c => c.Kind == GroundPartKind.Gun))
                Assert.That(gun.Locked == "", Is.EqualTo(gun.Id is "rifle" or "light-machine-gun" or "coaxial-machine-gun"), $"{gun.Name}: {gun.Locked}");
        });

        int home = forces.Sites.First(s => s.Yours).ColonyId;
        CommandResult Raise(string group) => server.SubmitCommand(session, new RaiseArmyCommand(home, group, new Dictionary<string, int> { [group] = 1 }, GroundPosture.Defend));
        Assert.That(Raise("rifle-section").Accepted, Is.True);
        var refused = Raise("tank-squad");
        Assert.That((refused.Accepted, refused.RejectionReason), Is.EqualTo((false, Locked("tank-squad"))), "even when armies are free");
        var rifle = server.SubmitCommand(session, new SaveGroundKitCommand(player, Kit("chemical-slugthrower")));
        Assert.That(rifle.Accepted, Is.True, rifle.RejectionReason);
    }

    /// <summary>All that it takes for tanks and jets can be reached from what the Early Tech player can research at the start.</summary>
    [Test]
    public void EarlyTechPlayer_CanResearchItsWayToTanksAndJets()
    {
        var (game, player) = Load(EarlyTech);
        void Research(string tech)
        {
            Assert.That(Knows(game, player).IsResearchable(tech), Is.True, tech);
            Knows(game, player).IncrementTechLevel(tech);
        }
        Research("tech-industry-basics");
        Research("tech-heavy-ordnance");
        Research("tech-armour-steel");
        Assert.That(OpenGroups(game, player), Does.Contain("troop-carrier-squad").And.Not.Contain("tank-squad"));
        Research("tech-heavy-ordnance");
        Assert.That(OpenGroups(game, player), Does.Contain("tank-squad").And.Contain("self-propelled-battery").And.Not.Contain("fighter-jet-flight"));
        Research("tech-atmospheric-flight");
        Research("tech-guidance");
        Assert.That(OpenGroups(game, player), Does.Contain("fighter-jet-flight").And.Contain("attack-jet-flight").And.Not.Contain("anti-air-section"));
        Research("tech-electromagnetic-sensors");
        Research("tech-coherent-processing");
        Assert.That(OpenGroups(game, player), Is.EquivalentTo(game.StartingGameData.GroundGroups.Keys.Except(new[] { "hovercraft-squad", "exoskeleton-squad", "power-armour-squad", "spice-harvester-crew", "sandworm-brood" })), "hovercraft wait for Vectored Lift, and powered troops for techs of their own");
        Research("tech-vectored-lift");
        Research("tech-powered-exoskeleton");
        Research("tech-power-armour");
        Assert.That(OpenGroups(game, player), Is.EquivalentTo(game.StartingGameData.GroundGroups.Keys.Except(new[] { "spice-harvester-crew", "sandworm-brood" })));
    }

    /// <summary>The light exoskeleton comes early, with a starter unit to raise; sealed power armour waits for a tech after it, and for armour steel.</summary>
    [Test]
    public void EarlyTechPlayer_CanResearchItsWayToPowerArmour()
    {
        var (game, player) = Load(EarlyTech);
        var knows = Knows(game, player);
        string Needs(string part) => GroundTech.Lacks(game.StartingGameData.GroundComponents[part], null, game, player) ?? "";
        Assert.That(Needs("exoskeleton-frame"), Is.EqualTo("Requires Powered Exoskeletons"));
        Assert.That((knows.IsResearchable("tech-powered-exoskeleton"), knows.IsResearchable("tech-power-armour")), Is.EqualTo((false, false)));
        knows.IncrementTechLevel("tech-industry-basics");
        Assert.That((knows.IsResearchable("tech-powered-exoskeleton"), knows.IsResearchable("tech-power-armour")), Is.EqualTo((true, false)));
        knows.IncrementTechLevel("tech-powered-exoskeleton");
        Assert.That(OpenGroups(game, player), Does.Contain("exoskeleton-squad").And.Not.Contain("power-armour-squad"));
        Assert.That(knows.IsResearchable("tech-power-armour"), Is.True);
        Assert.That(Needs("armour-frame"), Is.EqualTo("Requires Power Armour"));
        knows.IncrementTechLevel("tech-power-armour");
        Assert.That(OpenGroups(game, player), Does.Not.Contain("power-armour-squad"), "its shell is of armour steel");
        Learn(game, player, "tech-armour-steel");
        Assert.That(OpenGroups(game, player), Does.Contain("power-armour-squad"));
        Assert.That(new[] { "fibre-actuators", "suit-fuel-cell" }.Select(Needs), Is.All.EqualTo("Requires Power Armour (level 2)"));
        Assert.That(Needs("heavy-weapon-mount"), Is.EqualTo("Requires Power Armour (level 3)"));
        string? Shell(double percent) => GroundTech.Lacks(game.StartingGameData.GroundComponents["steel-torso-shell"], new Dictionary<string, double> { ["ThicknessPercent"] = percent }, game, player);
        Assert.That(Shell(120), Is.Null);
        Assert.That(Shell(150), Does.Contain("Requires Power Armour (level 2)"));
        Assert.That(Shell(200), Does.Contain("Requires Power Armour (level 3)"));
        knows.IncrementTechLevel("tech-power-armour");
        knows.IncrementTechLevel("tech-power-armour");
        Assert.That((Needs("fibre-actuators"), Needs("heavy-weapon-mount"), Shell(200)), Is.EqualTo(("", "", (string?)null)));
    }

    [TestCase(EarlyTech)]
    [TestCase(WarpTech)]
    public void BigFactions_StartWithBasicTanksAndAircraft(string scenario)
    {
        var (game, player) = Load(scenario);
        var big = game.Factions.Values.Where(f => Blocs.Contains(f.Need<NameDB>().DefaultName)).Select(f => f.Id).ToList();
        Assert.That(big, Has.Count.EqualTo(3));
        if (scenario == WarpTech)
            big.Add(player);
        foreach (int faction in big)
            Assert.That(OpenGroups(game, faction), Is.SupersetOf(new[] { "rifle-section", "supply-column", "troop-carrier-squad", "tank-squad", "self-propelled-battery", "fighter-jet-flight", "attack-jet-flight" }),
                game.Factions[faction].Need<NameDB>().DefaultName);
    }

    /// <summary>One that starts with every tech has those that ground kit needs at a higher level at that level.</summary>
    [Test]
    public void AFactionWithEverythingUnlocked_LacksNothing()
    {
        var (game, _) = Load(WarpTech);
        int all = game.Factions.Values.Single(f => f.Need<NameDB>().DefaultName == "Luna Concord").Id;
        Assert.That(GroundTech.AllNeeds(game.StartingGameData).Where(n => LevelOf(game, all, n.Tech) < n.Level).Select(n => n.Tech), Is.Empty);
        Assert.That(Problem(game, all, Kit("chemical-slugthrower", ("CalibreMm", 120))), Does.Not.Contain("Requires"));
    }

    [Test]
    public void Calibres_OpenWithHeavyOrdnance()
    {
        var (game, player) = Load(EarlyTech);
        GroundKitSpec Gun(double calibre) => Kit("chemical-slugthrower", ("CalibreMm", calibre), ("Loading", 0));
        string At(double calibre) => Problem(game, player, Gun(calibre));
        const string Medium = "Calibre over 20 mm: Requires Heavy Ordnance.", Heavy = "Calibre over 57 mm: Requires Heavy Ordnance (level 2).";
        Assert.That(new[] { 5.5, 12.7, 20 }.Select(At), Has.None.Contain("Requires"));
        Assert.That(new[] { 20.5, 57, 57.5, 155 }.Select(At), Is.EqualTo(new[] { Medium, Medium, Heavy, Heavy }));
        Assert.That(GroundKitDesigner.Save(game, player, Kit("chemical-slugthrower", ("CalibreMm", 30)), out string problem), Is.Null);
        Assert.That(problem, Is.EqualTo(Medium));
        Learn(game, player, "tech-heavy-ordnance");
        Assert.That(new[] { 20.5, 57 }.Select(At), Has.None.Contain("Requires"));
        // The second level can be researched now, so such a gun can be designed, and waits.
        Assert.That(new[] { 57.5, 155 }.Select(c => Waits(game, player, Gun(c))), Is.All.EqualTo(Heavy));
        Assert.That(new[] { 5.5, 30, 57.5, 155 }.Select(At), Has.None.Contain("Requires"));
        Learn(game, player, "tech-heavy-ordnance");
        Assert.That(new[] { 57.5, 155 }.Select(c => Waits(game, player, Gun(c))), Is.All.Empty);
    }

    static readonly object[] _settings =
    {
        new object[] { "energy-weapon", "", 0.0, "Requires Directed Energy", "tech-early-directed-energy", 1 },
        new object[] { "ground-railgun", "", 0.0, "Requires ", "tech-rail-launchers", 1 },
        new object[] { "rapid-cannon", "", 0.0, "Requires Heavy Ordnance", "tech-heavy-ordnance", 1 },
        new object[] { "air-to-ground-missile", "", 0.0, "Requires Guidance Tech", "tech-guidance", 1 },
        new object[] { "guided-missile", "Guidance", 1.0, "Guidance Homing: Requires Guidance Tech (level 2)", "tech-guidance", 2 },
        new object[] { "anti-air-missile", "Seeker", 1.0, "Seeker Advanced: Requires Guidance Tech (level 2)", "tech-guidance", 2 },
        new object[] { "bomb-rack", "Guidance", 1.0, "Guidance Guided: Requires Guidance Tech", "tech-guidance", 1 },
        new object[] { "bomb-rack", "BombKg", 500.0, "Bomb weight over 250 kg: Requires High Explosives", "tech-high-explosives", 1 },
        new object[] { "rocket-pod", "CalibreMm", 130.0, "Calibre over 80 mm: Requires High Explosives", "tech-high-explosives", 1 },
        new object[] { "gas-turbine", "", 0.0, "Requires Precision Manufacturing", "tech-precision-manufacturing", 1 },
        new object[] { "jet-engine-kit", "", 0.0, "Requires Atmospheric Flight", "tech-atmospheric-flight", 1 },
        new object[] { "rocket-engine", "", 0.0, "Requires Chemical Rocketry", "tech-conventional-engine", 1 },
    };

    /// <summary>A template or a setting of one: refused with the name of the tech, saved but marked with it once it can be researched, and never refused to the Space Master.</summary>
    [TestCaseSource(nameof(_settings))]
    public void TemplatesAndSettings_WaitForTheirTech(string template, string property, double value, string says, string tech, int level)
    {
        var (game, player) = Load(EarlyTech);
        var blueprint = game.StartingGameData.GroundKitTemplates[template];
        if (property != "" && blueprint.NeedsTech != "" && blueprint.NeedsTech != tech)
            Learn(game, player, blueprint.NeedsTech);
        else if (level == 2)
            Learn(game, player, tech);
        var spec = property == "" ? Kit(template) : Kit(template, (property, value));
        if (blueprint.Properties.FirstOrDefault(p => p.Id == "Guidance") is { Default: 1 } && property == "")
            spec = Kit(template, ("Guidance", 0));

        bool inSight = Knows(game, player).IsResearchable(tech);
        if (!inSight)
        {
            Assert.That(Problem(game, player, spec), Does.StartWith(says));
            Assert.That(GroundKitDesigner.Save(game, player, spec, out string problem), Is.Null);
            Assert.That(problem, Does.StartWith(says));
            Knows(game, player).Unlock(tech);
        }
        Assert.That(Problem(game, player, spec), Does.Not.Contain("Requires"));
        Assert.That(Waits(game, player, spec), Does.StartWith(says));
        Assert.That(Problem(game, game.GameMasterFaction.Id, spec), Does.Not.Contain("Requires"), "the Space Master");

        var view = GroundKitDesigner.ViewOf(blueprint, game, player);
        Assert.That(property == "" ? view.Locked : view.Properties.Single(p => p.Id == property).LockedAt(value), Does.StartWith(says));
        Assert.That(property == "" || view.Properties.Single(p => p.Id == property).LockedAt(0) == "", Is.True);

        Learn(game, player, tech, level - LevelOf(game, player, tech));
        Assert.That((Problem(game, player, spec).Contains("Requires"), Waits(game, player, spec)), Is.EqualTo((false, "")));
    }

    /// <summary>What is set on a part of a unit counts too: a thermal channel, and an afterburner.</summary>
    [Test]
    public void SettingsOnAUnit_WaitForTheirTech()
    {
        var (game, player) = Load(WarpTech);
        var data = game.StartingGameData;
        string? Fitted(string part, string property) => GroundTech.Lacks(data.GroundComponents[part], new Dictionary<string, double> { [property] = 1 }, game, player);
        Assert.That(GroundTech.Lacks(data.GroundComponents["jet-exhaust"], null, game, player), Is.Null);
        Assert.That(Fitted("jet-exhaust", "Afterburner"), Is.EqualTo("Afterburner: Requires Atmospheric Flight (level 2)"));
        Assert.That(Fitted("recon-camera-suite", "Thermal"), Is.Null, "it has the detectors");
        var (early, other) = Load(EarlyTech);
        string? thermal = GroundTech.Lacks(early.StartingGameData.GroundComponents["scout-optics"], new Dictionary<string, double> { ["Thermal"] = 1 }, early, other);
        Assert.That(thermal, Is.EqualTo("Thermal channel: Requires " + _data.Techs["tech-detector-insb"].Name));

        var jet = data.GroundDesigns["fighter-jet"];
        var spec = new GroundDesignSpec("Hot jet", "", jet.Components.ToList(), 0)
            { CustomHull = jet.CustomHull!.Asked, Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["jet-exhaust"] = new Dictionary<string, double> { ["Afterburner"] = 1 } } };
        string? saved = GroundDesigner.Save(game, player, spec, out string problem);
        Assert.That(saved, Is.Not.Null, problem);
        Assert.That(GroundDesigner.NotResearched(data.GroundDesigns[saved!], game, player), Is.EqualTo("Jet exhaust cannot be built yet. Afterburner: Requires Atmospheric Flight (level 2)."));
        Learn(game, player, "tech-atmospheric-flight");
        Assert.That(GroundDesigner.NotResearched(data.GroundDesigns[saved!], game, player), Is.Null);
    }

    /// <summary>The supply truck, with a hull of each material.</summary>
    [Test]
    public void AMicroReactor_WaitsForNuclearPower_AndAFuelCellDoesNot()
    {
        var (game, player) = Load(EarlyTech);
        var parts = game.StartingGameData.GroundDesigns["supply-truck"].Components.Where(c => c is not ("truck-engine" or "fuel-tank")).ToList();
        string? Waits(double source, params string[] more) => GroundDesigner.NotResearched(GroundDesigner.Draft(new GroundDesignSpec("Electric truck", "", parts.Concat(more).Append("electric-drive").Append("power-supply").ToList(), 0)
            { CustomHull = new GroundCustomHullSpec { Material = "steel" }, Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["power-supply"] = new Dictionary<string, double> { ["Source"] = source } } }, game.StartingGameData, "draft", player), game, player);
        if (LevelOf(game, player, "tech-fuel-cells") == 0)
            Learn(game, player, "tech-fuel-cells");
        Assert.That(Waits(0, "fuel-tank"), Is.Null);
        Assert.That(Waits(1), Does.Contain("Power source Micro-reactor: Requires "));
        Learn(game, player, "tech-early-nuclear-power");
        Assert.That(Waits(1), Is.Null);
    }

    static GroundDesignSpec Truck(Game game, string material, double plateMm = 10) => new("Truck of " + material, "", game.StartingGameData.GroundDesigns["supply-truck"].Components.ToList(), 0)
        { CustomHull = new GroundCustomHullSpec { Material = material, FrontMm = plateMm, SidesMm = plateMm, RearMm = plateMm, RoofMm = plateMm, BellyMm = plateMm } };

    [Test]
    public void HullMaterials_WaitForTheirTech_ButSteelAndAluminiumAreOpen()
    {
        var (game, player) = Load(EarlyTech);
        var techs = new Dictionary<string, string>
        {
            ["steel"] = "", ["aluminium"] = "", ["armour-steel"] = "tech-armour-steel", ["hard-steel"] = "tech-armour-steel", ["carbon-fibre"] = "tech-composite-armour", ["ceramic"] = "tech-ceramic-armour",
        };
        Assert.That(game.GroundCombat.Rules.CustomHull.Materials, Is.EquivalentTo(techs.Keys));
        foreach (var (material, tech) in techs)
        {
            string says = tech == "" ? "" : $"Requires {game.StartingGameData.Techs[tech].Name}";
            Assert.That(GroundTech.LackForHull(material, game, player)?.Reason ?? "", Is.EqualTo(says), material);
            Assert.That(GroundTech.LackForHull(material, game, game.GameMasterFaction.Id), Is.Null);
            Assert.That(GroundDesigner.Stats(game, game.GameMasterFaction.Id, Truck(game, material)).Problem, Does.Not.Contain("Requires"));
            string? saved = GroundDesigner.Save(game, player, Truck(game, material), out string problem);
            if (tech == "" || Knows(game, player).IsResearchable(tech))
                Assert.That(saved, Is.Not.Null, problem);
            else
                Assert.That((saved, problem.EndsWith($"cannot be built yet. {says}.")), Is.EqualTo(((string?)null, true)), problem);
        }
        foreach (string tech in techs.Values.Where(t => t != "").Distinct())
            Learn(game, player, tech);
        foreach (string material in techs.Keys)
            Assert.That(GroundDesigner.NotResearched(GroundDesigner.Draft(Truck(game, material), game.StartingGameData, "draft", player), game, player), Is.Null, material);
    }

    [Test]
    public void Aluminium_IsAThirdOfTheWeight_AndPoorArmour()
    {
        var (game, player) = Load(WarpTech);
        var data = game.StartingGameData;
        Assert.That(data.ParticleMaterials["aluminium"].Density, Is.EqualTo(2700));
        GroundDesignBlueprint Of(string material) => GroundDesigner.Draft(Truck(game, material, 20), data, "of-" + material, player);
        double Plates(string material) => Of(material).CustomHull!.PlatesKg;
        Assert.That(Plates("aluminium") / Plates("steel"), Is.EqualTo(2700.0 / 7850).Within(0.02));

        var round = data.GroundRounds[data.GroundComponents["autocannon-30mm"].Round];
        var rifle = GroundKitDesigner.Make(data.GroundKitTemplates["chemical-slugthrower"], Kit("chemical-slugthrower", ("CalibreMm", 12.5), ("Ball", 0), ("Ap", 1)), "test", player).Rounds[0];
        double Through(GroundRoundBlueprint shot, string material)
        {
            var cell = game.GroundCombat.TestTable(shot, Of(material)).Row(GroundAspect.Front, GroundExposure.Open, 1, game.GroundCombat.Rules);
            double harm = 1 - (double)cell.Counts[0] / cell.Shots;
            TestContext.Out.WriteLine($"{shot.Name} at 20 mm of {material}: {100 * harm:0.0} % of hits do harm");
            return harm;
        }
        foreach (string better in new[] { "steel", "armour-steel" })
            Assert.That(Through(rifle, "aluminium"), Is.GreaterThan(Through(rifle, better)), better);
        Assert.That(Through(round, "aluminium"), Is.GreaterThan(0));
        foreach (string jet in new[] { "fighter-jet", "attack-jet" })
            Assert.That(data.GroundDesigns[jet].CustomHull!.Spec.Material, Is.EqualTo("aluminium"));
    }

    /// <summary>Walkers, ducted fans and beating wings are two or three steps from the first techs, and none of them waits for exotic armour.</summary>
    [Test]
    public void ExoticMovers_AreInTheMiddleOfTheTree()
    {
        string[] ParentsOf(string id) => _data.Techs.Values.Where(t => t.Unlocks != null && t.Unlocks.Values.Any(u => u.Contains(id))).Select(t => t.UniqueID).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(ParentsOf("tech-atmospheric-flight"), Is.EqualTo(new[] { "tech-industry-basics" }));
            Assert.That(ParentsOf("tech-heavy-ordnance"), Is.EqualTo(new[] { "tech-industry-basics" }));
            Assert.That(ParentsOf("tech-vectored-lift"), Is.EqualTo(new[] { "tech-atmospheric-flight" }));
            Assert.That(ParentsOf("tech-flapping-flight"), Is.EqualTo(new[] { "tech-atmospheric-flight" }));
            Assert.That(ParentsOf("tech-legged-locomotion"), Is.EqualTo(new[] { "tech-precision-manufacturing" }));
        });
        var (game, player) = Load(WarpTech);
        // Before the loop, which learns Vectored Lift for the ducted-fan pods.
        foreach (string part in new[] { "hover-skirt", "thrust-fans" })
        {
            var mover = game.StartingGameData.GroundComponents[part];
            Assert.That(GroundTech.Lacks(mover, null, game, player), Is.EqualTo("Requires " + _data.Techs["tech-vectored-lift"].Name), part);
            Assert.That(GroundTech.Lacks(mover, null, game, game.GameMasterFaction.Id), Is.Null, part);
        }
        foreach (var (part, tech) in new[] { ("walker-legs", "tech-legged-locomotion"), ("fan-pods", "tech-vectored-lift"), ("ornithopter-wings", "tech-flapping-flight") })
        {
            var mover = game.StartingGameData.GroundComponents[part];
            Assert.That(GroundTech.Lacks(mover, null, game, player), Is.EqualTo("Requires " + _data.Techs[tech].Name));
            Assert.That(GroundTech.Lacks(mover, null, game, game.GameMasterFaction.Id), Is.Null);
            Learn(game, player, tech);
            Assert.That(GroundTech.Lacks(mover, null, game, player), Is.Null);
        }
    }

    /// <summary>The windows of a player who knows next to nothing: what waits for a tech in sight can be picked and says so, and what is further off cannot be.</summary>
    [Test]
    public void TheDesignScreens_ShowWhatIsLocked()
    {
        var (game, player) = Load(EarlyTech);
        using var screen = new HeadlessClient(game, player);
        FunctionBar.GetInstance().SetActive();
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, null);
        screen.Frame(3);
        foreach (var template in GroundForcesSource.Get(screen.Client).KitTemplates)
        {
            kit.SelectTemplate(template.Id);
            screen.Frame(3);
            string waits = template.Locked == "" ? "" : template.Locked + ".";
            Assert.That(template.OutOfSight ? kit.StatsForTest!.Problem : kit.StatsForTest!.NeedsResearch, Is.EqualTo(waits), template.Id);
        }
        kit.SelectTemplate("chemical-slugthrower");
        kit.Set("CalibreMm", 75);
        screen.Frame(3);
        Assert.That(kit.StatsForTest!.Problem, Is.EqualTo("Calibre over 57 mm: Requires Heavy Ordnance (level 2)."));

        panel.OpenDesigner(DesignTabs.GroundUnit, "tank");
        screen.Frame(3);
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        var hull = (GroundHullEditor)typeof(GroundUnitDesigner).GetField("_hull", HeadlessClient.Any)!.GetValue(units)!;
        void New(bool flies)
        {
            typeof(GroundUnitDesigner).GetMethod("StartNew", HeadlessClient.Any)!.Invoke(units, new object[] { flies ? "Aircraft" : "Vehicle", GroundForcesSource.Get(screen.Client) });
            screen.Frame(3);
        }
        New(true);
        Assert.That(hull.Spec.Material, Is.EqualTo("aluminium"));
        New(false);
        Assert.That(hull.Spec.Material, Is.EqualTo("steel"), "armour steel is locked");
        Assert.That(screen.Items.Keys, Does.Not.Contain("material-armour-steel"), "its tech is not in sight");
        screen.Click("material-aluminium");
        Assert.That(hull.Spec.Material, Is.EqualTo("aluminium"));
        Knows(game, player).Unlock("tech-armour-steel");
        GroundForcesSource.Refresh();
        screen.Frame(3);
        screen.Click("material-armour-steel");
        Assert.That(hull.Spec.Material, Is.EqualTo("armour-steel"));

        var forces = GroundForcesWindow.GetInstance();
        forces.Open(GroundForcesWindow.View.Raise);
        screen.Frame(3);
        var picked = (Dictionary<string, int>)typeof(GroundForcesWindow).GetField("_groups", HeadlessClient.Any)!.GetValue(forces)!;
        Assert.That(picked.Where(p => p.Value > 0), Is.Empty, "the player picks what a new army has");
    }

    [Test]
    public void ATechThatIsNotThere_IsFoundWhenTheModLoads()
    {
        ModDataStore Fresh()
        {
            var store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
            return store;
        }
        Assert.That(ModDataReferences.FindMissing(Fresh()), Is.Empty);

        var data = Fresh();
        data.GroundComponents["main-rotor"].NeedsTech = "tech-atmosferic-flight";
        data.GroundComponents["propeller"].NeedsTechLevel = 3;
        data.GroundKitTemplates["energy-weapon"].NeedsTech = "tech-lasers";
        data.GroundKitTemplates["chemical-slugthrower"].Properties.Single(p => p.Id == "CalibreMm").Gates[1].NeedsTech = "tech-heavy-guns";
        data.GroundKitTemplates["fitting-optics"].Properties.Single(p => p.Id == "Thermal").Gates[0].NeedsTech = "";
        var hull = data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull;
        hull.MaterialTechs["ceramic"] = "tech-pottery";
        hull.MaterialTechs["wood"] = "tech-armour-steel";
        Assert.That(ModDataReferences.FindMissing(data).Select(e => (e.ObjectId, e.Field, e.MissingId)), Is.EquivalentTo(new[]
        {
            ("main-rotor", "NeedsTech", "tech-atmosferic-flight"),
            ("propeller", "NeedsTech", "tech-atmospheric-flight level 3"),
            ("energy-weapon", "NeedsTech", "tech-lasers"),
            ("chemical-slugthrower", "CalibreMm.NeedsTech", "tech-heavy-guns"),
            ("fitting-optics", "Thermal.NeedsTech", ""),
            (CoreIds.GroundCombatRules, "MaterialTechs.ceramic", "tech-pottery"),
            (CoreIds.GroundCombatRules, "MaterialTechs", "wood"),
        }));
    }
}
