using System.Collections.Generic;
using System.IO;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    /// <summary>Pictures of the unit designer to look at: each kind of unit, its running gear, and weapons in the kit designer, at a laptop's size and a large screen's. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [TestCase(1360, 860), TestCase(1920, 1080), Explicit("Writes pictures to look at.")]
    public void PicturesOfTheUnitDesigner(int width, int height)
    {
        string folder = System.Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "ground-designer-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, width, height);
        var before = GroundUnitDesigner.Picture;
        GroundUnitDesigner.Picture = new GroundDesignViewer();
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            var panel = DesignPanel.GetInstance();
            foreach (var (name, design, part) in new[] { ("vehicle", "tank", "tank-engine"), ("aircraft", "attack-jet", "jet-engine"), ("soldier", "rifle-soldier", "rifle") })
            {
                void Save(string what) => screen.Save(Path.Combine(folder, $"{name}-{what}-{width}.png"));
                panel.OpenDesigner(DesignTabs.GroundUnit, design);
                screen.Frame(4);
                Save("design");
                screen.Click("row-" + part);
                Save("inspect");
                foreach (string tab in new[] { "Stats", "Test Fire", "Check" })
                {
                    screen.Click("tab-" + tab);
                    Save(tab.Replace(" ", "").ToLowerInvariant());
                }
                screen.Click("tab-Design");
                screen.Click("tab-Parts");
            }
            // Tracks and wheels, with their settings beside them.
            foreach (var (design, part) in new[] { ("tank", "tank-track"), ("troop-carrier", "light-track"), ("supply-truck", "truck-axle") })
            {
                panel.OpenDesigner(DesignTabs.GroundUnit, design);
                screen.Frame(4);
                screen.Click("row-" + part);
                screen.Save(Path.Combine(folder, $"{design}-gear-{width}.png"));
                screen.Click("tab-Design");
                screen.Click("tab-Parts");
            }
            foreach (string kit in new[] { "surface-to-air-launcher", "bomb-rack", "guided-missile-launcher", "anti-air-gun-30mm", "rocket-pod", "jet-engine" })
            {
                panel.OpenDesigner(DesignTabs.GroundKit, kit);
                screen.Frame(4);
                screen.Save(Path.Combine(folder, $"kit-{kit}-{width}.png"));
            }
            panel.OpenDesigner(DesignTabs.GroundUnit, "tank");
            screen.Frame(4);
            screen.Click("create-new");
            screen.Save(Path.Combine(folder, $"new-{width}.png"));
            screen.Click("new-Vehicle");
            screen.Save(Path.Combine(folder, $"new-vehicle-{width}.png"));
            TestContext.Out.WriteLine(folder);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
