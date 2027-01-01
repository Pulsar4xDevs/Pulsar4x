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
}
