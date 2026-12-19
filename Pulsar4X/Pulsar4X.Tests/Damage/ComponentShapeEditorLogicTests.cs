using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The plain logic of the Component Shape Editor debug window: nose-left canvas mapping, zone moving and resizing,
/// Shape JSON in the TemplateFiles style, and patching one template's Shape in a copy of a template file.
/// Files are only written under a temporary folder.
/// </summary>
[TestFixture]
public class ComponentShapeEditorLogicTests
{
    const string StorageFile = "Data/basemod/TemplateFiles/storage.json";
    const string EnginesFile = "Data/basemod/TemplateFiles/engines.json";

    string _temp = null!;

    [SetUp]
    public void MakeTemp()
    {
        _temp = Path.Combine(Path.GetTempPath(), "shape-editor-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    [TearDown]
    public void DropTemp()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, true);
    }

    static ComponentShapeSpec Sample() => new()
    {
        Envelope = { Aspect = 2.0 },
        Placement = { Exposure = ShapeExposure.External, Faces = ShapeFaces.Port | ShapeFaces.Starboard, ClearArcDeg = 120 },
        Zones =
        {
            new ShapeZone { Id = "wall", Op = ZoneOp.Shell, Thickness = 0.05, Resources = { ["stainless-steel"] = 1.0, ["copper"] = 0.3 } },
            new ShapeZone { Id = "fuel", Side = ShapeSide.Port, X = 0.1, W = 0.5, H = 0.4, Contents = "fuel" },
            new ShapeZone
            {
                Id = "nozzle", Side = ShapeSide.Aft, Op = ZoneOp.Disc, X = 0, W = 0.3, H = 0.8, ArmorLineX = 0.2,
                Bond = ZoneBond.Bolted, Stretch = ZoneStretch.Width, Resources = { ["tungsten"] = 1.0 },
            },
        },
        Hardpoints = { new ShapeHardpoint { Id = "mount", Kind = "thrust", X = 1.0, Y = 0.5, Faces = ShapeFaces.Fore } },
    };

    [Test]
    public void Canvas_PutsFore_Left_AndPort_Down_AndRoundTrips()
    {
        // A 200 x 100 box at (10, 20).
        var aft = ComponentShapeEditorLogic.ToCanvas(0, 0.5, 10, 20, 200, 100);
        var fore = ComponentShapeEditorLogic.ToCanvas(1, 0.5, 10, 20, 200, 100);
        Assert.That(fore.Px, Is.LessThan(aft.Px), "+X (fore) is to the left");
        Assert.That(fore.Px, Is.EqualTo(10).Within(1e-9));
        Assert.That(aft.Px, Is.EqualTo(210).Within(1e-9));

        var starboard = ComponentShapeEditorLogic.ToCanvas(0.5, 0, 10, 20, 200, 100);
        var port = ComponentShapeEditorLogic.ToCanvas(0.5, 1, 10, 20, 200, 100);
        Assert.That(port.Py, Is.GreaterThan(starboard.Py), "+Y (port) is down");
        Assert.That(starboard.Py, Is.EqualTo(20).Within(1e-9));

        foreach (var (x, y) in new[] { (0.0, 0.0), (0.25, 0.75), (1.0, 1.0), (0.6, 0.1) })
        {
            var (px, py) = ComponentShapeEditorLogic.ToCanvas(x, y, 10, 20, 200, 100);
            var back = ComponentShapeEditorLogic.ToNormalized(px, py, 10, 20, 200, 100);
            Assert.That(back.X, Is.EqualTo(x).Within(1e-12));
            Assert.That(back.Y, Is.EqualTo(y).Within(1e-12));
        }
    }

