using System.IO;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    /// <summary>Pictures to look at of the cutaway in the unit designer, with what it takes off as lines. Run by name, with a folder for them in GROUND_CUTAWAY_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void PicturesOfTheCutaway()
    {
        string folder = System.Environment.GetEnvironmentVariable("GROUND_CUTAWAY_PICTURES") ?? Path.Combine(Path.GetTempPath(), "cutaway-wireframe-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            void Save(string design, string what, GroundDesignViewer.Look look, bool across = false)
            {
                (viewer.Looks, viewer.Across) = (look, across);
                screen.Frame(3);
                screen.Save(Path.Combine(folder, $"{design}-{what}.png"));
            }
            foreach (string design in new[] { "tank", "troop-carrier", "attack-jet", "rifle-soldier" })
            {
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
                screen.Frame(4);
                Save(design, "cutaway", GroundDesignViewer.Look.Cutaway);
                Save(design, "cutaway-across", GroundDesignViewer.Look.Cutaway, true);
            }
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "tank");
            screen.Frame(4);
            Save("tank", "see-through", GroundDesignViewer.Look.SeeThrough);
            Save("tank", "outside", GroundDesignViewer.Look.Outside);
            float lines = viewer.CutAwayAlpha;
            viewer.CutAwayAlpha = 0;
            Save("tank", "cutaway-before", GroundDesignViewer.Look.Cutaway);
            viewer.CutAwayAlpha = lines;
            viewer.Camera.SetView(90, 4);
            Save("tank", "cutaway-side", GroundDesignViewer.Look.Cutaway);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
