using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>A weapon or engine looks the same in the kit designer and in the unit designer.</summary>
public partial class ArmyTests
{
    static readonly (string Name, GroundKitSpec Spec)[] _ownKit =
    {
        ("cannon", new("Long 120", "chemical-slugthrower", new Dictionary<string, double> { ["CalibreMm"] = 120, ["BarrelCalibres"] = 44, ["ChargeRatio"] = 0.45, ["Loading"] = 0, ["RoundsPerMinute"] = 0.6, ["Ball"] = 0, ["Sabot"] = 1 })),
        ("missiles", new("Four tubes", "guided-missile", new Dictionary<string, double> { ["DiameterMm"] = 150, ["RangeM"] = 4500, ["PerMinute"] = 0.8, ["OnVehicle"] = 1, ["Tubes"] = 4, ["InPack"] = 4 })),
        ("turbine", new("Fast turbine", "gas-turbine", new Dictionary<string, double> { ["PowerKw"] = 700, ["ExchangerPercent"] = 50, ["FuelKg"] = 900 })),
    };

    static string OwnKit(HeadlessClient screen, GroundKitSpec spec)
    {
        var made = screen.Client.SubmitCommandAsync(new SaveGroundKitCommand(screen.Client.Session.FactionId, spec)).Result;
        Assert.That(made.Accepted, Is.True, spec.Name);
        GroundForcesSource.Refresh();
        return screen.Client.GetGroundForces().Components.Single(c => c.Name == spec.Name).Id;
    }