    [Test]
    public void ZoneBox_FollowsTheSide_AndHardpointYFlips()
    {
        Assert.That(ComponentShapeEditorLogic.ZoneBox(new ShapeZone { Side = ShapeSide.Port, X = 0.1, W = 0.5, H = 0.4 }),
            Is.EqualTo((0.1, 0.6, 0.6, 1.0)));
        Assert.That(ComponentShapeEditorLogic.ZoneBox(new ShapeZone { Side = ShapeSide.Starboard, W = 0.5, H = 0.4 }),
            Is.EqualTo((0.0, 0.5, 0.0, 0.4)));
        var centre = ComponentShapeEditorLogic.ZoneBox(new ShapeZone { Side = ShapeSide.Aft, H = 0.5 });
        Assert.That(centre.Y0, Is.EqualTo(0.25).Within(1e-12));
        Assert.That(centre.Y1, Is.EqualTo(0.75).Within(1e-12));
        // Hardpoint Y 0 is the port edge, which is canvas y 1.
        Assert.That(ComponentShapeEditorLogic.HardpointPoint(new ShapeHardpoint { X = 0.3, Y = 0 }), Is.EqualTo((0.3, 1.0)));
    }

    [Test]
    public void ZoneAt_PicksTheTopmost_AndDiscsOnlyInsideTheEllipse()
    {
        var spec = Sample();
        // (0.3, 0.8) is inside the wall and the port fuel zone: the later one wins.
        Assert.That(ComponentShapeEditorLogic.ZoneAt(spec, 0.3, 0.8), Is.EqualTo(1));
        // The nozzle disc's box corner is outside its ellipse, so the wall under it is picked.
        Assert.That(ComponentShapeEditorLogic.ZoneAt(spec, 0.01, 0.11), Is.EqualTo(0));
        Assert.That(ComponentShapeEditorLogic.ZoneAt(spec, 0.15, 0.5), Is.EqualTo(2));
        Assert.That(ComponentShapeEditorLogic.ZoneAt(spec, 1.5, 0.5), Is.EqualTo(-1));
    }

