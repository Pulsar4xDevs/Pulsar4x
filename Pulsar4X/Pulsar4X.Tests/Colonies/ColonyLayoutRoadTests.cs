using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid.PlanetImpact;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Colonies;

/// <summary>The roads of a colony layout: they reach every lot, keep off the buildings, and cross a river on bridges.</summary>
[TestFixture]
[NonParallelizable]
public class ColonyLayoutRoadTests
{
    Game _game = null!;
    Entity _colony = null!;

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
        var faction = created.Value.faction;
        _colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == faction.Id)
            .OrderByDescending(c => c.Blob<ComponentInstancesDB>().AllComponents.Count).First();
    }

    ComponentInstancesDB Instances => _colony.Blob<ComponentInstancesDB>();

    List<ComponentDesign> Designs => Instances.ComponentsByDesign.Where(kv => kv.Value.Count > 0)
        .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value[0].Design).ToList();

    /// <summary>A new set of installations: <paramref name="count"/> of each design.</summary>
    static ComponentInstancesDB Made(IEnumerable<ComponentDesign> designs, int count) => Made(designs, _ => count);

    static ComponentInstancesDB Made(IEnumerable<ComponentDesign> designs, Func<ComponentDesign, int> count)
    {
        var db = new ComponentInstancesDB();
        foreach (var design in designs)
            db.ComponentsByDesign[design.UniqueID] = Enumerable.Range(0, count(design)).Select(_ => new ComponentInstance(design)).ToList();
        return db;
    }

    const double Tol = 1e-6;

    static bool Touch(RectM a, RectM b) => a.DistanceTo(b) <= Tol;

    /// <summary>The lots that a road joined to the first road reaches, by index.</summary>
    static HashSet<int> LotsReached(ColonyLayout layout)
    {
        var roads = layout.RoadsOrEmpty;
        var reached = new HashSet<int> { 0 };
        var queue = new Queue<int>(reached);
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            for (int i = 0; i < roads.Count; i++)
                if (!reached.Contains(i) && Touch(roads[at].RectM, roads[i].RectM) && SharedEdge(roads[at].RectM, roads[i].RectM))
                {
                    reached.Add(i);
                    queue.Enqueue(i);
                }
        }
        var lots = new HashSet<int>();
        for (int l = 0; l < layout.Lots.Count; l++)
            if (reached.Any(r => Touch(roads[r].RectM, layout.Lots[l].RectM) && SharedEdge(roads[r].RectM, layout.Lots[l].RectM)))
                lots.Add(l);
        return lots;
    }

    /// <summary>True when the two share more than a corner: a road joins another along a piece of its edge.</summary>
    static bool SharedEdge(RectM a, RectM b)
    {
        double dx = Math.Min(a.MaxX, b.MaxX) - Math.Max(a.MinX, b.MinX);
        double dy = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
        return dx > Tol || dy > Tol;
    }

    static void AssertRoadsSound(ColonyLayout layout, string of)
    {
        Assert.That(layout.RoadsOrEmpty, Is.Not.Empty, of);
        Assert.That(LotsReached(layout), Has.Count.EqualTo(layout.Lots.Count), $"{of}: every lot is on the road");
        foreach (var road in layout.RoadsOrEmpty)
            foreach (var lot in layout.Lots)
            {
                Assert.That(road.RectM.OverlapArea(lot.RectM), Is.EqualTo(0).Within(Tol), $"{of}: a road through {lot.Design.Name}");
                foreach (var cell in lot.Cells)
                    Assert.That(road.RectM.OverlapArea(cell.RectM), Is.EqualTo(0).Within(Tol), $"{of}: a road through a {lot.Design.Name}");
            }
        if (layout.RiverM is { } river)
        {
            foreach (var road in layout.RoadsOrEmpty)
                Assert.That(road.Bridge, Is.EqualTo(road.RectM.OverlapArea(river) > Tol), $"{of}: a bridge where, and only where, a road crosses the river");
            foreach (var lot in layout.Lots)
                Assert.That(lot.RectM.OverlapArea(river), Is.EqualTo(0).Within(Tol), $"{of}: {lot.Design.Name} stands in the river");
        }
        else
            Assert.That(layout.RoadsOrEmpty.Any(r => r.Bridge), Is.False, $"{of}: no river, no bridge");
    }

    [Test]
    public void Roads_ReachEveryLot_AndCrossNoBuilding()
    {
        AssertRoadsSound(ColonyLayoutBuilder.Build(Instances, _game.StartingGameData), "the colony");
        AssertRoadsSound(ColonyLayoutBuilder.Build(Made(Designs.Take(1), 1), _game.StartingGameData), "one lot");
        AssertRoadsSound(ColonyLayoutBuilder.Build(Made(Designs, 40), _game.StartingGameData), "a large colony");
    }

    [Test]
    public void ARiver_IsCrossedOnBridges_AndKeptFreeOfLots()
    {
        var plain = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        foreach (double share in new[] { 0.0, 0.3, 0.5 })
        {
            var layout = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData, new ColonyRiver(share * plain.LengthM, 25));
            Assert.That(layout.RiverM, Is.Not.Null);
            Assert.That(layout.RoadsOrEmpty.Count(r => r.Bridge), Is.GreaterThan(0), $"at {share:P0}: the streets cross the river");
            AssertRoadsSound(layout, $"river at {share:P0}");
        }
    }

    [Test]
    public void Layout_IsTheSameEveryTime_AndShiftsLotsAcrossTheirShelf()
    {
        var layout = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        var again = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        Assert.That(again.Lots.Select(l => l.RectM), Is.EqualTo(layout.Lots.Select(l => l.RectM)));
        Assert.That(again.RoadsOrEmpty, Is.EqualTo(layout.RoadsOrEmpty));
        Assert.That(layout.Lots.Select(l => Math.Round(l.RectM.MinY, 6)).Distinct().Count(),
            Is.GreaterThan(layout.Lots.GroupBy(l => l.RectM.MinY < 0).Count()), "lots do not all stand on a line");
    }

    [Test]
    public void MoreOfADesign_LeavesTheOtherLotsInTheirPlaces()
    {
        // The last lot laid out is the narrowest; one more of it keeps it the narrowest, so the lots before it keep their places.
        var before = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        var designs = Designs;
        var last = before.Lots[^1].Design;
        var counts = Instances.ComponentsByDesign.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value.Count);
        var after = ColonyLayoutBuilder.Build(Made(designs, d => counts[d.UniqueID] + (d == last ? 1 : 0)), _game.StartingGameData);
        Assume.That(after.Lots[^1].Design, Is.SameAs(last));
        Assume.That((after.LengthM, after.WidthM), Is.EqualTo((before.LengthM, before.WidthM)));
        for (int i = 0; i < before.Lots.Count - 1; i++)
            Assert.That(after.Lots[i].RectM, Is.EqualTo(before.Lots[i].RectM), before.Lots[i].Design.Name);
    }

    [Test]
    public void TheAssaultMap_StandsItsRoomsOnTheLayoutsLots()
    {
        var layout = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        var map = InteriorMaps.OfColony(_colony, default);
        Assert.That(map.Rooms, Is.Not.Empty);
        foreach (var room in map.Rooms)
        {
            var lot = layout.LotOf(room.SlotId);
            Assert.That(lot, Is.Not.Null, room.Name);
            if (layout.Lots.Count <= _game.GroundCombat.Rules.Interior!.ColonyMostRooms)
                Assert.That((room.CentreM.X, room.CentreM.Y), Is.EqualTo((lot!.RectM.Centre.X, lot.RectM.Centre.Y)).Within(Tol), room.Name);
        }
    }

    // ----- pictures -----

    static readonly string Shots = "/workspace/pulsar4x-team/scratch/burn-20261231/screenshots";

    [Test, Explicit("Writes preview pictures")]
    public void Previews()
    {
        Directory.CreateDirectory(Shots);
        var designs = Designs;
        var colony = ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);
        Draw(ColonyLayoutBuilder.Build(Made(designs.Take(3), 2), _game.StartingGameData), "item64-colony-small.png");
        Draw(colony, "item64-colony-medium.png");
        Draw(ColonyLayoutBuilder.Build(Made(designs, 30), _game.StartingGameData), "item64-colony-large.png");
        Draw(ColonyLayoutBuilder.Build(Instances, _game.StartingGameData, new ColonyRiver(0.4 * colony.LengthM, 30)), "item64-colony-river.png");
    }

    static void Draw(ColonyLayout layout, string name)
    {
        const int w = 1600;
        double margin = 0.04 * layout.LengthM;
        double scale = w / (layout.LengthM + 2 * margin);
        int h = (int)Math.Ceiling((layout.WidthM + 2 * margin) * scale);
        var pic = new PlanetImpactPicture(w, h);
        void Fill(RectM r, (byte R, byte G, byte B) c, double inset = 0)
        {
            int x0 = (int)((r.MinX + layout.LengthM / 2 + margin) * scale + inset), x1 = (int)((r.MaxX + layout.LengthM / 2 + margin) * scale - inset);
            int y0 = (int)((layout.WidthM / 2 + margin - r.MaxY) * scale + inset), y1 = (int)((layout.WidthM / 2 + margin - r.MinY) * scale - inset);
            for (int y = Math.Max(0, y0); y < Math.Min(h, y1); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(w, x1); x++)
                {
                    int i = (y * w + x) * 3;
                    (pic.Rgb[i], pic.Rgb[i + 1], pic.Rgb[i + 2]) = c;
                }
        }
        Fill(RectM.FromMinMax(-layout.LengthM, -layout.WidthM, layout.LengthM, layout.WidthM), (96, 108, 70));
        if (layout.RiverM is { } river)
            Fill(river.Expanded(margin) with { Length = river.Length }, (52, 104, 146));
        foreach (var road in layout.RoadsOrEmpty)
        {
            if (road.Bridge)
            {
                Fill(road.RectM, (30, 30, 34));
                Fill(road.RectM, (210, 204, 190), Math.Max(1, 0.12 * road.RectM.Width * scale));
            }
            else
                Fill(road.RectM, (112, 104, 92));
        }
        foreach (var lot in layout.Lots)
        {
            var (r, g, b) = lot.Kind switch
            {
                "spaceport" => (60, 70, 92),
                "habitat" => (150, 140, 110),
                "mine" => (110, 80, 60),
                _ => (120 + lot.Kind.Length * 11 % 80, 100 + lot.Kind.Length * 7 % 60, 140),
            };
            Fill(lot.RectM, (40, 40, 40));
            foreach (var cell in lot.Cells)
                Fill(cell.RectM, ((byte)r, (byte)g, (byte)b), 0.5);
        }
        pic.WritePng(Path.Combine(Shots, name));
        TestContext.Out.WriteLine($"{name}: {layout.Lots.Count} lots, {layout.RoadsOrEmpty.Count} roads, {layout.RoadsOrEmpty.Count(r => r.Bridge)} bridges, {layout.LengthM:0} x {layout.WidthM:0} m");
    }
}
