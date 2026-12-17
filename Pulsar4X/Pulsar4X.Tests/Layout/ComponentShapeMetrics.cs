using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job component-shapes: a report, not a check. For every stock design of the Warp Tech start and the Expanse Flashpoint, the hull's
/// length, beam and diameter and, for every part, the box its solids fill in 3D in its own frame (length, width, height), how tall it
/// stands against its width, and how far that box is from the part's own proportions. Written to the file METRICS_OUT names (else
/// the test output). Run by hand: dotnet test --filter ComponentShapeMetrics.
/// </summary>
[TestFixture, Explicit("a report for the component-shapes job")]
[NonParallelizable]
public class ComponentShapeMetrics
{
    int _parts, _tall, _stretched;

    [Test]
    public void Report()
    {
        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.AppendLine("scenario|design|hullL|hullBeam|hullD|parts|tall(H>1.3 x beam-wise width)|stretched(>1.3 off own L:W:H)|tall parts");

        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        created.game.Settings.EnforceSingleThread = true;
        var info = created.faction.GetDataBlob<FactionInfoDB>();
        Dump("warp-tech", info.ShipDesigns.Values, created.game.StartingGameData, text, inv);

        var expanse = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        expanse.Game.Settings.EnforceSingleThread = true;
        var designs = expanse.Game.Factions.Values.SelectMany(f => f.GetDataBlob<FactionInfoDB>().ShipDesigns.Values)
            .Where(d => d.Name.Contains("-class")).GroupBy(d => d.Name).Select(g => g.First());
        Dump("expanse", designs, expanse.Game.StartingGameData, text, inv);

        text.AppendLine(string.Format(inv, "TOTAL|parts {0}|tall {1}|stretched {2}", _parts, _tall, _stretched));
        string? path = Environment.GetEnvironmentVariable("METRICS_OUT");
        if (!string.IsNullOrEmpty(path))
            File.WriteAllText(path, text.ToString());
        TestContext.Out.Write(text.ToString());
    }

    void Dump(string scenario, IEnumerable<ShipDesign> designs, ModDataStore data, StringBuilder text, IFormatProvider inv)
    {
        foreach (var design in designs.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data);
            if (scene == null)
                continue;
            var layout = design.Layout!;
            var names = ShipDesignLayout.SlotNames(design);
            var tall = new List<string>();
            int parts = 0, stretched = 0;
            foreach (var group in scene.Geometry3D!.Modules.Where(v => v.ZoneId is not ("warp-ring" or "warp-spoke") && !ShipSupports.IsSupportSlot(v.SlotId))
                         .GroupBy(v => v.SlotId))
            {
                var placement = layout.Find(group.Key);
                if (placement == null)
                    continue;
                parts++;
                var own = group.ToList();
                double x = own.Max(v => v.CenterM.X + v.HalfExtentsM.X) - own.Min(v => v.CenterM.X - v.HalfExtentsM.X);
                double y = own.Max(v => v.CenterM.Y + v.HalfExtentsM.Y) - own.Min(v => v.CenterM.Y - v.HalfExtentsM.Y);
                double h = own.Max(v => v.CenterM.Z + v.HalfExtentsM.Z) - own.Min(v => v.CenterM.Z - v.HalfExtentsM.Z);
                var (l, w) = placement.RotationDeg is 90 or 270 ? (y, x) : (x, y);
                var part = design.Components.First(c => c.design.UniqueID == placement.ComponentDesignId).design;
                var (ol, ow, oh) = OwnProportions(part, data);
                double[] ratio = { l / ol, w / ow, h / oh };
                double stretch = ratio.Max() / Math.Max(1e-9, ratio.Min());
                if (stretch > 1.3)
                    stretched++;
                if (h > 1.3 * y)
                    tall.Add(string.Format(inv, "{0} {1:0.00}x{2:0.00}x{3:0.00}", names.GetValueOrDefault(group.Key, group.Key), l, w, h));
            }
            _parts += parts;
            _tall += tall.Count;
            _stretched += stretched;
            var model = DesignModel3D.From(scene);
            text.AppendLine(string.Format(inv, "{0}|{1}|{2:0.00}|{3:0.00}|{4:0.00}|{5}|{6}|{7}|{8}", scenario, design.Name, model.LengthM, model.BeamM,
                model.HeightM, parts, tall.Count, stretched, string.Join("; ", tall)));
        }
    }

    /// <summary>The part's own length : width : height, the template's plan aspect and as tall as wide.</summary>
    static (double L, double W, double H) OwnProportions(ComponentDesign part, ModDataStore data)
    {
        var shape = ShipDesignLayout.ShapeOf(part, data);
        double aspect = shape.Envelope.Aspect > 0 ? shape.Envelope.Aspect : 1;
        return (aspect, 1, 1);
    }
}
