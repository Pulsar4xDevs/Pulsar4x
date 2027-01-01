using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 47: the bridge, the hardened bridge and the crew quarters as the ship designer's 3D view draws them (left) and as the map's near
/// model does (right), on a stock ship with its armour, the same ship with none (where the quarters show on the map) and a station.
/// Explicit: it checks nothing, it is for looking at. <c>SHIP_PREVIEW_OUT</c> is the folder, <c>SHIP_PREVIEW_TAG</c> a prefix for the names
/// ("before", "after"; with none, "before" in a folder that has no before sheets yet, else "after").
/// </summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class CloseUpShipPreviews
{
    [Test, Explicit]
    public void WriteSheets()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-close-up");
        Directory.CreateDirectory(folder);
        // With no tag, the first sheets in a folder are the "before" ones and are never written over; every later run is "after".
        string tag = Environment.GetEnvironmentVariable("SHIP_PREVIEW_TAG") ?? (Directory.GetFiles(folder, "before-*").Length == 0 ? "before" : "after");
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        ComponentDesign Part(string templateId, params (string Key, double Value)[] properties)
        {
            info.Data.Unlock(templateId);
            return ComponentDesignFromJson.Create(created.Faction, info.Data, new Blueprints.ComponentDesignBlueprint
            {
                UniqueID = "close-up-" + templateId, Name = templateId, TemplateId = templateId,
                Properties = properties.Select(p => new Blueprints.ComponentDesignBlueprint.Property { Key = p.Key, Value = new Newtonsoft.Json.Linq.JValue(p.Value) }).ToList(),
            });
        }
        var ships = new List<(string Name, ShipDesign Design)>
        {
            ("Freighter", stock),
            ("Freighter, no armour", new ShipDesign(info, "Freighter bare", stock.Components, (stock.Armor.type, 0))),
        };
        if (data.ComponentTemplates.ContainsKey("ship-command-hardened"))
        {
            var hardened = Part("ship-command-hardened", ("Flag Deck", 0));
            var swapped = stock.Components.Select(c => c.design.TemplateID == "ship-command" ? (hardened, c.count) : c).ToList();
            ships.Add(("Freighter, hardened bridge", new ShipDesign(info, "Freighter hardened", swapped, stock.Armor)));
        }
        var core = new List<(ComponentDesign, int)>
        {
            (Part("ship-command", ("Flag Deck", 0)), 1), (Part("crew-quarters", ("Berths", 100)), 3), (Part("steam-turbine-reactor", ("Mass", 72_000)), 1),
            (Part("battery-bank", ("Mass", 2000)), 1), (Part("general-cargo-hold", ("Storage Volume", 5000)), 1),
        };
        ships.Add(("station core", new ShipDesign(info, "station core", core, (data.Armor["stainless-steel-armor"], 1), station: true)));
        // Item 47 R3: the Command Room on top of the hull (there is no "before" of this: the mount is new).
        var dorsal = new ShipDesign(info, "Freighter dorsal", stock.Components, stock.Armor);
        dorsal.GetOrCreateLayout(data);
        string bridgeSlot = dorsal.Layout!.Slots.First(s => dorsal.Components.Any(c => c.design.UniqueID == s.ComponentDesignId && c.design.TemplateID == "ship-command")).SlotId;
        if (ShipDesignLayout.SetSpineMount(dorsal, bridgeSlot, Ships.Layout.SpineMount.Dorsal, data))
            ships.Add(("Freighter, dorsal bridge", dorsal));

        const int w = 900, h = 560;
        ShipTextureAtlas.Shared.Pixels(0);
        for (int i = 0; i < ships.Count; i++)
        {
            var (name, design) = ships[i];
            design.GetOrCreateLayout(data);
            string file = $"{tag}-{i + 1}-{name.Replace(", ", "-").Replace(' ', '-')}";
            Designer(design, data, Path.Combine(folder, file + "-designer.png"), w, h);
            var model = ShipMapModels.Of(design, data)!;
            double focus = FocusOf(design, data, Quarters), bridge = FocusOf(design, data, Bridges);
            ShipTexturePreviews.Sheet(folder, file + "-map.png", w, 4 * h, r =>
            {
                ShipTexturePreviews.Ship(r, model, name + ", map near model", 0, 0, w, h, 3);
                ShipTexturePreviews.Clip(r, 0, h, w, h, () => ShipTexturePreviews.Ship(r, model, name + ", close on the quarters", 0, h, w, h, 3, lengthPx: 7 * w, focus: focus));
                ShipTexturePreviews.Clip(r, 0, 2 * h, w, h, () => ShipTexturePreviews.Ship(r, model, name + ", close on the bridge", 0, 2 * h, w, h, 3, lengthPx: 5 * w, focus: bridge));
                ShipTexturePreviews.Clip(r, 0, 3 * h, w, h, () => ShipTexturePreviews.Ship(r, model, name + ", quarters nearer", 0, 3 * h, w, h, 3, lengthPx: 16 * w, focus: focus));
            });
            TestContext.Out.WriteLine($"{name}: {model.Fine.TriangleCount} fine triangles, mid {model.Mid?.TriangleCount}, coarse {model.Coarse.TriangleCount}");
        }
    }

    static readonly string[] Quarters = { "crew-quarters", "passenger-hold" }, Bridges = { "ship-command", "ship-command-hardened" };

    /// <summary>The designer's 3D layout view of a design, as it paints it: whole, then close on its quarters, then close on its bridge.</summary>
    static void Designer(ShipDesign design, Modding.ModDataStore data, string path, int w, int h)
    {
        var replay = DesignModel3D.ReplayOf(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!));
        var size = new System.Numerics.Vector2(w, h);
        var pixels = new List<byte>();
        var views = new[] { ((Pulsar4X.Damage.Abstractions.ZoneSolid3D?)null, 0f), (Near(design, data, Quarters), 3.5f), (Near(design, data, Bridges), 3.0f) };
        foreach (var (near, distance) in views)
        {
            var camera = new Pulsar4X.Client.XRayCamera();
            camera.Frame(replay.Model!);
            camera.SetView(60, 25);
            if (near is { } q)
            {
                camera.Target = new System.Numerics.Vector3((float)q.CenterM.X, (float)q.CenterM.Y, (float)q.CenterM.Z);
                camera.Distance = (float)(distance * Math.Max(q.LengthM, Math.Max(q.WidthM, q.HeightM)));
            }
            camera.Update(System.Numerics.Vector2.Zero, size);
            var xray = new Pulsar4X.Client.XRayRenderer();
            xray.Build(camera, replay, 0, new Pulsar4X.Client.XRayOptions { HullColour = Pulsar4X.Client.XRayHullColour.Plain, HullAlpha = 0.18f, ModuleAlpha = 1f, ShowCallouts = false });
            using var raster = new Pulsar4X.Client.XRayRaster();
            raster.Paint(xray, System.Numerics.Vector2.Zero, size, Pulsar4X.Client.XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1));
            pixels.AddRange(Enumerable.Range(0, w * h).SelectMany(i => BitConverter.GetBytes(raster.PixelAt(i % w, i / w) | 0xFF000000)));
        }
        ShipTexturePreviews.SavePixels(path, pixels.ToArray(), w, views.Length * h);
    }

    /// <summary>The first solid of the first part of one of the templates in a design, or null.</summary>
    static Pulsar4X.Damage.Abstractions.ZoneSolid3D? Near(ShipDesign design, Modding.ModDataStore data, string[] templateIds)
    {
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);
        for (int row = 0; row < design.Components.Count; row++)
            if (templateIds.Contains(design.Components[row].design.TemplateID))
            {
                string slot = ShipFactory.SlotIdFor(design.Components, row, 0);
                if (model.Modules.FirstOrDefault(m => m.SlotId == slot && m.Solids is { Count: > 0 }) is { } part)
                    return part.Solids![0].Solid;
            }
        return null;
    }

    /// <summary>Where along the ship the first part of one of the templates is, 0 aft to 1 fore.</summary>
    static double FocusOf(ShipDesign design, Modding.ModDataStore data, string[] templateIds)
    {
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);
        var xs = model.Modules.Where(m => m.Solids != null).SelectMany(m => m.Solids!).Select(s => s.Solid.CenterM.X).ToList();
        return Near(design, data, templateIds) is { } q ? Math.Clamp((q.CenterM.X - xs.Min()) / Math.Max(1e-3, xs.Max() - xs.Min()), 0, 1) : 0.5;
    }

    static readonly string[] Engines = { "conventional-engine", "scntr-engine", "plasma-engine", "ion-engine" };

    /// <summary>
    /// Item 47 R4: before/after sheets covering the Freighter (bridge, neck, engine bells), dorsal bridge, hardened bridge,
    /// and an Expanse warship (MCRN Tachi), plus stock ship mass/armour/dV and engine hit-share metrics.
    /// </summary>
    [Test, Explicit]
    public void WriteR4SheetsAndMetrics()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-close-up-r4");
        Directory.CreateDirectory(folder);
        string tag = Environment.GetEnvironmentVariable("SHIP_PREVIEW_TAG") ?? "before";
        const int w = 900, h = 560;
        ShipTextureAtlas.Shared.Pixels(0);

        var warp = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var warpData = warp.Game.StartingGameData;
        var warpInfo = warp.Faction.Blob<FactionInfoDB>();

        var early = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
        var earlyData = early.Game.StartingGameData;
        var earlyInfo = early.Faction.Blob<FactionInfoDB>();

        var exp = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var expData = exp.Game.StartingGameData;
        var expInfo = exp.Faction.Blob<FactionInfoDB>();

        // 1. Stock ship mass, armour mass, and dV table
        TestContext.Out.WriteLine($"=== R4 METRICS ({tag}) ===");
        void DumpScenario(string label, FactionInfoDB fInfo, Modding.ModDataStore dStore)
        {
            foreach (var d in fInfo.ShipDesigns.Values.Where(d => d.IsValid && !d.Station).OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                d.GetOrCreateLayout(dStore);
                double dv = DeltaVOf(d, fInfo);
                TestContext.Out.WriteLine($"SHIP|{label}|{d.Name}|{d.MassPerUnit}|{d.ArmorMassKg:F1}|{dv:F1}");
            }
        }
        DumpScenario("WarpTech", warpInfo, warpData);
        DumpScenario("EarlyTech", earlyInfo, earlyData);
        DumpScenario("Expanse", expInfo, expData);

        // 2. Engine hit share on Freighter and MCRN Tachi (or first Expanse warship with rocket engines)
        var freighter = warpInfo.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        var tachi = expInfo.ShipDesigns.Values.FirstOrDefault(d => d.UniqueID == "flashpoint-ship-tachi")
            ?? expInfo.ShipDesigns.Values.First(d => !d.Station && d.Components.Any(c => Engines.Contains(c.design.TemplateID)));
        var earlyStarship = earlyInfo.ShipDesigns.Values.FirstOrDefault(d => !d.Station && d.Components.Any(c => Engines.Contains(c.design.TemplateID)));
        foreach (var (lbl, d, ds) in new[] { ("Freighter", freighter, warpData), (tachi.Name, tachi, expData), (earlyStarship?.Name ?? "", earlyStarship, earlyData) })
        {
            if (d == null) continue;
            var (engShare, totalHits, engHits) = EngineHitShare(d, ds);
            TestContext.Out.WriteLine($"HITSHARE|{lbl}|{engHits}/{totalHits}|{engShare * 100:F2}%");
        }

        // 3. Render R4 sheets: Freighter (with engines), Expanse warship (with bridge & engines)
        void RenderR4(string slug, string title, ShipDesign d, Modding.ModDataStore ds)
        {
            d.GetOrCreateLayout(ds);
            string file = $"{tag}-{slug}";
            DesignerWithEngines(d, ds, Path.Combine(folder, file + "-designer.png"), w, h);
            var model = ShipMapModels.Of(d, ds)!;
            double bridge = FocusOf(d, ds, Bridges), eng = FocusOf(d, ds, Engines);
            ShipTexturePreviews.Sheet(folder, file + "-map.png", w, 3 * h, r =>
            {
                ShipTexturePreviews.Ship(r, model, title + ", map near model", 0, 0, w, h, 3);
                ShipTexturePreviews.Clip(r, 0, h, w, h, () => ShipTexturePreviews.Ship(r, model, title + ", close on bridge & neck", 0, h, w, h, 3, lengthPx: 5 * w, focus: bridge));
                ShipTexturePreviews.Clip(r, 0, 2 * h, w, h, () => ShipTexturePreviews.Ship(r, model, title + ", close on engine bells", 0, 2 * h, w, h, 3, lengthPx: 5 * w, focus: eng));
            });
        }

        
        RenderR4("r4-Freighter", "Freighter", freighter, warpData);
        RenderR4("r4-Expanse-" + tachi.Name.Replace(' ', '-'), "Expanse " + tachi.Name, tachi, expData);
    }

    static double DeltaVOf(ShipDesign d, FactionInfoDB info)
    {
        double thrust = 0, flow = 0, fuelKg = 0;
        foreach (var (comp, count) in d.Components)
        {
            if (comp.TryGetAttribute<Pulsar4X.Movement.NewtonionThrustAtb>(out var thr))
            {
                thrust += thr.FuelBurnRate * thr.ExhaustVelocity * count;
                if (thr.ExhaustVelocity > 0)
                    flow += (thr.FuelBurnRate * thr.ExhaustVelocity / thr.ExhaustVelocity) * count;
            }
            if (comp.TryGetAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var st) && st.StoreTypeID == ShipDesignLayout.FuelStoreTypeId)
                fuelKg += st.MaxVolume * count * 1000.0; // nominal 1 t/m3 if fuel type unspecified; use Methalox/RP1 density if available
        }
        if (flow <= 0 || fuelKg <= 0 || d.MassPerUnit <= 0) return 0;
        double ve = thrust / flow;
        return ve * Math.Log((d.MassPerUnit + fuelKg) / d.MassPerUnit);
    }

    static (double Share, int TotalHits, int EngineHits) EngineHitShare(ShipDesign design, Modding.ModDataStore data)
    {
        design.GetOrCreateLayout(data);
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var model = DesignModel3D.From(scene);
        var boxes = new List<(string Category, System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>();
        var shipMin = new System.Numerics.Vector3(float.MaxValue);
        var shipMax = new System.Numerics.Vector3(float.MinValue);
        foreach (var m in model.Modules)
        {
            if (m.Solids == null) continue;
            foreach (var s in m.Solids)
            {
                if (s.IsContents) continue;
                var z = s.Solid;
                var (ax, ac, up) = ZoneSolids.Frame(z);
                System.Numerics.Vector3 Along(Pulsar4X.Damage.Abstractions.Vec3d v, double sz)
                    => new System.Numerics.Vector3((float)Math.Abs(v.X), (float)Math.Abs(v.Y), (float)Math.Abs(v.Z)) * (float)(sz / 2);
                var half = Along(ax, z.LengthM) + Along(ac, z.WidthM) + Along(up, z.HeightM);
                var c = new System.Numerics.Vector3((float)z.CenterM.X, (float)z.CenterM.Y, (float)z.CenterM.Z);
                var mn = c - half; var mx = c + half;
                boxes.Add((m.Category, mn, mx));
                shipMin = System.Numerics.Vector3.Min(shipMin, mn);
                shipMax = System.Numerics.Vector3.Max(shipMax, mx);
            }
        }
        var center = (shipMin + shipMax) * 0.5f;
        float radius = (shipMax - shipMin).Length() * 0.55f;
        int total = 0, engine = 0;
        // 26 directions on the unit sphere (every non-zero (dx,dy,dz) in {-1,0,1}^3)
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
        for (int dz = -1; dz <= 1; dz++)
        {
            if (dx == 0 && dy == 0 && dz == 0) continue;
            var dir = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(dx, dy, dz));
            var refUp = MathF.Abs(dir.Z) < 0.9f ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitY;
            var u = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(refUp, dir));
            var v = System.Numerics.Vector3.Cross(dir, u);
            const int grid = 15;
            for (int iu = -grid; iu <= grid; iu++)
            for (int iv = -grid; iv <= grid; iv++)
            {
                var origin = center - dir * (radius * 2) + u * (radius * iu / grid) + v * (radius * iv / grid);
                float bestT = float.MaxValue;
                string? bestCat = null;
                foreach (var (cat, mn, mx) in boxes)
                {
                    if (RayBox(origin, dir, mn, mx, out float t) && t < bestT)
                    {
                        bestT = t;
                        bestCat = cat;
                    }
                }
                if (bestCat != null)
                {
                    total++;
                    if (bestCat == "Engine") engine++;
                }
            }
        }
        return (total > 0 ? (double)engine / total : 0, total, engine);
    }

    static bool RayBox(System.Numerics.Vector3 o, System.Numerics.Vector3 d, System.Numerics.Vector3 mn, System.Numerics.Vector3 mx, out float tHit)
    {
        tHit = 0;
        float tmin = float.NegativeInfinity, tmax = float.PositiveInfinity;
        for (int a = 0; a < 3; a++)
        {
            float oa = a == 0 ? o.X : a == 1 ? o.Y : o.Z;
            float da = a == 0 ? d.X : a == 1 ? d.Y : d.Z;
            float lo = a == 0 ? mn.X : a == 1 ? mn.Y : mn.Z;
            float hi = a == 0 ? mx.X : a == 1 ? mx.Y : mx.Z;
            if (MathF.Abs(da) < 1e-8f) { if (oa < lo || oa > hi) return false; }
            else
            {
                float t1 = (lo - oa) / da, t2 = (hi - oa) / da;
                if (t1 > t2) (t1, t2) = (t2, t1);
                tmin = MathF.Max(tmin, t1);
                tmax = MathF.Min(tmax, t2);
                if (tmin > tmax) return false;
            }
        }
        tHit = tmin >= 0 ? tmin : tmax;
        return tmax >= 0;
    }

    static void DesignerWithEngines(ShipDesign design, Modding.ModDataStore data, string path, int w, int h)
    {
        var replay = DesignModel3D.ReplayOf(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!));
        var size = new System.Numerics.Vector2(w, h);
        var pixels = new List<byte>();
        var views = new[] { ((Pulsar4X.Damage.Abstractions.ZoneSolid3D?)null, 0f), (Near(design, data, Bridges), 2.6f), (Near(design, data, Engines), 3.0f) };
        foreach (var (near, distance) in views)
        {
            var camera = new Pulsar4X.Client.XRayCamera();
            camera.Frame(replay.Model!);
            camera.SetView(60, 25);
            if (near is { } q)
            {
                camera.Target = new System.Numerics.Vector3((float)q.CenterM.X, (float)q.CenterM.Y, (float)q.CenterM.Z);
                camera.Distance = (float)(distance * Math.Max(q.LengthM, Math.Max(q.WidthM, q.HeightM)));
            }
            camera.Update(System.Numerics.Vector2.Zero, size);
            var xray = new Pulsar4X.Client.XRayRenderer();
            xray.Build(camera, replay, 0, new Pulsar4X.Client.XRayOptions { HullColour = Pulsar4X.Client.XRayHullColour.Plain, HullAlpha = 0.18f, ModuleAlpha = 1f, ShowCallouts = false });
            using var raster = new Pulsar4X.Client.XRayRaster();
            raster.Paint(xray, System.Numerics.Vector2.Zero, size, Pulsar4X.Client.XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1));
            pixels.AddRange(Enumerable.Range(0, w * h).SelectMany(i => BitConverter.GetBytes(raster.PixelAt(i % w, i / w) | 0xFF000000)));
        }
        ShipTexturePreviews.SavePixels(path, pixels.ToArray(), w, views.Length * h);
    }

    /// <summary>R5 diagnostic: where the Freighter's Command Room sits against the hull.</summary>
    [Test, Explicit]
    public void DumpR5Dorsal()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        var dorsal = new ShipDesign(info, "Freighter dorsal", stock.Components, stock.Armor);
        dorsal.GetOrCreateLayout(data);
        string bridgeSlot = dorsal.Layout!.Slots.First(s => dorsal.Components.Any(c => c.design.UniqueID == s.ComponentDesignId && c.design.TemplateID == "ship-command")).SlotId;
        ShipDesignLayout.SetSpineMount(dorsal, bridgeSlot, Ships.Layout.SpineMount.Dorsal, data);
        foreach (var d in new[] { stock, dorsal })
        {
            var layout = d.GetOrCreateLayout(data);
            var scene = ShipSceneBuilder.BuildForDesign(d, data)!;
            var hull = scene.Hull!;
            foreach (var s in layout.Slots)
            {
                var comp = d.Components.FirstOrDefault(c => c.design.UniqueID == s.ComponentDesignId).design;
                if (comp == null || !(comp.TemplateID ?? "").StartsWith("ship-command")) continue;
                TestContext.Out.WriteLine($"D|{d.Name}|spine={s.OnSpine}/{s.Spine}|side={s.Side}|rect=({s.RectM.MinX:F2},{s.RectM.MinY:F2})-({s.RectM.MaxX:F2},{s.RectM.MaxY:F2})|z={s.ZM:F2}|h={s.HeightM:F2}");
                foreach (var v in scene.Geometry3D.Modules.Where(v => v.SlotId == s.SlotId && v.Solid != null))
                {
                    var z = v.Solid!;
                    double worst = double.NegativeInfinity;
                    foreach (var pt in HullPokeThrough.Points(z))
                        worst = Math.Max(worst, HullPokeThrough.Outside(hull, pt));
                    TestContext.Out.WriteLine($"D|{v.ZoneId}|c=({z.CenterM.X:F2},{z.CenterM.Y:F2},{z.CenterM.Z:F2})|lwh=({z.LengthM:F2},{z.WidthM:F2},{z.HeightM:F2})|outside={worst:F2}");
                }
                foreach (var st in hull.Stations.Where(st => st.XM >= s.RectM.MinX - 2 && st.XM <= s.RectM.MaxX + 2))
                    TestContext.Out.WriteLine($"D|st x={st.XM:F2}|hw={st.HalfWidthM:F2}|hh={st.HalfHeightM:F2}");
                for (int i = 0; i < hull.Stations.Count; i++)
                {
                    if (hull.Stations[i].XM < s.RectM.MinX - 2 || hull.Stations[i].XM > s.RectM.MaxX + 2) continue;
                    var top = HullSection.Point(hull, i, Math.PI / 2);
                    var bot = HullSection.Point(hull, i, 3 * Math.PI / 2);
                    var side = HullSection.Point(hull, i, 0);
                    TestContext.Out.WriteLine($"D|top x={hull.Stations[i].XM:F2}|top=({top.Y:F2},{top.Z:F2})|bot=({bot.Y:F2},{bot.Z:F2})|port=({side.Y:F2},{side.Z:F2})|mould={(hull.Mould == null ? "none" : hull.Mould[i].Min().ToString("F2"))}");
                }
            }
        }
    }

    public void DumpR5Bridge()
    {
        foreach (var scenario in new[] { "Pulsar4x.Scenario.WarpTechStart", "Pulsar4x.Scenario.ExpanseFlashpoint" })
        {
            var created = GameSetup.NewFromScenario("Data", scenario, 12345);
            var data = created.Game.StartingGameData;
            var info = created.Faction.Blob<FactionInfoDB>();
            foreach (var d in info.ShipDesigns.Values.Where(d => d.IsValid && !d.Station).OrderBy(d => d.Name))
            {
                var layout = d.GetOrCreateLayout(data);
                var scene = ShipSceneBuilder.BuildForDesign(d, data)!;
                var hull = scene.Hull;
                foreach (var s in layout.Slots)
                {
                    var comp = d.Components.FirstOrDefault(c => c.design.UniqueID == s.ComponentDesignId).design;
                    if (comp == null || !(comp.TemplateID ?? "").StartsWith("ship-command")) continue;
                    TestContext.Out.WriteLine($"R5|{d.Name}|{comp.TemplateID}|slot={s.SlotId}|side={s.Side}|spine={s.OnSpine}/{s.Spine}|rect=({s.RectM.MinX:F2},{s.RectM.MinY:F2})-({s.RectM.MaxX:F2},{s.RectM.MaxY:F2})|z={s.ZM:F2}|h={s.HeightM:F2}");
                    if (hull != null)
                    {
                        TestContext.Out.WriteLine($"R5H|{d.Name}|hullX={hull.Stations[0].XM:F2}..{hull.Stations[^1].XM:F2}|stations={hull.Stations.Count}");
                        foreach (var st in hull.Stations.Where(st => st.XM >= s.RectM.MinX - 6 && st.XM <= s.RectM.MaxX + 6))
                            TestContext.Out.WriteLine($"R5S|{d.Name}|x={st.XM:F2}|hw={st.HalfWidthM:F2}|hh={st.HalfHeightM:F2}");
                    }
                    foreach (var v in scene.Geometry3D.Modules)
                        if (v.SlotId == s.SlotId && v.Solid != null && hull != null)
                        {
                            double worst = double.NegativeInfinity; Pulsar4X.Damage.Abstractions.Vec3d wat = default;
                            foreach (var pt in HullPokeThrough.Points(v.Solid))
                            {
                                double dd = HullPokeThrough.Outside(hull, pt);
                                if (dd > worst) { worst = dd; wat = pt; }
                            }
                            TestContext.Out.WriteLine($"R5P|{d.Name}|{v.ZoneId}|outside={worst:F2}|at=({wat.X:F2},{wat.Y:F2},{wat.Z:F2})");
                        }
                    if (d.Name == "Freighter" && hull != null)
                    {
                        var model = DesignModel3D.From(scene);
                        var hp = model.Plates.Where(pl => pl.Name == "hull" || pl.Name == DesignModel3D.DoorPlateName).ToList();
                        TestContext.Out.WriteLine($"R5M|plates={model.Plates.Count}|hullplates={hp.Count}|names={string.Join(",", model.Plates.Select(pl => pl.Name).Distinct())}");
                        var xs = hp.SelectMany(pl => new[] { model.Vertices[pl.A].X, model.Vertices[pl.B].X, model.Vertices[pl.C].X }).ToList();
                        TestContext.Out.WriteLine($"R5M|hull plate X {xs.Min():F2}..{xs.Max():F2}");
                        foreach (var g in hp.SelectMany(pl => new[] { pl.A, pl.B, pl.C }).Distinct().Select(i => model.Vertices[i]).Where(v => v.X > 45).GroupBy(v => Math.Round(v.X, 2)).OrderBy(g => g.Key))
                            TestContext.Out.WriteLine($"R5M|x={g.Key:F2}|maxY={g.Max(v => Math.Abs(v.Y)):F2}|maxZ={g.Max(v => Math.Abs(v.Z)):F2}|n={g.Count()}");
                        foreach (var v in scene.Geometry3D.Modules.Where(v => v.Solid != null && v.Solid.ZoneId is "pressure-hull" or "observation-deck" or "bridge"))
                        {
                            var z = v.Solid!;
                            TestContext.Out.WriteLine($"R5Z|{v.SlotId}|{z.ZoneId}|c=({z.CenterM.X:F2},{z.CenterM.Y:F2},{z.CenterM.Z:F2})|L={z.LengthM:F2}|W={z.WidthM:F2}|H={z.HeightM:F2}|axis=({z.AxisM.X:F2},{z.AxisM.Y:F2},{z.AxisM.Z:F2})");
                        }
                        foreach (double x in new[] { 53.0, 54.5, 55.6, 56.8, 57.5, 58.5 })
                        {
                            var (hw, hh) = ShipSceneBuilder.HullHalvesAt(hull, x);
                            var top = HullSection.Point(hull, hull.Stations.Select((s, i) => (s, i)).OrderBy(t => Math.Abs(t.s.XM - x)).First().i, Math.PI / 2);
                            TestContext.Out.WriteLine($"R5T|x={x:F2}|hw={hw:F2}|hh={hh:F2}|top=({top.Y:F2},{top.Z:F2})");
                        }
                        TestContext.Out.WriteLine($"R5M|armour thickness={d.Armor.thickness}|type={d.Armor.type?.Name}");
                    }
                    if (hull != null)
                    {
                        var ob = layout.ArmorOutlineM.Bounds;
                        TestContext.Out.WriteLine($"R5O|{d.Name}|outlineX={ob.MinX:F2}..{ob.MaxX:F2}|outlineY={ob.MinY:F2}..{ob.MaxY:F2}");
                    }
                    foreach (var v in scene.Geometry3D.Modules)
                        if (v.SlotId == s.SlotId && v.Solid != null)
                            TestContext.Out.WriteLine($"R5V|{d.Name}|{v.ZoneId}|c=({v.Solid.CenterM.X:F2},{v.Solid.CenterM.Y:F2},{v.Solid.CenterM.Z:F2})|lwh=({v.Solid.LengthM:F2},{v.Solid.WidthM:F2},{v.Solid.HeightM:F2})");
                }
            }
        }
    }
}
