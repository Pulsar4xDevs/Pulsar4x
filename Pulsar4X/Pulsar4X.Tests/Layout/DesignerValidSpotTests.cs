using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Designer overhaul phase 3: an outer part with a layout error goes to the nearest valid spot (on a drop, Fix and Fix all, Q6), a
/// tilted part's arc turns with it, and a long straddler on a rounded nose's tip faces fore (Q3).
/// </summary>
[TestFixture]
[NonParallelizable]
public class DesignerValidSpotTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    ModDataStore Data => _game.StartingGameData;

    /// <summary>A stock design with an error-free layout and a straddling weapon off the centreline (a gun with a mirror twin), and that gun.</summary>
    (ShipDesign Design, string GunId) DesignWithAGunPair()
    {
        foreach (var stock in _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal))
        {
            var design = stock.Clone(_info);
            var layout = design.Relayout(Data);
            if (design.ValidateLayout(Data).Errors.Count > 0)
                continue;
            var inputs = ShipDesignLayout.SlotInputs(design, Data);
            var gun = layout.Slots.FirstOrDefault(s => s.RectM.Centre.Y > 0.5 && inputs.First(i => i.SlotId == s.SlotId) is var input
                                                       && input.Category == CoreCategory.Weapons && input.MountedOnSlotId == null
                                                       && LayoutRules.ClassifyKind(input) == LayoutMountKind.Straddle
                                                       && ShipDesignLayout.MirrorTwinOf(layout, s.SlotId) != null);
            if (gun != null)
                return (design, gun.SlotId);
        }
        Assert.Fail("no stock design has a straddling gun pair");
        return default;
    }

    /// <summary>The design with the gun and its twin pushed into the middle of the hull, where they are buried.</summary>
    static string Bury(ShipDesign design, string gunId, ModDataStore data)
    {
        var layout = design.Layout!;
        var gun = layout.Find(gunId)!;
        string twin = ShipDesignLayout.MirrorTwinOf(layout, gunId)!;
        double half = gun.RectM.Width / 2;
        layout = ShipDesignLayout.WithPinned(layout, gunId, gun.RectM.Centre.X, half, gun.RotationDeg)!;
        layout = ShipDesignLayout.WithPinned(layout, twin, gun.RectM.Centre.X, -half, layout.Find(twin)!.RotationDeg)!;
        design.Layout = ShipDesignLayout.Recontour(design, layout, data);
        return twin;
    }

    [Test]
    public void ABuriedGun_GoesToTheNearestValidSpot_WithItsTwin_AndNothingElseMoves()
    {
        var (design, gunId) = DesignWithAGunPair();
        string twin = Bury(design, gunId, Data);
        var buried = design.Layout!;
        Assert.That(design.ValidateLayout(Data).Errors.Any(e => e.SlotId == gunId), Is.True, "pushed into the hull, the gun has an error");

        Assert.That(ShipDesignLayout.FixSlot(design, gunId, Data), Is.True);
        var after = design.Layout!;
        var errors = design.ValidateLayout(Data).Errors;
        Assert.That(errors.Where(e => e.SlotId == gunId || e.SlotId == twin), Is.Empty, "the gun and its twin have no error now");
        var gun = after.Find(gunId)!;
        var pair = after.Find(twin)!;
        Assert.That(pair.RectM.Centre.X, Is.EqualTo(gun.RectM.Centre.X).Within(1e-9), "the twin is the mirror image");
        Assert.That(pair.RectM.Centre.Y, Is.EqualTo(-gun.RectM.Centre.Y).Within(1e-9));
        Assert.That(pair.TiltDeg, Is.EqualTo(-gun.TiltDeg).Within(1e-9));
        Assert.That((gun.Pinned || gun.Held) && (pair.Pinned || pair.Held), Is.True, "both stay where the fix put them (pinned as they were, or held)");
        foreach (var slot in buried.Slots.Where(s => s.SlotId != gunId && s.SlotId != twin))
            Assert.That(after.Find(slot.SlotId)!.RectM.Centre, Is.EqualTo(slot.RectM.Centre), slot.SlotId + " did not move");
    }

    [Test]
    public void FixAll_ClearsTheErrorsItCan_AndADroppedGunSaysWhereItWent()
    {
        var (design, gunId) = DesignWithAGunPair();
        Bury(design, gunId, Data);
        Assert.That(design.ValidateLayout(Data).Errors, Is.Not.Empty);
        Assert.That(ShipDesignLayout.FixAll(design, Data), Is.GreaterThan(0));
        Assert.That(design.ValidateLayout(Data).Errors, Is.Empty, "Fix all leaves no error");

        // A drop into the hull: the snap and then the valid-spot search put it back on the armour, and the drop says so when it had to search.
        var (dropped, dropGun) = DesignWithAGunPair();
        string twin = Bury(dropped, dropGun, Data);
        ShipDesignLayout.DropSlot(dropped, dropGun, Data, true, twin, out string? message);
        Assert.That(dropped.ValidateLayout(Data).Errors.Where(e => e.SlotId == dropGun || e.SlotId == twin), Is.Empty);
        TestContext.Out.WriteLine("drop: " + (message ?? "(the snap alone was enough)"));
    }

    [Test]
    public void ATiltedPartsArc_TurnsWithIt()
    {
        var rect = new RectM(0, 0, 2, 1);
        var arc = new ResolvedArc(LayoutFace.Fore, 20, 10);
        var straight = LayoutRules.ArcPolygon(rect, arc);
        var turned = LayoutRules.ArcPolygon(rect, arc, 90);
        Assert.That(straight.Vertices.Max(v => v.X), Is.GreaterThan(10), "a fore arc reaches fore");
        Assert.That(turned.Vertices.Max(v => v.Y), Is.GreaterThan(10), "turned 90° counter-clockwise it reaches port");
        Assert.That(turned.Vertices.Max(v => v.X), Is.LessThan(5));
        Assert.That(turned.Area, Is.EqualTo(straight.Area).Within(1e-9));
    }

    [Test]
    public void ALongStraddler_OnARoundedNosesTip_FacesFore()
    {
        // A hull 20 m long, 6 m wide, with a round nose of radius 3 m; a 6 m long gun on the centreline crossing its tip.
        var vertices = new List<Vec2> { new(-10, -3) };
        for (int k = 0; k <= 16; k++)
        {
            double a = -Math.PI / 2 + Math.PI * k / 16;
            vertices.Add(new Vec2(7 + 3 * Math.Cos(a), 3 * Math.Sin(a)));
        }
        vertices.Add(new Vec2(-10, 3));
        var outline = new Polygon2(vertices);
        var gun = new RectM(10, 0, 6, 2);
        Assert.That(LayoutRules.OutwardFace(gun, outline), Is.EqualTo(LayoutFace.Fore));
        var sideGun = new RectM(0, 3, 1.5, 3);
        Assert.That(LayoutRules.OutwardFace(sideGun, outline), Is.EqualTo(LayoutFace.Port), "a gun across the flank still faces out of it");
    }
}
