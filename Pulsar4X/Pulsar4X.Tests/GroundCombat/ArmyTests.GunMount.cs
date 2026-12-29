using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The gun mount in the unit designer.</summary>
public partial class ArmyTests
{
    [Test]
    public void TheGunMount_IsSetAndMovedAsAWhole_AndSavedWithTheDesign()
    {
        var world = new World(_start);
        // Tall enough for all the settings of a mount.
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1600, 1800);
        var units = OpenUnitDesigner(screen, "tank");
        var hull = Field<GroundHullEditor>(units, "_hull");
        GroundPartPlace At(string slot) => hull.Made!.Parts.Single(p => p.SlotId == slot).Place;
        string Job(string slot) => hull.Made!.Parts.Single(p => p.SlotId == slot).Job;

        screen.Click("row-gun-mount");
        Assert.That((hull.MountPicked, hull.Picked, hull.Handle!.SlotId, hull.Mount!.Casemate), Is.EqualTo((true, (GroundPlacedPartView?)null, "tank-gun-75mm.1", false)));
        // Who is on it, and what they do.
        screen.Click("mount-crewman.1");
        screen.Click("mount-crewman.4");
        Assert.That(hull.Mount.SlotIds.Where(s => s.StartsWith("crewman")), Is.EqualTo(new[] { "crewman.1", "crewman.2", "crewman.3" }));
        Assert.That((Job("crewman.4"), Job("crewman.1")), Is.EqualTo(("Driver", "Gunner")));

        // All that is on it goes with it, and the rest stays.
        var (gun, gunner, driver) = (At("tank-gun-75mm.1"), At("crewman.1"), At("crewman.4"));
        hull.MoveTo(gun with { XM = gun.XM - 0.2, ZM = gun.ZM + 0.1 });
        screen.Frame(3);
        Assert.That(At("tank-gun-75mm.1"), Is.EqualTo(gun with { XM = Math.Round(gun.XM - 0.2, 3), ZM = Math.Round(gun.ZM + 0.1, 3) }));
        Assert.That(At("crewman.1"), Is.EqualTo(gunner with { XM = Math.Round(gunner.XM - 0.2, 3), ZM = Math.Round(gunner.ZM + 0.1, 3) }));
        Assert.That((At("crewman.4"), Field<GroundDesignStats>(units, "_stats").Problem), Is.EqualTo((driver, "")));
        screen.Click("place-auto");
        Assert.That((At("tank-gun-75mm.1"), hull.Spec.Places.Count), Is.EqualTo((gun, 0)));

        // One of the crew is taken out: the others keep their places on the mount and off it.
        hull.Pick("crewman.2");
        screen.Frame(2);
        screen.Click("inspect-remove");
        Assert.That(hull.Mount.SlotIds.Where(s => s.StartsWith("crewman")), Is.EqualTo(new[] { "crewman.1", "crewman.2" }));
        Assert.That(Job("crewman.3"), Is.EqualTo("Driver"));

        units.InspectPart(GroundHullEditor.MountId);
        screen.Frame(2);
        screen.Click("mount-Casemate");
        Assert.That((hull.Mount.ArcDeg, hull.Mount.Casemate), Is.EqualTo((30.0, true)));
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Assault gun");
        screen.Frame(2);
        screen.Click("save-bar");
        var saved = world.Game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Assault gun");
        Assert.That(saved.CustomHull!.Hull.Hull!.Blocks.Select(b => b.Name), Has.None.EqualTo("turret"));
        var loaded = new World(Save(world.Game)).Game.StartingGameData.GroundDesigns[saved.UniqueID];
        Assert.That(GroundCustomHullSpec.Same(loaded.CustomHull!.Asked, saved.CustomHull.Asked), Is.True);
        Assert.That(loaded.CustomHull!.Asked!.Mounts!.Single(), Is.EqualTo(new GroundGunMount { ArcDeg = 30, Crew = new[] { new GroundMountCrew("crewman", 1), new GroundMountCrew("crewman", 2) } }));
        CloseUnitDesigner(screen);
    }

    /// <summary>Pictures of a turret, a limited one and a casemate, in the designer. Run by name, with a folder for them in GUN_MOUNT_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void PicturesOfGunMounts()
    {
        string folder = Environment.GetEnvironmentVariable("GUN_MOUNT_PICTURES") ?? Path.Combine(Path.GetTempPath(), "gun-mount-pictures");
        Directory.CreateDirectory(folder);
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1600, 900);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            foreach (string design in new[] { "tank", "troop-carrier" })
            {
                var units = OpenUnitDesigner(screen, design);
                foreach (var (name, chip) in new[] { ("turret", "Turret"), ("limited", "Limited turret"), ("casemate", "Casemate") })
                {
                    units.InspectPart(GroundHullEditor.MountId);
                    typeof(GroundUnitDesigner).GetField("_showInspect", HeadlessClient.Any)!.SetValue(units, true);
                    screen.Frame(3);
                    screen.Click("mount-" + chip);
                    foreach (var look in new[] { GroundDesignViewer.Look.Outside, GroundDesignViewer.Look.Cutaway })
                    {
                        viewer.Looks = look;
                        screen.Frame(3);
                        screen.Save(Path.Combine(folder, $"{design}-{name}-{look.ToString().ToLowerInvariant()}.png"));
                    }
                }
                CloseUnitDesigner(screen);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
