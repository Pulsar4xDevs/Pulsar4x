using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Which ground units, parts and groups a player is shown: not the obsolete, the deleted, the stock ones when they are hidden, or what waits for research that is not in sight.</summary>
[TestFixture]
public class GroundDesignListTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech", WarpTech = "Pulsar4x.Scenario.WarpTechStart";
    static readonly Dictionary<string, int> _none = new();

    readonly Dictionary<string, (byte[] Save, int Player)> _starts = new();
    string _dir = "";

    [OneTimeSetUp]
    public void BothStarts()
    {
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

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "p4x-ground-lists-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        GroundDesignUi.HideStock = false;
        Directory.Delete(_dir, true);
    }

    /// <summary>A player at the start of a scenario, who gives orders and looks at what comes of them.</summary>
    sealed class Player : IDisposable
    {
        public readonly Game Game;
        public readonly int Id;
        readonly EngineGameServer _server;
        readonly PlayerSession _session;

        public Player(byte[] save, int id)
        {
            Game = Game.Load(new MemoryStream(save));
            Game.Settings.FreeArmies = true;
            Id = id;
            _server = new EngineGameServer(Game);
            _session = _server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = id }).Session!;
        }

        public Entity Faction => Game.Factions[Id];
        public FactionDataStore Knows => Faction.Need<FactionInfoDB>().Data;
        public GroundForcesView Forces => _server.GetGroundForces(_session);
        public GroundDesignStats Preview(GroundDesignSpec spec) => _server.PreviewGroundDesign(_session, spec);

        public string Done(GameCommand command)
        {
            var result = _server.SubmitCommand(_session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }

        public string Refused(GameCommand command)
        {
            var result = _server.SubmitCommand(_session, command);
            Assert.That(result.Accepted, Is.False, command.ToString());
            return result.RejectionReason!;
        }

        public RaiseArmyCommand Raise(string group) => new(Forces.Sites.First(s => s.Yours).ColonyId, "Army of " + group, new Dictionary<string, int> { [group] = 1 }, GroundPosture.Defend);

        public byte[] Saved()
        {
            using var bytes = new MemoryStream();
            Game.Save(Game, bytes);
            return bytes.ToArray();
        }

        public void Dispose() => _server.Dispose();
    }

    Player Start(string scenario) => new(_starts[scenario].Save, _starts[scenario].Player);

    /// <summary>With a profile to save designs to, as each new game has that is begun with it.</summary>
    Player NewGameWith(string profile)
    {
        var player = Start(WarpTech);
        FactionProfileLibrary.AttachAndApply(player.Game, player.Faction, _dir, profile);
        return player;
    }

    string NewProfile() => FactionProfileStore.CreateNew(_dir, new FactionProfileData { Name = "Lists", LibraryEnabled = true });

    FactionProfileData Disk(string profile) => FactionProfileStore.Load(_dir, profile)!;

    static GroundKitSpec Rifle(Player player)
    {
        var template = player.Game.StartingGameData.GroundKitTemplates["chemical-slugthrower"];
        return new GroundKitSpec("Own rifle", template.UniqueID, new Dictionary<string, double>(template.Presets.Single(p => p.Name == "Infantry rifle").Values));
    }

    static GroundDesignSpec Trooper(string rifle) => new("Own trooper", "species-human", new[] { "helmet", "uniform", rifle }, 6);

    /// <summary>A rifle, a trooper with it, and a group of troopers and stock soldiers.</summary>
    static (string Rifle, string Trooper, string Group) Make(Player player)
    {
        string rifle = player.Done(new SaveGroundKitCommand(player.Id, Rifle(player)));
        string trooper = player.Done(new SaveGroundDesignCommand(player.Id, Trooper(rifle)));
        string group = player.Done(new SaveGroundGroupCommand(player.Id, new GroundGroupSpec("", "Own group", new Dictionary<string, int> { [trooper] = 2, ["rifle-soldier"] = 2 })));
        return (rifle, trooper, group);
    }

    [Test]
    public void AnObsoleteDesign_IsNotRaised_StaysInTheProfile_AndCanBeBroughtBack()
    {
        string profile = NewProfile();
        using var player = NewGameWith(profile);
        var (rifle, trooper, group) = Make(player);
        string formation = player.Done(new SaveGroundFormationCommand(player.Id, new GroundFormationSpec("", "Own company", new Dictionary<string, int> { [group] = 1 }, _none)));
        void Mark(bool obsolete)
        {
            player.Done(new SetGroundDesignObsoleteCommand(player.Id, trooper, obsolete));
            player.Done(new SetGroundKitDesignObsoleteCommand(player.Id, rifle, obsolete));
            player.Done(new SetGroundGroupObsoleteCommand(player.Id, group, obsolete));
        }

        Mark(true);
        // Also in the game when it is loaded again.
        using var loaded = new Player(player.Saved(), player.Id);
        foreach (var one in new[] { player, loaded })
        {
            var forces = one.Forces;
            Assert.That(forces.Designs.Where(d => d.Obsolete).Select(d => d.Id), Is.EqualTo(new[] { trooper }));
            Assert.That(forces.GroupDesigns.Where(g => g.Obsolete).Select(g => g.Id), Is.EquivalentTo(new[] { trooper, group }), "the group that was saved with the trooper too");
            Assert.That(forces.Components.Where(c => c.Obsolete && !c.ComesWithGun).Select(c => c.Id), Is.EqualTo(new[] { rifle }));
            foreach (string id in new[] { trooper, group })
                Assert.That(one.Refused(one.Raise(id)), Does.Contain("is obsolete"));
            // What was made with it before goes on.
            one.Done(new RaiseArmyCommand(forces.Sites.First(s => s.Yours).ColonyId, "Company", _none, GroundPosture.Defend) { Formations = new Dictionary<string, int> { [formation] = 1 } });
        }

        // The profile does not know of it: a new game has them all, and in use.
        Assert.That((Disk(profile).GroundKitDesigns.Count, Disk(profile).GroundDesigns.Count, Disk(profile).GroundGroups.Count), Is.EqualTo((1, 1, 1)));
        using (var next = NewGameWith(profile))
        {
            Assert.That(next.Forces.Designs.Where(d => d.Yours).Select(d => (d.Name, d.Obsolete)), Is.EqualTo(new[] { ("Own trooper", false) }));
            Assert.That(next.Forces.Components.Where(c => c.Yours && !c.ComesWithGun).Select(c => (c.Name, c.Obsolete)), Is.EqualTo(new[] { ("Own rifle", false) }));
            Assert.That(next.Forces.GroupDesigns.Where(g => g.Yours).Select(g => (g.Name, g.Obsolete)), Is.EquivalentTo(new[] { ("Own trooper", false), ("Own group", false) }));
        }

        Mark(false);
        Assert.That(player.Forces.Designs.Any(d => d.Obsolete) || player.Forces.Components.Any(c => c.Obsolete) || player.Forces.GroupDesigns.Any(g => g.Obsolete), Is.False);
        foreach (string id in new[] { trooper, group })
            player.Done(player.Raise(id));

        // Stock ones are nobody's to mark.
        player.Refused(new SetGroundDesignObsoleteCommand(player.Id, "rifle-soldier", true));
        player.Refused(new SetGroundKitDesignObsoleteCommand(player.Id, "rifle", true));
        player.Refused(new SetGroundGroupObsoleteCommand(player.Id, "rifle-section", true));
    }

    /// <summary>In whatever order, and also when what has it is kept: nothing that was deleted is in the next game.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void ADeletedDesign_LeavesTheGameAndTheProfile_AndIsNotInANewGame(bool obsoleteFirst)
    {
        string profile = NewProfile();
        using var player = NewGameWith(profile);
        var (rifle, trooper, group) = Make(player);
        player.Done(player.Raise(trooper));
        if (obsoleteFirst)
        {
            player.Done(new SetGroundKitDesignObsoleteCommand(player.Id, rifle, true));
            player.Done(new SetGroundDesignObsoleteCommand(player.Id, trooper, true));
        }

        string[] Units(Player of) => of.Forces.Designs.Where(d => d.Yours && !d.Deleted).Select(d => d.Name).ToArray();
        string[] Parts(Player of) => of.Forces.Components.Where(c => c.Yours && !c.Deleted && !c.ComesWithGun).Select(c => c.Name).ToArray();
        string[] Groups(Player of) => of.Forces.GroupDesigns.Where(g => g.Yours && !g.Deleted).Select(g => g.Name).ToArray();

        // The rifle, that the trooper has: he keeps it here, and he waits for one of its name in a new game.
        player.Done(new DeleteGroundKitDesignCommand(player.Id, rifle));
        Assert.That((Disk(profile).GroundKitDesigns.Count, Disk(profile).GroundDesigns.Count), Is.EqualTo((0, 1)));
        Assert.That((Units(player), Parts(player)), Is.EqualTo((new[] { "Own trooper" }, Array.Empty<string>())));
        using (var next = NewGameWith(profile))
        {
            Assert.That(Units(next).Concat(Parts(next)).Concat(Groups(next)), Is.Empty);
            next.Done(new SaveGroundKitCommand(next.Id, Rifle(next)));
            FactionProfileLibrary.EvaluateUnlocks(next.Game, next.Faction);
            Assert.That(Units(next), Is.EqualTo(new[] { "Own trooper" }));
            // That put a rifle into the profile again.
            next.Done(new DeleteGroundKitDesignCommand(next.Id, next.Forces.Components.Single(c => c.Yours && !c.ComesWithGun).Id));
        }

        // The trooper, that the group has.
        player.Done(new DeleteGroundDesignCommand(player.Id, trooper));
        Assert.That((Disk(profile).GroundDesigns.Count, Disk(profile).GroundGroups.Select(g => g.Name).Single()), Is.EqualTo((0, "Own group")));
        Assert.That(player.Forces.Armies.Single(a => a.Name == "Army of " + trooper).Groups.Single().Name, Is.EqualTo("Own trooper"), "those who stand already stay");
        player.Done(player.Raise(group));
        using (var next = NewGameWith(profile))
            Assert.That(Units(next).Concat(Parts(next)).Concat(Groups(next)), Is.Empty);

        // The group, that an army has.
        player.Done(new DeleteGroundFormationCommand(player.Id, group));
        Assert.That(Disk(profile).GroundGroups, Is.Empty);
        Assert.That(Groups(player), Is.Empty);
        Assert.That(player.Forces.Armies.Single(a => a.Name == "Army of " + group).Groups.Single().Name, Is.EqualTo("Own group"));
        player.Refused(player.Raise(group));
        player.Refused(new DeleteGroundFormationCommand(player.Id, group));

        player.Refused(new DeleteGroundDesignCommand(player.Id, "rifle-soldier"));
        player.Refused(new DeleteGroundKitDesignCommand(player.Id, "rifle"));
        player.Refused(new DeleteGroundFormationCommand(player.Id, "rifle-section"));
    }

    [Test]
    public void HideStock_LeavesOnlyOnesOwn()
    {
        using var player = Start(WarpTech);
        var (rifle, trooper, group) = Make(player);
        var forces = player.Forces;
        string[] Listed() => forces.Designs.Where(GroundDesignUi.Shown).Select(d => d.Id)
            .Concat(forces.Components.Where(c => !c.ComesWithGun && GroundDesignUi.Shown(c)).Select(c => c.Id))
            .Concat(forces.GroupDesigns.Where(GroundDesignUi.Shown).Select(g => g.Id)).ToArray();
        Assert.That(Listed(), Is.SupersetOf(new[] { rifle, trooper, group, "rifle", "rifle-soldier", "rifle-section" }));
        GroundDesignUi.HideStock = true;
        Assert.That(Listed(), Is.EquivalentTo(new[] { rifle, trooper, trooper, group }), "the trooper, and the group that was saved with him");
        Assert.That(forces.Formations.Where(f => GroundDesignUi.Shown(f, forces)), Is.Empty);
    }

    /// <summary>With the mouse: nothing is picked at first, what is picked stays when the stock is hidden, and after it was raised nothing is picked again.</summary>
    [Test]
    public void TheRaiseForm_StartsWithNothing_AndHidesTheStock()
    {
        using var player = Start(WarpTech);
        using var screen = new HeadlessClient(player.Game, player.Id, height: 2400);
        FunctionBar.GetInstance().SetActive();
        var window = GroundForcesWindow.GetInstance();
        T Field<T>(string name) => (T)typeof(GroundForcesWindow).GetField(name, HeadlessClient.Any)!.GetValue(window)!;
        (string, int)[] Picked() => Field<Dictionary<string, int>>("_groups").Concat(Field<Dictionary<string, int>>("_formations")).Where(p => p.Value > 0).Select(p => (p.Key, p.Value)).ToArray();
        string[] Listed() => screen.Items.Keys.Where(k => k.StartsWith("raise-") && k != "raise-army").Select(k => k["raise-".Length..]).ToArray();
        int Armies() => player.Forces.Armies.Count;
        void Look()
        {
            GroundForcesSource.Refresh();
            window.Open(GroundForcesWindow.View.Raise);
            screen.Frame(4);
        }
        Look();
        Assert.That(Picked(), Is.Empty);
        Assert.That(Listed(), Does.Contain("rifle-section"));
        int before = Armies();
        screen.Click("raise-army");
        Assert.That(Armies(), Is.EqualTo(before), "there is nothing to raise");

        // Without anything of one's own the list is empty, but for what is picked.
        screen.Click("hide-stock-raise");
        Assert.That((GroundDesignUi.HideStock, Listed().Length), Is.EqualTo((true, 0)));
        screen.Click("hide-stock-raise");
        screen.Click("raise-rifle-section");
        screen.Click("raise-rifle-section");
        screen.Click("hide-stock-raise");
        Assert.That(Listed(), Is.EqualTo(new[] { "rifle-section" }));
        Assert.That(Picked(), Is.EqualTo(new[] { ("rifle-section", 2) }));

        var (_, trooper, group) = Make(player);
        Look();
        Assert.That(Listed(), Is.EquivalentTo(new[] { "rifle-section", trooper, group }));
        screen.Click("raise-" + group);
        screen.Click("raise-army");
        Assert.That(player.Forces.Armies.Last().Groups.Select(g => (g.Name, g.Count)), Is.EquivalentTo(new[] { (player.Forces.GroupDesigns.Single(g => g.Id == "rifle-section").Name, 2), ("Own group", 1) }));
        Look();
        Assert.That((Picked().Length, GroundDesignUi.HideStock), Is.EqualTo((0, true)));
        Assert.That(Listed(), Is.EquivalentTo(new[] { trooper, group }));
        window.SetActive(false);
    }

    /// <summary>The question names what goes on, the profile, and the saved designs that a new game cannot make without it.</summary>
    [Test]
    public void TheDeleteQuestion_SaysThatItLeavesTheProfile()
    {
        using var player = Start(WarpTech);
        var (rifle, trooper, group) = Make(player);
        string Question(GroundDesignKind kind, string id, bool library = true) => GroundDesignUi.DeleteQuestion(kind, id, "It", player.Forces,
            new ComponentDesignsSnapshot { ActiveProfileName = "Lists", ProfileLibraryEnabled = library });
        foreach (var (kind, id) in new[] { (GroundDesignKind.Part, rifle), (GroundDesignKind.Unit, trooper), (GroundDesignKind.Group, group) })
            Assert.That(Question(kind, id), Does.Contain("removed from the saved profile Lists").And.Contain("will not come back in new games"));
        Assert.That(Question(GroundDesignKind.Part, rifle), Does.EndWith("Own trooper."));
        Assert.That(Question(GroundDesignKind.Unit, trooper), Does.EndWith("Own group."));
        Assert.That(Question(GroundDesignKind.Group, group), Does.Not.Contain("made with it"));
        Assert.That(Question(GroundDesignKind.Part, rifle, false), Does.Contain("switched off").And.Contain("comes back in new games"));
    }

    /// <summary>A part whose tech can be researched now is shown with its name and put on a unit, which is not raised before; one whose tech is further off is not shown.</summary>
    [Test]
    public void APart_IsShownAndDesignedWith_OneStepBeforeItsResearch()
    {
        using var player = Start(EarlyTech);
        GroundComponentView Part(string id) => player.Forces.Components.Single(c => c.Id == id);
        GroundDesignView Design(string id) => player.Forces.Designs.Single(d => d.Id == id);
        const string Needs = "Calibre over 20 mm: Requires Heavy Ordnance";

        // Industry Basics comes first, so Heavy Ordnance is not on the list of techs.
        Assert.That(player.Knows.IsResearchable("tech-heavy-ordnance"), Is.False);
        Assert.That((Part("autocannon-30mm").Locked, Part("autocannon-30mm").OutOfSight), Is.EqualTo((Needs, true)));
        Assert.That((Part("rifle").Locked, Part("rifle").OutOfSight, GroundDesignUi.Shown(Part("rifle"))), Is.EqualTo(("", false, true)));
        Assert.That((GroundDesignUi.Shown(Part("autocannon-30mm")), GroundDesignUi.Shown(Design("troop-carrier"))), Is.EqualTo((false, false)));
        Assert.That(player.Forces.GroupDesigns.Single(g => g.Id == "troop-carrier-squad").OutOfSight, Is.True);
        var truck = new GroundDesignSpec("Gun truck", "", player.Game.StartingGameData.GroundDesigns["supply-truck"].Components.Append("autocannon-30mm").ToList(), 1) { CustomHull = new GroundCustomHullSpec { Material = "steel" } };
        Assert.That(player.Preview(truck).Problem, Does.Contain(Needs));
        Assert.That(player.Refused(new SaveGroundDesignCommand(player.Id, truck)), Does.Contain(Needs));
        var cannon = new GroundKitSpec("Own cannon", "chemical-slugthrower", new Dictionary<string, double> { ["CalibreMm"] = 30 });
        Assert.That(player.Refused(new SaveGroundKitCommand(player.Id, cannon)), Does.Contain(Needs));

        // Now it can be researched.
        player.Knows.IncrementTechLevel("tech-industry-basics");
        Assert.That(player.Knows.IsResearchable("tech-heavy-ordnance"), Is.True);
        Assert.That((Part("autocannon-30mm").Locked, Part("autocannon-30mm").OutOfSight, GroundDesignUi.Shown(Part("autocannon-30mm"))), Is.EqualTo((Needs, false, true)));
        Assert.That((player.Preview(truck).Problem, player.Preview(truck).NeedsResearch.Contains(Needs)), Is.EqualTo(("", true)));
        string saved = player.Done(new SaveGroundDesignCommand(player.Id, truck));
        player.Done(new SaveGroundKitCommand(player.Id, cannon));
        Assert.That(Design(saved).Locked, Does.Contain(Needs));
        string refused = player.Refused(player.Raise(saved));
        Assert.That(refused, Does.Contain(Part("autocannon-30mm").Name).And.Contain(Needs), "which part, and which research");
        Assert.That(Part("tank-gun-75mm").Locked, Is.EqualTo("Calibre over 57 mm: Requires Heavy Ordnance (level 2)"));

        player.Knows.IncrementTechLevel("tech-heavy-ordnance");
        Assert.That((Part("autocannon-30mm").Locked, Design(saved).Locked), Is.EqualTo(("", "")));
        player.Done(player.Raise(saved));
    }

    /// <summary>With the mouse, in the unit designer and the part designer: mark obsolete, bring back, think again, and delete.</summary>
    [Test]
    public void TheDesigners_HaveButtonsToMarkObsoleteAndToDelete()
    {
        string profile = NewProfile();
        using var player = NewGameWith(profile);
        var (rifle, trooper, _) = Make(player);
        var data = player.Game.StartingGameData;
        using var screen = new HeadlessClient(player.Game, player.Id);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        var panel = DesignPanel.GetInstance();
        try
        {
            void Buttons(Func<bool> obsolete, Func<bool> deleted)
            {
                screen.Frame(3);
                screen.Click("mark-obsolete");
                Assert.That(obsolete(), Is.True);
                screen.Click("mark-obsolete");
                Assert.That(obsolete(), Is.False);
                screen.Click("delete-design");
                Assert.That(deleted(), Is.False, "asked first");
                screen.Click("delete-keep");
                Assert.That((deleted(), screen.Items.ContainsKey("delete-yes")), Is.EqualTo((false, false)));
                screen.Click("delete-design");
                screen.Click("delete-yes");
                Assert.That(deleted(), Is.True);
            }
            panel.OpenDesigner(DesignTabs.GroundUnit, trooper);
            Buttons(() => data.GroundDesigns[trooper].Obsolete, () => data.GroundDesigns[trooper].Deleted);
            panel.OpenDesigner(DesignTabs.GroundKit, rifle);
            Buttons(() => data.GroundComponents[rifle].Obsolete, () => data.GroundComponents[rifle].Deleted);
            Assert.That((Disk(profile).GroundDesigns.Count, Disk(profile).GroundKitDesigns.Count), Is.EqualTo((0, 0)));

            // A stock one is on the table: neither button does anything.
            panel.OpenDesigner(DesignTabs.GroundUnit, "rifle-soldier");
            screen.Frame(3);
            screen.Click("mark-obsolete");
            screen.Click("delete-design");
            Assert.That((data.GroundDesigns["rifle-soldier"].Obsolete, screen.Items.ContainsKey("delete-yes")), Is.EqualTo((false, false)));
            screen.Click("hide-stock-units");
            Assert.That(GroundDesignUi.HideStock, Is.True);

            // And the overview, which has the same switch.
            panel.CloseDesigner();
            foreach (int kind in new[] { 3, 4 })
            {
                panel.SetKindForTest(kind);
                screen.Frame(3);
                Assert.That(screen.Items, Does.ContainKey("overview-hide-stock"));
            }
            screen.Click("overview-hide-stock");
            Assert.That(GroundDesignUi.HideStock, Is.False);
        }
        finally
        {
            panel.CloseDesigner();
            panel.SetActive(false);
        }
    }

    /// <summary>The unit designer on the screen, with what is on its table.</summary>
    sealed class Table : IDisposable
    {
        public readonly HeadlessClient Screen;
        static GroundUnitDesigner Designer => GroundUnitDesignWindow.GetInstance().DesignerForTest;

        public Table(Player player, string design)
        {
            Screen = new HeadlessClient(player.Game, player.Id);
            FunctionBar.GetInstance().SetActive();
            Open(design);
        }

        T Field<T>(string name) => (T)typeof(GroundUnitDesigner).GetField(name, HeadlessClient.Any)!.GetValue(Designer)!;
        public List<string> Parts => Field<List<string>>("_parts");
        public GroundDesignStats Stats => Field<GroundDesignStats>("_stats");
        public string[] Listed => Screen.Items.Keys.Where(k => k.StartsWith("part-") && k != "part-search").Select(k => k["part-".Length..]).ToArray();

        public void Open(string design)
        {
            GroundForcesSource.Refresh();
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
            Screen.Frame(3);
        }

        public void New(string kind)
        {
            GroundForcesSource.Refresh();
            Screen.Frame(3);
            Screen.Click("create-new");
            Screen.Click("new-" + kind);
        }

        public void Category(string title)
        {
            Screen.Click("category");
            Screen.Click("category-" + title);
        }

        public void Add(string category, string part)
        {
            Category(category);
            Screen.Click("add-" + part);
        }

        public void Dispose()
        {
            DesignPanel.GetInstance().CloseDesigner();
            DesignPanel.GetInstance().SetActive(false);
            Screen.Dispose();
        }
    }

    [Test]
    public void TheOnlyPartOfAKindThatAClassNeeds_IsAddedByItself_AlsoBeforeItsResearch()
    {
        using var player = Start(EarlyTech);
        // Now the exoskeleton can be researched, and nothing else of power armour is in sight.
        player.Knows.IncrementTechLevel("tech-industry-basics");
        using var table = new Table(player, "rifle-soldier");
        table.New("Power Armour");
        Assert.That(table.Parts, Is.EquivalentTo(new[] { "exoskeleton-frame", "suit-battery", "light-servos" }));
        Assert.That(table.Stats.NeedsResearch, Does.Contain("Requires Powered Exoskeletons"));
        // The gun of a vehicle needs a mount, of which there is one.
        table.Add("Weapons", "coaxial-machine-gun");
        Assert.That(table.Parts, Does.Contain("light-weapon-mount"));
        Assert.That((table.Stats.Problem, table.Stats.NeedsResearch != ""), Is.EqualTo(("", true)), "it can be saved, and waits for research");
        // What is taken off stays off, until it is needed anew.
        table.Screen.Click("remove-light-weapon-mount");
        table.Screen.Click("remove-exoskeleton-frame");
        Assert.That(table.Parts, Does.Not.Contain("light-weapon-mount").And.Not.Contain("exoskeleton-frame"));
        table.Screen.Click("remove-coaxial-machine-gun");
        table.Add("Weapons", "coaxial-machine-gun");
        Assert.That(table.Parts, Does.Contain("light-weapon-mount").And.Not.Contain("exoskeleton-frame"));

        // With power armour in sight there are two of each, and the player chooses.
        player.Knows.IncrementTechLevel("tech-powered-exoskeleton");
        table.New("Power Armour");
        Assert.That(table.Parts, Is.Empty);
        // The class changes, and there is only one kind of crew. Two or more weapons: none is added.
        table.New("Vehicle");
        Assert.That(table.Parts, Is.EqualTo(new[] { "crewman" }));
        table.New("Soldier");
        Assert.That(table.Parts, Is.Empty);
        // A design that is opened stays as it was saved.
        table.Open("supply-truck");
        Assert.That(table.Parts, Is.EquivalentTo(player.Game.StartingGameData.GroundDesigns["supply-truck"].Components));
    }

    [Test]
    public void APartThatNeedsAnother_BringsItAlong_WhenThereIsOnlyOne()
    {
        using var player = Start(WarpTech);
        using var table = new Table(player, "rifle-soldier");
        table.New("Aircraft");
        Assert.That(table.Parts, Is.EqualTo(new[] { "crewman" }));
        table.Add("Lift", "main-rotor");
        Assert.That(table.Parts, Is.EquivalentTo(new[] { "crewman", "main-rotor", "turboshaft-engine" }));
        table.New("Vehicle");
        table.Add("Running Gear", "hover-skirt");
        Assert.That(table.Parts, Is.EquivalentTo(new[] { "crewman", "hover-skirt", "thrust-fans" }), "there are several engines for it");
    }

    [Test]
    public void WhatThereCanBeOnlyOneOf_HidesTheOthers_UntilItIsTakenOff()
    {
        using var player = Start(WarpTech);
        using var table = new Table(player, "rifle-soldier");
        table.Category("Weapons");
        Assert.That(table.Listed, Is.EqualTo(new[] { "rifle" }));
        table.Screen.Click("add-rifle");
        Assert.That(table.Parts, Does.Not.Contain("rifle"), "the button takes it off");
        Assert.That(table.Listed, Is.SupersetOf(new[] { "rifle", "light-machine-gun" }));
        table.Screen.Click("add-light-machine-gun");
        Assert.That(table.Listed, Is.EqualTo(new[] { "light-machine-gun" }));
        // Armour is worn in layers, so all of it stays.
        table.Category("Worn Armour");
        Assert.That(table.Listed, Is.SupersetOf(new[] { "helmet", "heavy-helmet", "chest-plates", "rifle-plates" }));

        // A main gun, and a machine gun beside it.
        table.Open("tank");
        table.Category("Guns");
        Assert.That(table.Listed, Is.EquivalentTo(new[] { "tank-gun-75mm", "coaxial-machine-gun" }));
        table.Screen.Click("remove-tank-gun-75mm");
        Assert.That(table.Listed, Is.SupersetOf(new[] { "tank-gun-75mm", "autocannon-30mm", "coaxial-machine-gun" }));

        // Each kind of part of power armour, and shells by where they are.
        table.Open("light-exoskeleton");
        foreach (string category in new[] { "Frame", "Power Pack", "Actuators" })
        {
            table.Category(category);
            Assert.That(table.Listed, Has.Length.EqualTo(1), category);
        }
        Assert.That(table.Parts, Does.Contain("exoskeleton-plates"));
        table.Category("Shell");
        Assert.That(table.Listed, Does.Contain("exoskeleton-plates").And.Contain("steel-limbs-shell").And.Not.Contain("steel-torso-shell").And.Not.Contain("steel-helmet-shell"));

        // An aircraft has several guns.
        table.Open("attack-jet");
        table.Category("Guns");
        Assert.That(table.Listed, Is.SupersetOf(new[] { "aircraft-cannon-30mm", "rocket-pod", "bomb-rack" }));
    }
}
