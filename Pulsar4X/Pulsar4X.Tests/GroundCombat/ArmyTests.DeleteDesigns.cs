using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Unit designs, ground kit and component designs that a player deletes.</summary>
public partial class ArmyTests
{
    static GroundKitSpec Longshot(World world)
    {
        var template = world.Game.StartingGameData.GroundKitTemplates["chemical-slugthrower"];
        return new GroundKitSpec("Longshot", template.UniqueID, new Dictionary<string, double>(template.Presets.Single(p => p.Name == "Infantry rifle").Values));
    }

    static GroundDesignSpec Marksmen(string rifle) => new("Marksmen", "species-human", new[] { "helmet", "uniform", rifle }, 6);

    [Test]
    public void DeletedUnitsAndKit_LeaveTheLists_AndWhatHasThemGoesOn_AlsoAfterALoad()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        int red = world.Colony("Red home").FactionOwnerID, home = world.Colony("Red home").Id, target = world.Colony("Blue home").Id;
        string kit, unit, group, formation;
        int army, ship;
        var (made, session) = Client(world, "Red home");
        using (made)
        {
            string Saved(GameCommand command)
            {
                var result = made.SubmitCommand(session, command);
                Assert.That(result.Accepted, Is.True, result.RejectionReason);
                return result.CommandId!;
            }
            string Refused(GameCommand command, PlayerSession? by = null)
            {
                var result = made.SubmitCommand(by ?? session, command);
                Assert.That(result.Accepted, Is.False, command.ToString());
                return result.RejectionReason!;
            }

            kit = Saved(new SaveGroundKitCommand(red, Longshot(world)));
            unit = Saved(new SaveGroundDesignCommand(red, Marksmen(kit)));
            group = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Mixed", new Dictionary<string, int> { [unit] = 2, ["rifle-soldier"] = 2 })));
            formation = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Company", new Dictionary<string, int> { [unit] = 1, [group] = 1 }, _none)));
            army = int.Parse(Saved(new RaiseArmyCommand(home, "Sharp", new Dictionary<string, int> { [unit] = 6, ["tank-squad"] = 2 }, GroundPosture.Attack) { Formations = new Dictionary<string, int> { [formation] = 1 } }));
            var carrier = world.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == red);
            ship = carrier.Id;
            ShipBoarding.Embark(carrier, new Dictionary<string, int> { [unit] = 2 });

            // Only one's own, and only what is a design: not that of the game data, of others, or a weapon's rounds.
            int blueId = world.Colony("Blue home").FactionOwnerID;
            var blue = made.Connect(new ConnectRequest { PlayerName = "Other", FactionId = blueId }).Session!;
            string load = made.GetGroundForces(session).Components.First(c => c.Yours && c.ComesWithGun).Id;
            foreach (string id in new[] { "rifle-soldier", "none", kit })
                Refused(new DeleteGroundDesignCommand(red, id));
            foreach (string id in new[] { "rifle", "none", unit, load })
                Refused(new DeleteGroundKitDesignCommand(red, id));
            foreach (int faction in new[] { red, blueId })
            {
                Refused(new DeleteGroundDesignCommand(faction, unit), blue);
                Refused(new DeleteGroundKitDesignCommand(faction, kit), blue);
            }
            Assert.That(made.GetGroundForces(session).Designs, Has.None.Matches<GroundDesignView>(d => d.Deleted));

