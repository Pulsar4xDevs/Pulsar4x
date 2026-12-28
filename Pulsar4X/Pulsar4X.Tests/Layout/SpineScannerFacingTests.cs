using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job mount-roll-thirds-1220, item 1: a sensor or survey scanner mounted dorsal looks straight up (+Z) and one mounted ventral
/// straight down (-Z). Its sensing face (the passive sensor's dish, the active sensor's aperture sphere, the geo surveyor's
/// spectrometer, the crust surveyor's radar antenna: the zone on its fore end) is the part of it furthest from the hull, its aft
/// end the root just off the hull, and a dorsal dish is drawn opening upward.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SpineScannerFacingTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;
    ComponentDesign _active = null!;

    [OneTimeSetUp]
    public void Setup()
    {
        _game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503).Game;
        _game.Settings.EnforceSingleThread = true;
        if (!_game.Factions[_game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        var faction = _game.Factions[_game.LocalHumanFactionId];
        _info.Data.Unlock("active-sensor");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _active = new ComponentDesigner(_info.Data.ComponentTemplates["active-sensor"], _info.Data, factionTechDB, "test-active-sensor")
            .CreateDesign(faction);
    }

    /// <summary>The Surveyor (a passive sensor and a geo surveyor outside the armour) with a crust surveyor and an active sensor added.</summary>
    (ShipDesign Design, ModDataStore Data, Dictionary<string, string> Scanners) Surveyor()
    {
        var data = _game.StartingGameData;
        var design = _info.ShipDesigns.Values.Single(d => d.Name == "Surveyor").Clone(_info);
        design.Components.Add((_info.ComponentDesigns["default-design-crust-surveyor"], 1));
        design.Components.Add((_active, 1));
        design.Recalculate(_info);
        design.GetOrCreateLayout(data);
        // Each kind of scanner and its sensing face, the zone on its fore end.
        var faces = new Dictionary<string, string>
        {
            ["passive-sensor"] = "aperture", ["active-sensor"] = "aperture", ["geo-surveyor"] = "spectrometer", ["crust-surveyor"] = "radar-antenna",
        };
        var scanners = new Dictionary<string, string>();
        foreach (var input in ShipDesignLayout.SlotInputs(design, data).Where(i => i.Scanner && LayoutRules.CanMountOnSpine(i)))
        {
            var template = design.Components.First(c => c.design.UniqueID == input.ComponentDesignId).design.TemplateID;
            if (faces.TryGetValue(template, out var face) && !scanners.ContainsValue(template))
                scanners[input.SlotId] = template;
        }
        Assert.That(scanners.Values, Is.EquivalentTo(faces.Keys), "one of each scanner outside the armour");
        return (design, data, scanners);
    }

    static string FaceOf(string template) => template switch
    {
        "geo-surveyor" => "spectrometer",
        "crust-surveyor" => "radar-antenna",
        _ => "aperture",
    };

    [Test]
    public void ADorsalScanner_LooksStraightUp_AndAVentralOne_StraightDown([Values] bool dorsal)
    {
        using var scope = _game.EnterScope();
        var (design, data, scanners) = Surveyor();
        var mount = dorsal ? SpineMount.Dorsal : SpineMount.Ventral;
        int sign = dorsal ? 1 : -1;
        foreach (var (slotId, template) in scanners)
        {
            Assert.That(ShipDesignLayout.SetSpineMount(design, slotId, mount, data, mirror: false), Is.True, template);
            var p = design.Layout!.Find(slotId)!;
            Assert.That(p.Spine, Is.EqualTo(mount));
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == slotId && v.Solid != null).ToList();
            var face = solids.Where(v => v.ZoneId == FaceOf(template)).ToList();
            Assert.That(face, Is.Not.Empty, $"{template}: its sensing face {FaceOf(template)}");
            foreach (var v in face)
            {
                var axis = v.Solid!.AxisM;
                Assert.That(axis.Z, Is.EqualTo(sign).Within(1e-9), $"{template}: its sensing face's axis points {(dorsal ? "up" : "down")}");
                Assert.That(Math.Abs(axis.X) + Math.Abs(axis.Y), Is.LessThan(1e-9), $"{template}: straight {(dorsal ? "up" : "down")}");
            }
            // The face is the part's end furthest out from the hull; the root the end nearest it, just off the hull.
            double faceOut = face.Max(v => sign * v.CenterM.Z + v.HalfExtentsM.Z);
            double partOut = solids.Max(v => sign * v.CenterM.Z + v.HalfExtentsM.Z);
            // (A surveyor's housing reaches a few centimetres past the face it holds.)
            Assert.That(faceOut, Is.EqualTo(partOut).Within(0.1 * p.HeightM), $"{template}: its sensing face is its outer end");
            foreach (var v in solids.Where(v => v.ZoneId != FaceOf(template)))
                Assert.That(sign * v.CenterM.Z, Is.LessThan(face.Max(f => sign * f.CenterM.Z)), $"{template}: {v.ZoneId} lies below its face");
            double hull = ShipSceneBuilder.HullTopAt(scene.Hull!, p.RectM.MinX, p.RectM.MaxX, sign);
            double root = solids.Min(v => sign * v.CenterM.Z - v.HalfExtentsM.Z);
            Assert.That(root - hull, Is.GreaterThanOrEqualTo(SpineMounts.ClearanceM - 1e-6), $"{template}: its root clear of the hull");
            Assert.That(root - hull, Is.LessThan(SpineMounts.ClearanceM + 0.5), $"{template}: its root on the hull, not floating");
            Assert.That(partOut - root, Is.GreaterThan(0.9 * p.HeightM).And.LessThanOrEqualTo(p.HeightM + 1e-6), $"{template}: standing its own length out of the hull");
            Assert.That(design.ValidateLayout(data).Errors.Where(e => e.SlotId == slotId), Is.Empty, $"{template}: " + string.Join("\n", design.LayoutProblems(data)));
            Assert.That(ShipDesignLayout.SetSpineMount(design, slotId, SpineMount.None, data, mirror: false), Is.True);
        }
    }

    /// <summary>A dorsal passive sensor's dish, as drawn (the designer's 3D view, the X-ray, the map's ship models): its vertex at the bottom, its rim at the top.</summary>
    [Test]
    public void ADorsalDish_IsDrawnOpeningUpward()
    {
        using var scope = _game.EnterScope();
        var (design, data, scanners) = Surveyor();
        string passive = scanners.Single(s => s.Value == "passive-sensor").Key;
        Assert.That(ShipDesignLayout.SetSpineMount(design, passive, SpineMount.Dorsal, data, mirror: false), Is.True);
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        // The dish's blocks (one per material, each its span of the one solid).
        var blocks = scene.Geometry3D!.Modules.Where(v => v.SlotId == passive && v.ZoneId == "aperture" && v.Solid is { Dish: true }).ToList();
        Assert.That(blocks, Is.Not.Empty);
        var dish = blocks[0];
        var tris = new List<SolidMeshes.SolidTri>();
        foreach (var b in blocks)
            SolidMeshes.Tessellate(new ReplaySolid3D(b.Solid!, b.SpanFrom, b.SpanTo, b.MaterialKey, false), 0, tris, new List<(System.Numerics.Vector3, System.Numerics.Vector3)>());
        var points = tris.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        float bottom = points.Min(q => q.Z), top = points.Max(q => q.Z);
        Assert.That(top - bottom, Is.EqualTo((float)dish.Solid!.LengthM).Within(0.01 * dish.Solid.LengthM + 1e-4), "the dish stands its depth tall");
        Assert.That(bottom, Is.EqualTo((float)(dish.Solid.CenterM.Z - dish.Solid.LengthM / 2)).Within(1e-3), "its base (its vertex end) at the bottom");
        float Spread(IEnumerable<System.Numerics.Vector3> ring) => ring.Max(q => q.Y) - ring.Min(q => q.Y);
        float span = top - bottom;
        var low = points.Where(q => q.Z <= bottom + 0.1f * span).ToList();
        var high = points.Where(q => q.Z >= top - 0.1f * span).ToList();
        Assert.That(Spread(high), Is.GreaterThan(2 * Spread(low)), "the vertex at the bottom, the wide rim at the top: it opens upward");
        Assert.That(Spread(high), Is.EqualTo((float)dish.Solid.WidthM).Within(0.05 * dish.Solid.WidthM), "the rim the dish's width across");
    }
}