    [Test]
    public void Move_ClampsInsideTheEnvelope_Snaps_AndPicksTheLane()
    {
        var zone = new ShapeZone { X = 0.2, W = 0.4, H = 0.5 };
        ComponentShapeEditorLogic.MoveZone(zone, 0.1, 0.93, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0.6).Within(1e-12), "pushed back so X + W stays at 1");
        ComponentShapeEditorLogic.MoveZone(zone, 0.1, -0.5, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0));
        ComponentShapeEditorLogic.MoveZone(zone, 0.0, 0.337, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0.35).Within(1e-12), "snapped to the grid");
        ComponentShapeEditorLogic.MoveZone(zone, 0.0, 0.337, 0.5, 0);
        Assert.That(zone.X, Is.EqualTo(0.337).Within(1e-12), "no grid, no snapping");

        ComponentShapeEditorLogic.MoveZone(zone, 0, 0.3, 0.9, 0.05);
        Assert.That(zone.Side, Is.EqualTo(ShapeSide.Port), "dragged down to the port side");
        ComponentShapeEditorLogic.MoveZone(zone, 0, 0.3, 0.1, 0.05);
        Assert.That(zone.Side, Is.EqualTo(ShapeSide.Starboard));
        ComponentShapeEditorLogic.MoveZone(zone, 0, 0.3, 0.5, 0.05);
        Assert.That(zone.Side, Is.EqualTo(ShapeSide.Center));

        var aft = new ShapeZone { Side = ShapeSide.Aft, H = 0.5 };
        ComponentShapeEditorLogic.MoveZone(aft, 0, 0.1, 0.5, 0.05);
        Assert.That(aft.Side, Is.EqualTo(ShapeSide.Aft), "an Aft zone left in the centre keeps its side");
        var full = new ShapeZone { Side = ShapeSide.Center, H = 1 };
        ComponentShapeEditorLogic.MoveZone(full, 0, 0.1, 0.95, 0.05);
        Assert.That(full.Side, Is.EqualTo(ShapeSide.Center), "a full-width zone cannot change side");
    }

    [Test]
    public void Resize_KeepsTheOppositeEdge_TheMinimum_AndTheEnvelope()
    {
        var zone = new ShapeZone { X = 0.2, W = 0.4, H = 0.5 };
        ComponentShapeEditorLogic.ResizeZone(zone, ZoneHandle.Fore, 1.3, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0.2));
        Assert.That(zone.W, Is.EqualTo(0.8).Within(1e-12), "fore edge stops at 1");
        ComponentShapeEditorLogic.ResizeZone(zone, ZoneHandle.Fore, 0.0, 0.5, 0.05, 0.02);
        Assert.That(zone.W, Is.EqualTo(0.02).Within(1e-12), "no thinner than the minimum");

        zone = new ShapeZone { X = 0.2, W = 0.4, H = 0.5 };
        ComponentShapeEditorLogic.ResizeZone(zone, ZoneHandle.Aft, 0.07, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0.05).Within(1e-12));
        Assert.That(zone.X + zone.W, Is.EqualTo(0.6).Within(1e-12), "the fore edge stays");
        ComponentShapeEditorLogic.ResizeZone(zone, ZoneHandle.Aft, -1, 0.5, 0.05);
        Assert.That(zone.X, Is.EqualTo(0));
        Assert.That(zone.W, Is.EqualTo(0.6).Within(1e-12));

        // Width: a centred zone grows both ways; a port zone from its starboard edge; capped at 1.
        ComponentShapeEditorLogic.ResizeZone(zone, ZoneHandle.Port, 0.5, 0.86, 0.05);
        Assert.That(zone.H, Is.EqualTo(0.7).Within(1e-12));
        var port = new ShapeZone { Side = ShapeSide.Port, H = 0.3 };
        ComponentShapeEditorLogic.ResizeZone(port, ZoneHandle.Starboard, 0.5, 0.42, 0.05);
        Assert.That(port.H, Is.EqualTo(0.6).Within(1e-12));
        ComponentShapeEditorLogic.ResizeZone(port, ZoneHandle.Starboard, 0.5, -3, 0.05);
        Assert.That(port.H, Is.EqualTo(1));

        Assert.That(ComponentShapeEditorLogic.Snap(0.15000000000000002, 0.05), Is.EqualTo(0.15));
        Assert.That(ComponentShapeEditorLogic.Snap(0.123, 0), Is.EqualTo(0.123));
    }

    [Test]
    public void HandleAt_FindsEdges_ButNotTheAnchoredOne()
    {
        var port = new ShapeZone { Side = ShapeSide.Port, X = 0.2, W = 0.4, H = 0.4 };
        Assert.That(ComponentShapeEditorLogic.HandleAt(port, 0.6, 0.8, 0.01, 0.01), Is.EqualTo(ZoneHandle.Fore));
        Assert.That(ComponentShapeEditorLogic.HandleAt(port, 0.2, 0.6, 0.01, 0.01), Is.EqualTo(ZoneHandle.Aft | ZoneHandle.Starboard));
        Assert.That(ComponentShapeEditorLogic.HandleAt(port, 0.4, 1.0, 0.01, 0.01), Is.EqualTo(ZoneHandle.None), "the port edge is anchored");
        Assert.That(ComponentShapeEditorLogic.HandleAt(port, 0.4, 0.8, 0.01, 0.01), Is.EqualTo(ZoneHandle.None), "inside: a move, not a resize");
    }

    [Test]
    public void ClampZone_PullsTypedValuesBackIn()
    {
        var zone = new ShapeZone { X = 0.9, W = 0.5, H = 3, Thickness = -1 };
        ComponentShapeEditorLogic.ClampZone(zone);
        Assert.That(zone.W, Is.EqualTo(0.5));
        Assert.That(zone.X, Is.EqualTo(0.5).Within(1e-12));
        Assert.That(zone.H, Is.EqualTo(1));
        Assert.That(zone.Thickness, Is.EqualTo(0));
    }

    [Test]
    public void Json_RoundTrips_InTheTemplateFileStyle()
    {
        var spec = Sample();
        string json = ComponentShapeEditorLogic.ToJson(spec);
        StringAssert.Contains("\"Op\": \"shell\"", json);
        StringAssert.Contains("\"Faces\": \"Port, Starboard\"", json);
        StringAssert.Contains("\"ClearArcDeg\": 120\n", json);
        StringAssert.Contains("\"Aspect\": 2.0", json);
        StringAssert.DoesNotContain("\"Bond\": \"Welded\"", json);
        StringAssert.DoesNotContain("\r", json);

        var back = ComponentShapeEditorLogic.FromJson(json);
        Assert.That(ComponentShapeEditorLogic.ToJson(back), Is.EqualTo(json));
        Assert.That(back.Placement.Faces, Is.EqualTo(ShapeFaces.Port | ShapeFaces.Starboard));
        Assert.That(back.Zones.Select(z => z.Id), Is.EqualTo(new[] { "wall", "fuel", "nozzle" }));
        Assert.That(back.Zones[2].Bond, Is.EqualTo(ZoneBond.Bolted));
        Assert.That(back.Zones[2].Stretch, Is.EqualTo(ZoneStretch.Width));
        Assert.That(back.Zones[2].ArmorLineX, Is.EqualTo(0.2));
        Assert.That(back.Zones[1].Contents, Is.EqualTo("fuel"));
        Assert.That(back.Zones[0].Resources, Is.EqualTo(spec.Zones[0].Resources));

        // Snapping noise does not reach the file.
        spec.Zones[1].X = 0.1 + 0.2;
        StringAssert.Contains("\"X\": 0.3,", ComponentShapeEditorLogic.ToJson(spec));
    }

    [Test]
    public void DeepCopy_SharesNothing()
    {
        var spec = Sample();
        var copy = ComponentShapeEditorLogic.DeepCopy(spec);
        Assert.That(ComponentShapeEditorLogic.ToJson(copy), Is.EqualTo(ComponentShapeEditorLogic.ToJson(spec)));
        copy.Zones[0].Resources["copper"] = 9;
        copy.Zones[1].X = 0.5;
        copy.Hardpoints[0].Kind = "beam";
        copy.Envelope.Aspect = 3;
        Assert.That(spec.Zones[0].Resources["copper"], Is.EqualTo(0.3));
        Assert.That(spec.Zones[1].X, Is.EqualTo(0.1));
        Assert.That(spec.Hardpoints[0].Kind, Is.EqualTo("thrust"));
        Assert.That(spec.Envelope.Aspect, Is.EqualTo(2.0));
    }

    [Test]
    public void Patch_WithTheLoadedShape_LeavesTheRealFilesByteForByte()
    {
        foreach (var (file, id) in new[] { (StorageFile, "general-cargo-hold"), (EnginesFile, "conventional-engine") })
        {
            string text = File.ReadAllText(file);
            var own = ComponentShapeEditorLogic.FromJson(PayloadOf(JArray.Parse(text), id)["Shape"]!.ToString());
            Assert.That(ComponentShapeEditorLogic.PatchTemplateShape(text, id, own), Is.EqualTo(text), id);
        }
    }

    /// <summary>
    /// The Form boxes: every basemod shape's form and its zones' forms survive a save into the template file and the read back,
    /// as written and when changed (a "default" zone writes no Form); "default" names what it stands for; and the side view
    /// keeps every zone under the hull's diameter.
    /// </summary>
    [Test]
    public void Forms_RoundTripThroughASave_DefaultsNameTheirForm_AndTheSideViewStaysUnderTheHull()
    {
        int checkedShapes = 0;
        foreach (var file in Directory.GetFiles("Data/basemod/TemplateFiles", "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            string text = File.ReadAllText(file);
            foreach (var item in JArray.Parse(text).OfType<JObject>())
            {
                if (item["Payload"] is not JObject payload || payload["Shape"] is not JObject shapeJson || shapeJson["Form"] == null)
                    continue;
                string id = (string)payload["UniqueID"]!;
                var spec = ComponentShapeEditorLogic.FromJson(shapeJson.ToString());
                Assert.That(spec.Form?.ToString(), Is.EqualTo((string?)shapeJson["Form"]), id);
                var written = spec.Zones.Select(z => z.Form).ToList();

                // Changed in the editor: the shape a Sphere, the first zone back to default, every other zone a Bell.
                spec.Form = ZoneForm.Sphere;
                for (int i = 0; i < spec.Zones.Count; i++)
                    spec.Zones[i].Form = i == 0 ? null : ZoneForm.Bell;
                string saved = ComponentShapeEditorLogic.PatchTemplateShape(text, id, spec);
                var back = ComponentShapeEditorLogic.FromJson(PayloadOf(JArray.Parse(saved), id)["Shape"]!.ToString());
                Assert.That(back.Form, Is.EqualTo(ZoneForm.Sphere), id);
                Assert.That(back.Zones.Select(z => z.Form), Is.EqualTo(spec.Zones.Select(z => z.Form)), id);
                Assert.That(PayloadOf(JArray.Parse(saved), id)["Shape"]!["Zones"]![0]!["Form"], Is.Null, id + ": a default zone writes no Form");

                // And back as it was.
                for (int i = 0; i < spec.Zones.Count; i++)
                    spec.Zones[i].Form = written[i];
                spec.Form = ComponentShapeEditorLogic.FromJson(shapeJson.ToString()).Form;
                var again = ComponentShapeEditorLogic.FromJson(PayloadOf(JArray.Parse(ComponentShapeEditorLogic.PatchTemplateShape(saved, id, spec)), id)["Shape"]!.ToString());
                Assert.That(again.Form, Is.EqualTo(spec.Form), id);
                Assert.That(again.Zones.Select(z => z.Form), Is.EqualTo(written), id);

                foreach (double width in new[] { 0.2, 0.5, 2.0 })
                    Assert.That(ComponentShapeEditorLogic.SideView(again, false, width).Select(z => z.HeightOverDiameter),
                        Is.All.GreaterThan(0).And.All.LessThanOrEqualTo(1 + 1e-9), $"{id} side view at width {width}");
                checkedShapes++;
            }
        }
        Assert.That(checkedShapes, Is.GreaterThanOrEqualTo(40));

        var engine = new ComponentShapeSpec { Zones = { new ShapeZone { Id = "nozzle", Op = ZoneOp.Bell }, new ShapeZone { Id = "chamber" } } };
        Assert.That(ComponentShapeEditorLogic.InheritedForm(engine, null, thruster: true), Is.EqualTo(ZoneForm.Cylinder));
        Assert.That(ComponentShapeEditorLogic.InheritedForm(engine, null, thruster: false), Is.EqualTo(ZoneForm.Column));
        engine.Form = ZoneForm.Sphere;
        engine.Zones[1].Form = ZoneForm.Column;
        Assert.That(ComponentShapeEditorLogic.InheritedForm(engine, engine.Zones[0], thruster: true), Is.EqualTo(ZoneForm.Bell), "a Bell zone");
        Assert.That(ComponentShapeEditorLogic.InheritedForm(engine, engine.Zones[1], thruster: true), Is.EqualTo(ZoneForm.Sphere), "the shape's, not its own");
        Assert.That(engine.Zones[1].Form, Is.EqualTo(ZoneForm.Column), "asking leaves the zone as it was");
    }

    [Test]
    public void Patch_ReplacesAnExistingShape_AndNothingElse()
    {
        string path = Path.Combine(_temp, "storage.json");
        File.Copy(StorageFile, path);
        string before = File.ReadAllText(path);
        var spec = Sample();

        Assert.That(ComponentShapeEditorLogic.SaveShapeToFile(path, "general-cargo-hold", spec), Is.True);
        string after = File.ReadAllText(path);
        var oldRoot = JArray.Parse(before);
        var newRoot = JArray.Parse(after);
        AssertOnlyShapeChanged(oldRoot, newRoot, "general-cargo-hold");
        Assert.That(JToken.DeepEquals(PayloadOf(newRoot, "general-cargo-hold")["Shape"], ComponentShapeEditorLogic.ToJObject(spec)));

        // The text before and after the template is untouched.
        int at = before.IndexOf("\"general-cargo-hold\"", StringComparison.Ordinal);
        int shapeAt = before.IndexOf("\"Shape\":", at, StringComparison.Ordinal);
        Assert.That(after.Substring(0, shapeAt), Is.EqualTo(before.Substring(0, shapeAt)));
        int nextAt = before.IndexOf("\"ComponentType\"", shapeAt, StringComparison.Ordinal);
        string tail = before.Substring(nextAt);
        Assert.That(after.EndsWith(tail, StringComparison.Ordinal));

        Assert.That(ComponentShapeEditorLogic.SaveShapeToFile(path, "general-cargo-hold", spec), Is.False, "same shape again: nothing to write");
        Assert.That(File.Exists(path + ".shape-editor.tmp"), Is.False);
    }

    [Test]
    public void Patch_InsertsAShapeAfterResourceCost_WhereThereIsNone()
    {
        // Every basemod template has a Shape now, so the warehouse's is taken out first (the file written back as the
        // hand-written files are indented).
        var source = JArray.Parse(File.ReadAllText(StorageFile));
        PayloadOf(source, "warehouse-facility").Remove("Shape");
        string text = source.ToString(Newtonsoft.Json.Formatting.Indented);
        Assert.That(PayloadOf(JArray.Parse(text), "warehouse-facility")["Shape"], Is.Null, "the test needs a template without a Shape");
        var spec = Sample();

        string patched = ComponentShapeEditorLogic.PatchTemplateShape(text, "warehouse-facility", spec);
        var oldRoot = JArray.Parse(text);
        var newRoot = JArray.Parse(patched);
        AssertOnlyShapeChanged(oldRoot, newRoot, "warehouse-facility");
        var payload = PayloadOf(newRoot, "warehouse-facility");
        Assert.That(JToken.DeepEquals(payload["Shape"], ComponentShapeEditorLogic.ToJObject(spec)));
        var names = payload.Properties().Select(p => p.Name).ToList();
        Assert.That(names.IndexOf("Shape"), Is.EqualTo(names.IndexOf("ResourceCost") + 1));
        StringAssert.Contains("      },\n      \"Shape\": {\n        \"Envelope\": {", patched.Replace("\r\n", "\n"), "indented like its siblings");

        // And it loads back as the spec it was given.
        var loaded = ComponentShapeEditorLogic.FromJson(payload["Shape"]!.ToString());
        Assert.That(ComponentShapeEditorLogic.ToJson(loaded), Is.EqualTo(ComponentShapeEditorLogic.ToJson(spec)));
    }

    [Test]
    public void Patch_KeepsCrLfAndComments()
    {
        string text = "[\r\n  // a comment with a \"Shape\": in it\r\n  { \"Type\": \"ComponentTemplate\", \"Payload\": { \"UniqueID\": \"a\", \"ResourceCost\": { \"x\": \"1\" } } },\r\n"
                      + "  { \"Type\": \"ComponentTemplate\", \"Payload\": { \"UniqueID\": \"b\", \"Shape\": null, \"Name\": \"B\" } }\r\n]\r\n";
        var spec = new ComponentShapeSpec { Zones = { new ShapeZone { Id = "body" } } };
        string a = ComponentShapeEditorLogic.PatchTemplateShape(text, "a", spec);
        string b = ComponentShapeEditorLogic.PatchTemplateShape(text, "b", spec);
        Assert.That(a.Replace("\r\n", "").Contains('\n'), Is.False, "CRLF file stays CRLF");
        StringAssert.StartsWith("[\r\n  // a comment with a \"Shape\": in it\r\n", a);
        AssertOnlyShapeChanged(JArray.Parse(text), JArray.Parse(a), "a");
        AssertOnlyShapeChanged(JArray.Parse(text), JArray.Parse(b), "b");
        StringAssert.Contains("\"Name\": \"B\"", b);
    }

    [Test]
    public void Patch_RefusesUnknownOrRepeatedTemplatesAndBadFiles()
    {
        var spec = Sample();
        string text = File.ReadAllText(StorageFile);
        var e = Assert.Throws<ShapePatchException>(() => ComponentShapeEditorLogic.PatchTemplateShape(text, "no-such-template", spec));
        StringAssert.Contains("not in the file", e!.Message);
        Assert.Throws<ShapePatchException>(() => ComponentShapeEditorLogic.PatchTemplateShape("{ \"Type\": 1 }", "a", spec));
        Assert.Throws<ShapePatchException>(() => ComponentShapeEditorLogic.PatchTemplateShape("[ { ", "a", spec));
        string twice = "[{\"Type\":\"ComponentTemplate\",\"Payload\":{\"UniqueID\":\"a\"}},{\"Type\":\"ComponentTemplate\",\"Payload\":{\"UniqueID\":\"a\"}}]";
        Assert.Throws<ShapePatchException>(() => ComponentShapeEditorLogic.PatchTemplateShape(twice, "a", spec));
    }

    [Test]
    public void FindTemplateSourceFile_WalksUpToGameData()
    {
        string mod = Path.Combine(_temp, "Pulsar4X", "GameData", "basemod", "TemplateFiles");
        Directory.CreateDirectory(mod);
        File.Copy(StorageFile, Path.Combine(mod, "storage.json"));
        string bin = Path.Combine(_temp, "Pulsar4X", "Pulsar4X.Client.Host", "bin", "Debug", "net10.0");
        Directory.CreateDirectory(bin);

        var byName = ComponentShapeEditorLogic.FindTemplateSourceFile(new[] { bin }, "basemod", "TemplateFiles/storage.json", "general-cargo-hold");
        Assert.That(byName, Is.EqualTo(Path.Combine(mod, "storage.json")));
        var bySearch = ComponentShapeEditorLogic.FindTemplateSourceFile(new[] { _temp }, "basemod", "TemplateFiles/other.json", "general-cargo-hold");
        Assert.That(bySearch, Is.EqualTo(Path.Combine(mod, "storage.json")));
        Assert.That(ComponentShapeEditorLogic.FindTemplateSourceFile(new[] { bin }, "basemod", null, "no-such-template"), Is.Null);
    }

    [Test]
    public void Validate_WarnsAboutBoundsIdsAndResources()
    {
        var spec = Sample();
        Assert.That(ComponentShapeEditorLogic.Validate(spec, new[] { "stainless-steel", "copper", "tungsten" }), Is.Empty);

        spec.Zones[1].Id = "wall";
        spec.Zones[2].Id = "";
        spec.Zones[0].X = 0.5;
        spec.Placement.Exposure = ShapeExposure.Internal;
        spec.Hardpoints.Add(new ShapeHardpoint { Id = "mount" });
        var problems = ComponentShapeEditorLogic.Validate(spec, new[] { "stainless-steel", "tungsten", "titanium" });
        Assert.That(problems, Has.Some.Contains("'wall' repeated"));
        Assert.That(problems, Has.Some.Contains("zone without Id"));
        Assert.That(problems, Has.Some.Contains("X and W must lie inside 0..1"));
        Assert.That(problems, Has.Some.Contains("'copper' is not in the template's ResourceCost"));
        Assert.That(problems, Has.Some.Contains("'titanium' is in no zone"));
        Assert.That(problems, Has.Some.Contains("ArmorLineX is set but Placement.Exposure is Internal"));
        Assert.That(problems, Has.Some.Contains("hardpoint id 'mount' repeated"));
    }

    [Test]
    public void SampleCost_ReadsMassShares_AndGuessesTheRest()
    {
        var template = new Pulsar4X.Blueprints.ComponentTemplateBlueprint
        {
            ResourceCost = new Dictionary<string, string> { ["titanium"] = "[Mass] * .25", ["copper"] = "[Mass]*0.5", ["lead"] = "PropertyValue('X') * 3" },
        };
        var cost = ComponentShapeEditorLogic.SampleCost(template, 1000, out var guessed);
        Assert.That(cost["titanium"], Is.EqualTo(250));
        Assert.That(cost["copper"], Is.EqualTo(500));
        Assert.That(cost["lead"], Is.EqualTo(100));
        Assert.That(guessed, Is.EqualTo(new[] { "lead" }));
    }

    static JObject PayloadOf(JArray root, string id)
        => root.OfType<JObject>().Select(o => o["Payload"] as JObject).Single(p => (string?)p?["UniqueID"] == id)!;

    static void AssertOnlyShapeChanged(JArray before, JArray after, string id)
    {
        Assert.That(after.Count, Is.EqualTo(before.Count));
        for (int i = 0; i < before.Count; i++)
        {
            var oldItem = (JObject)before[i].DeepClone();
            var newItem = (JObject)after[i].DeepClone();
            if ((string?)oldItem["Payload"]?["UniqueID"] == id)
            {
                ((JObject)oldItem["Payload"]!).Remove("Shape");
                ((JObject)newItem["Payload"]!).Remove("Shape");
            }
            Assert.That(JToken.DeepEquals(oldItem, newItem), $"entry {i} changed");
        }
    }
}