            Saved(new DeleteGroundKitDesignCommand(red, kit));
            Assert.That(world.Game.StartingGameData.GroundDesigns[unit].Deleted, Is.False, "a unit with it stays");
            Saved(new DeleteGroundDesignCommand(red, unit));
            Refused(new DeleteGroundKitDesignCommand(red, kit));
            Refused(new DeleteGroundDesignCommand(red, unit));
        }

        world.Raise("Blue home", "Blue army", ArmyPosture.Attack);
        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            var (server, player) = Client(w, "Red home");
            using var its = server;
            string Saved(GameCommand command)
            {
                var result = server.SubmitCommand(player, command);
                Assert.That(result.Accepted, Is.True, result.RejectionReason);
                return result.CommandId!;
            }
            string Refused(GameCommand command) => server.SubmitCommand(player, command).RejectionReason ?? "";

            var forces = server.GetGroundForces(player);
            Assert.That(forces.Designs.Where(d => d.Deleted).Select(d => d.Id), Is.EqualTo(new[] { unit }));
            Assert.That(forces.GroupDesigns.Where(g => g.Deleted).Select(g => g.Id), Is.EqualTo(new[] { unit }), "with the group that was saved with it, and not the player's own");
            Assert.That(forces.Components.Where(c => c.Deleted).Select(c => c.Id).ToList(), Is.EquivalentTo(forces.Components.Where(c => c.Id.StartsWith(kit)).Select(c => c.Id)).And.Count.GreaterThan(1), "with its ammunition");

            // What there is of it is as it was.
            Assert.That(forces.Armies.Single(a => a.Id == army).Groups.ToDictionary(g => g.Name, g => g.Count), Is.EquivalentTo(new Dictionary<string, int> { ["Marksmen"] = 7, ["Mixed"] = 1, ["tank squad"] = 2 }));
            Assert.That(forces.TroopShips.Single(s => s.ShipId == ship).Groups.Single().Name, Is.EqualTo("Marksmen"));
            Assert.That(forces.Formations.Single(f => f.Id == formation).AllGroups, Is.EquivalentTo(new Dictionary<string, long> { [unit] = 1, [group] = 1 }));

            // Nothing new gets it, and what has it may be changed and raised.
            Assert.That(Refused(new SaveGroundDesignCommand(red, Marksmen(kit) with { Name = "More" })), Does.Contain("Longshot was deleted"));
            Assert.That(Refused(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "New", new Dictionary<string, int> { [unit] = 1 }))), Does.Contain("Marksmen was deleted"));
            Assert.That(Refused(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "New", new Dictionary<string, int> { [unit] = 1 }, _none))), Does.Contain("Marksmen was deleted"));
            Assert.That(Refused(new SaveGroundGroupCommand(red, new GroundGroupSpec(unit, "Back", new Dictionary<string, int> { ["rifle-soldier"] = 1 }))), Does.Contain("of your own"));
            Assert.That(Refused(new RaiseArmyCommand(home, "More", new Dictionary<string, int> { [unit] = 1 }, GroundPosture.Defend)), Does.Contain("Marksmen was deleted"));
            Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec(group, "Mixed", new Dictionary<string, int> { [unit] = 1, ["rifle-soldier"] = 3 })));
            Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec(formation, "Company", new Dictionary<string, int> { [unit] = 2, [group] = 1 }, _none)));
            Saved(new RaiseArmyCommand(home, "Second", _none, GroundPosture.Defend) { Formations = new Dictionary<string, int> { [formation] = 1 } });

            // Their names are free again, and their ids are not.
            string again = Saved(new SaveGroundKitCommand(red, Longshot(w)));
            string marksmen = Saved(new SaveGroundDesignCommand(red, Marksmen(again)));
            Assert.That((again == kit, marksmen == unit), Is.EqualTo((false, false)));

            // And the army fights with what was deleted.
            Saved(new MarchArmyCommand(army, target));
            w.Run(TimeSpan.FromHours(72));
            var reports = w.Battles.Single().Reports;
            Assert.That(reports.SelectMany(r => r.Events).OfType<GroupFired>(), Has.Some.Matches<GroupFired>(f => f.RoundId.StartsWith(kit + "-")));
            Assert.That(server.GetGroundForces(player).Battles, Has.Count.EqualTo(1));
        }
    }

    /// <summary>With the mouse: the cross on a tile, second thoughts, and the cross again.</summary>
    [Test]
    public void TheDesignScreen_DeletesAUnit_KitAndAPart_AndOpensNoDesigner()
    {
        var world = new World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        FunctionBar.GetInstance().SetActive();
        string Saved(GameCommand command) => screen.Client.SubmitCommandAsync(command).Result.CommandId!;
        string kit = Saved(new SaveGroundKitCommand(red, Longshot(world))), unit = Saved(new SaveGroundDesignCommand(red, Marksmen(kit)));
        GroundForcesSource.Refresh();

        var panel = DesignPanel.GetInstance();
        panel.SetActive(true);
        var panelWidth = typeof(DockLayout).GetField("_panelWidth", BindingFlags.Static | BindingFlags.NonPublic)!;
        object widthBefore = panelWidth.GetValue(null)!;
        panelWidth.SetValue(null, 420f);
        string? Asked() => (string?)typeof(DesignPanel).GetField("_confirmDelete", HeadlessClient.Any)!.GetValue(panel);
        try
        {
            // One tile below the other: where the first begins, and where its right edge is.
            panel.SetKindForTest(3);
            screen.Frame(3);
            // Under the switches, whose rows change what is listed.
            float y = 280;
            for (; y < 500 && !panel.DesignerShown; y += 20)
                screen.Click(300, y);
            Assert.That(panel.DesignerShown, Is.True, "a click on the tile opens it");
            panel.CloseDesigner();
            screen.Frame(3);
            y -= 10;
            float x = 700;
            for (; x > 300 && Asked() == null; x -= 6)
                screen.Click(x, y);
            Assert.That((Asked(), panel.DesignerShown), Is.EqualTo((unit, false)));
            x += 6;

            float answerX = x;
            void Answer(bool yes)
            {
                screen.Click(answerX - (yes ? 20 : 113), y + 45);
                Assert.That((Asked(), panel.DesignerShown), Is.EqualTo(((string?)null, false)));
            }
            Answer(false);
            Assert.That(world.Game.StartingGameData.GroundDesigns[unit].Deleted, Is.False);
            screen.Click(x, y);
            Assert.That(Asked(), Is.EqualTo(unit));
            Answer(true);
            Assert.That(world.Game.StartingGameData.GroundDesigns[unit].Deleted, Is.True);

            panel.SetKindForTest(4);
            screen.Frame(3);
            // The stock kit is listed beside one's own, so this list has a scrollbar, and its tiles end further left.
            float kitX = x;
            for (; kitX > 300 && Asked() == null; kitX -= 6)
                screen.Click(kitX, y);
            Assert.That(Asked(), Is.EqualTo(kit));
            answerX = kitX + 6;
            Answer(true);
            Assert.That(world.Game.StartingGameData.GroundComponents[kit].Deleted, Is.True);

            // Ship kit has rows of chips above its tiles, so its first tile is further down, and a scrollbar, so its right edge is further left.
            panel.SetKindForTest(1);
            screen.Frame(3);
            float edge = x;
            for (; y < 800 && Asked() == null; y += 8)
                for (x = edge; x >= edge - 24 && Asked() == null; x -= 6)
                    screen.Click(x, y);
            string? part = Asked();
            Assert.That(part, Is.Not.Null);
            Assert.That(screen.Client.Galaxy.ComponentDesigns!.Designs.Select(d => d.Id), Does.Contain(part));
            (x, y) = (x + 6, y - 8);
            Answer(true);
            screen.Client.Update();
            Assert.That(screen.Client.Galaxy.ComponentDesigns!.Designs.Select(d => d.Id), Does.Not.Contain(part));
            Assert.That(world.Faction("Red home").Blob<Pulsar4X.Factions.FactionInfoDB>().ComponentDesigns[part!].IsDeleted, Is.True);

            // The other windows with lists of ground things draw without them.
            foreach (var view in new[] { GroundForcesWindow.View.Formations, GroundForcesWindow.View.Raise })
            {
                GroundForcesWindow.GetInstance().Open(view);
                screen.Frame(3);
            }
            panel.OpenDesigner(DesignTabs.GroundUnit, null);
            screen.Frame(3);
            panel.OpenDesigner(DesignTabs.GroundKit, null);
            screen.Frame(3);
        }
        finally
        {
            panelWidth.SetValue(null, widthBefore);
            panel.CloseDesigner();
            panel.SetActive(false);
        }
    }
}
