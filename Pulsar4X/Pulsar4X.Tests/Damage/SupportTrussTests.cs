using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>Designer overhaul phase 6 (trial, Q8): a support drawn as a truss with a crew tube and power and fuel lines, its mass unchanged.</summary>
[TestFixture]
[NonParallelizable]
public class SupportTrussTests
{
    static ReplaySolid3D Strut(double y, double z)
        => new(new ZoneSolid3D(SolidForm.Cylinder, new Vec3d(0, y, z), new Vec3d(1, 0, 0), 8, 0.2, 0.2, 0.25), 0, 1, "steel", false);

    [Test]
    public void FourStrutsAlongTheShip_GetRungsPostsDiagonalsATubeAndTwoLines_AllWithinTheirBox()
    {
        var struts = new[] { Strut(1, 1), Strut(-1, 1), Strut(1, -1), Strut(-1, -1) };
        var truss = DesignModel3D.Truss(struts);

        // 8 m long and 2 m wide: four bays; at each of the five bay ends two rungs and two posts, two diagonals a bay.
        int bars = 5 * 2 + 5 * 2 + 4 * 2;
        Assert.That(truss.Count(s => s.Solid.Form == SolidForm.Column), Is.EqualTo(bars));
        var runs = truss.Where(s => s.Solid.Form == SolidForm.Cylinder).OrderByDescending(s => s.Solid.WidthM).ToList();
        Assert.That(runs, Has.Count.EqualTo(3), "a crew tube and two lines");
        Assert.That(runs[0].Solid.CenterM.Y, Is.EqualTo(0).Within(1e-9), "the tube runs down the middle");
        Assert.That(runs[0].Solid.LengthM, Is.EqualTo(8).Within(1e-9));
        Assert.That(runs.Skip(1).Select(r => Math.Sign(r.Solid.CenterM.Y)), Is.EquivalentTo(new[] { 1, -1 }), "a line either side of it");
        Assert.That(runs.Skip(1).Select(r => r.Solid.WidthM), Is.All.LessThan(runs[0].Solid.WidthM / 2), "the lines are thin");
        foreach (var s in truss)
        {
            Assert.That(Math.Abs(s.Solid.CenterM.X), Is.LessThanOrEqualTo(4 + 1e-9));
            Assert.That(Math.Abs(s.Solid.CenterM.Y), Is.LessThanOrEqualTo(1 + 1e-9));
            Assert.That(Math.Abs(s.Solid.CenterM.Z), Is.LessThanOrEqualTo(1 + 1e-9));
            Assert.That(s.MaterialKey, Is.EqualTo("steel"));
        }
        // The diagonals turn the other way each bay.
        var diagonals = truss.Where(s => s.Solid.AxisM.X is > 0.01 and < 0.99 && s.Solid.CenterM.Z > 0).OrderBy(s => s.Solid.CenterM.X).ToList();
        Assert.That(diagonals, Has.Count.EqualTo(4));
        Assert.That(diagonals.Select(s => Math.Sign(s.Solid.AxisM.Y)), Is.EqualTo(new[] { 1, -1, 1, -1 }));
    }

    [Test]
    public void StrutsTooCloseTogether_GetNoTruss()
        => Assert.That(DesignModel3D.Truss(new[] { Strut(0.1, 0.1), Strut(-0.1, 0.1), Strut(0.1, -0.1), Strut(-0.1, -0.1) }), Is.Empty);

    [Test]
    public void TheDesignersModel_DrawsEachSupportAsATruss_AndItsMassIsTheStruts()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        var data = created.Value.game.StartingGameData;
        int trusses = 0;
        foreach (var design in info!.ShipDesigns.Values)
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data);
            if (scene == null)
                continue;
            var supports = scene.Modules!.Where(m => ShipSupports.IsSupportSlot(m.SlotId)).ToList();
            Assert.That(supports.Sum(m => m.MassKg), Is.EqualTo(design.SupportMassKg).Within(1e-6 * Math.Max(1, design.SupportMassKg)), design.Name);
            var model = DesignModel3D.From(scene);
            foreach (var module in model.Modules.Where(m => ShipSupports.IsSupportSlot(m.SlotId)))
                if (module.Solids!.Count > ShipSupports.StrutsPerSupport)
                    trusses++;
        }
        Assert.That(trusses, Is.GreaterThan(0), "some stock support is drawn as a truss");
    }
}