    /// <summary>Puts parts on the table of the unit designer, for a hull to be wrapped round them.</summary>
    static void OnTheTable(HeadlessClient screen, params string[] parts)
    {
        // With tracks of six road wheels.
        parts = parts.Concat(Enumerable.Repeat("tank-track", 6)).ToArray();
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "tank");
        screen.Frame(3);
        var designer = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        typeof(GroundUnitDesigner).GetField("_parts", HeadlessClient.Any)!.SetValue(designer, parts.ToList());
        screen.Frame(3);
    }

    /// <summary>What the kit designer shows, picked from its list, is in the unit designer triangle for triangle, moved to where the part is and not scaled.</summary>
    static void SameInBoth(HeadlessClient screen, GroundDesignViewer viewer, string slot, string component)
    {
        var drawn = viewer.FiguresForTest[slot];
        var module = viewer.Shown!.Model.Modules.Single(m => m.SlotId == slot);
        var middle = (module.Min + module.Max) * 0.5;
        var at = new Vector3((float)middle.X, (float)middle.Y, (float)middle.Z);
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundKit, component);
        screen.Frame(3);
        var forces = screen.Client.GetGroundForces();
        // The kit designer has no engines: they are as their own values and size say.
        var shape = forces.Components.Single(c => c.Id == component) is { Kind: GroundPartKind.Engine } engine ? GroundPartShape.Of(forces.Fittings.Single(t => t.Id == engine.Template), engine.TemplateValues, engine.SizeM)
            : GroundKitDesignWindow.GetInstance().ShapeForTest;
        Assert.That(shape, Is.Not.Null, component);
        var model = GroundModel3D.MakePart(shape!);
        Assert.That(drawn, Has.Count.EqualTo(model.Faces.Count), component);
        for (int i = 0; i < drawn.Count; i++)
            Assert.That(Vector3.Distance(drawn[i].A - at, model.Faces[i].A) + Vector3.Distance(drawn[i].B - at, model.Faces[i].B) + Vector3.Distance(drawn[i].C - at, model.Faces[i].C), Is.LessThan(1e-4f), $"{component}, face {i}");
    }

    [Test]
    public void AWeaponOrEngine_LooksTheSame_InTheKitDesignerAndOnTheUnit()
    {
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            foreach (var (design, parts) in new[]
            {
                ("tank", new[] { "tank-gun-75mm", "coaxial-machine-gun", "tank-engine" }), ("self-propelled-howitzer", new[] { "howitzer-105mm" }), ("troop-carrier", new[] { "autocannon-30mm", "carrier-engine" }),
                ("anti-air-vehicle", new[] { "surface-to-air-launcher" }), ("attack-jet", new[] { "aircraft-cannon-30mm", "bomb-rack", "air-to-ground-missile-rack", "jet-engine" }),
            })
                foreach (string part in parts)
                {
                    DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
                    screen.Frame(3);
                    SameInBoth(screen, viewer, part + ".1", part);
                }

            // One's own, by the shape that it was given.
            string cannon = OwnKit(screen, _ownKit[0].Spec), missiles = OwnKit(screen, _ownKit[1].Spec), turbine = OwnKit(screen, _ownKit[2].Spec);
            foreach (string part in new[] { cannon, missiles, turbine })
            {
                OnTheTable(screen, part == missiles ? missiles : cannon, "crewman", "crewman", turbine);
                SameInBoth(screen, viewer, part + ".1", part);
            }

            // A rifle is in the soldier's hands, and still the same one.
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "rifle-soldier");
            screen.Frame(3);
            var held = viewer.FiguresForTest["gear.weapon"];
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundKit, "rifle");
            screen.Frame(3);
            var rifle = GroundModel3D.MakePart(GroundKitDesignWindow.GetInstance().ShapeForTest!);
            Assert.That(held, Has.Count.EqualTo(rifle.Faces.Count));
            for (int i = 0; i < held.Count; i++)
                Assert.That(Vector3.Distance(held[i].A, held[i].B), Is.EqualTo(Vector3.Distance(rifle.Faces[i].A, rifle.Faces[i].B)).Within(1e-4f));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }

    /// <summary>The same parts in both designers, to look at. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void PicturesOfTheSameParts_InBothDesigners()
    {
        string folder = System.Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "shared-part-visuals-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1600, 900);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            void Save(string name) => screen.Save(Path.Combine(folder, name + ".png"));
            void Unit(string name)
            {
                foreach (var look in new[] { GroundDesignViewer.Look.Outside, GroundDesignViewer.Look.Cutaway, GroundDesignViewer.Look.SeeThrough })
                {
                    viewer.Looks = look;
                    screen.Frame(3);
                    Save($"unit-{name}-{look.ToString().ToLowerInvariant()}");
                }
                viewer.Looks = GroundDesignViewer.Look.Cutaway;
            }
            void Kit(string id, string name)
            {
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundKit, id);
                screen.Frame(4);
                Save("kit-" + name);
            }
            foreach (string part in new[]
            {
                "tank-gun-75mm", "coaxial-machine-gun", "howitzer-105mm", "autocannon-30mm", "anti-air-gun-30mm", "aircraft-cannon-30mm", "surface-to-air-launcher", "bomb-rack", "air-to-ground-missile-rack", "rocket-pod",
                "rifle", "guided-missile-launcher",
            })
                Kit(part, part);
            foreach (var (template, preset) in new[] { ("ground-railgun", "Tank railgun"), ("energy-weapon", "Laser cannon"), ("rapid-cannon", "Rotary cannon") })
            {
                var kit = GroundKitDesignWindow.GetInstance();
                kit.SelectTemplate(template);
                foreach (var (id, value) in screen.Client.GetGroundForces().KitTemplates.Single(t => t.Id == template).Presets.Single(p => p.Name == preset).Values)
                    kit.Set(id, value);
                screen.Frame(4);
                Save("kit-" + preset.Replace(",", "").Replace(' ', '-').ToLowerInvariant());
            }
            foreach (string design in new[] { "tank", "self-propelled-howitzer", "attack-jet", "fighter-jet", "anti-air-vehicle", "troop-carrier", "rifle-soldier" })
            {
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
                screen.Frame(4);
                Unit(design);
            }
            var own = _ownKit.Select(k => (k.Name, Id: OwnKit(screen, k.Spec))).ToList();
            foreach (var (name, id) in own)
                Kit(id, "own-" + name);
            OnTheTable(screen, own[0].Id, "crewman", "crewman", "crewman", own[2].Id);
            Unit("own-cannon-and-turbine");
            OnTheTable(screen, own[1].Id, "crewman", "crewman", "tank-engine");
            Unit("own-missiles");
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
