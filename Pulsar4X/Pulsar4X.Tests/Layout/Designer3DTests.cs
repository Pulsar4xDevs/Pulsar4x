using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job designer-3d: the designers' view-only 3D views, the placement snap buttons, radial stacking, structural supports, the
/// warp ring, weapon placement and the EMaser sphere, on the Warp Tech start's stock designs.
/// </summary>
[TestFixture]
[NonParallelizable]
public class Designer3DTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _store = _game.StartingGameData;
        _info = _faction.GetDataBlob<FactionInfoDB>();
    }

    ShipDesign Stock(string name) => _info.ShipDesigns.Values.Single(d => d.Name == name);

    /// <summary>Item 4: a design's scene, before any ship is built, becomes a 3D model: a lofted hull and each part as its solids.</summary>
    [TestCase("Tanker")]
    [TestCase("Sanctum Adroit Gunship")]
    public void ADesign_BecomesA3DModel_HullAndEveryPartsSolids(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store);
        Assert.That(scene, Is.Not.Null);
        var model = DesignModel3D.From(scene!);
        var slots = design.GetOrCreateLayout(_store)!.Slots.Select(s => s.SlotId).ToHashSet();
        Assert.That(model.Modules.Select(m => m.SlotId).ToHashSet(), Is.SupersetOf(slots), "every laid-out part is in the model");
        Assert.That(model.Modules.Where(m => slots.Contains(m.SlotId)).All(m => m.Solids is { Count: > 0 }), Is.True, "each part is drawn as its own solids");
        Assert.That(model.Plates, Has.Count.GreaterThan(32), "the hull is lofted");
        Assert.That(model.Plates.All(p => p.A < model.Vertices.Count && p.B < model.Vertices.Count && p.C < model.Vertices.Count), Is.True);
        var (min, max) = XRayRenderer.Bounds(model);
        Assert.That(max.X - min.X, Is.EqualTo(model.LengthM).Within(model.LengthM * 0.25 + 1), "the model is the ship's length");
        // Outward normals: a broadside plate's normal points away from the centreline.
        var plate = model.Plates.First(p => p.Zone == "Broadside");
        var a = model.Vertices[plate.A];
        Assert.That(plate.Normal.Y * a.Y + plate.Normal.Z * a.Z, Is.GreaterThan(0), "the hull's normals point out");
    }
}
