using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// The colony layout built from a colony's installed facilities, the damage scene made from it, the colony window's view of
/// it, and the Component Designer's ground footprint of a facility.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ColonyLayoutTests
{
    Game _game = null!;
    Entity _faction = null!;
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
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == _faction.Id)
            .OrderByDescending(c => (c.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Count).First();
    }

    ComponentInstancesDB Instances => _colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB) ? colonyComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB));

    ColonyLayout Layout() => ColonyLayoutBuilder.Build(Instances, _game.StartingGameData);

    static bool Inside(Pulsar4X.Ships.Layout.RectM inner, Pulsar4X.Ships.Layout.RectM outer, double tol = 1e-6)
        => inner.MinX >= outer.MinX - tol && inner.MaxX <= outer.MaxX + tol && inner.MinY >= outer.MinY - tol && inner.MaxY <= outer.MaxY + tol;

    [Test]
    public void Layout_HasALotPerDesign_EveryInstallationOnce_LotsApart_InsideTheStrip()
    {
        var layout = Layout();
        var byDesign = Instances.ComponentsByDesign.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.That(byDesign, Has.Count.GreaterThanOrEqualTo(3), "the quickstart colony has several kinds of installation");
        Assert.That(layout.Lots.Select(l => l.Design.UniqueID), Is.EquivalentTo(byDesign.Keys));

        var strip = new Pulsar4X.Ships.Layout.RectM(0, 0, layout.LengthM, layout.WidthM);
        foreach (var lot in layout.Lots)
        {
            Assert.That(lot.Count, Is.EqualTo(byDesign[lot.Design.UniqueID].Count));
            Assert.That(lot.Cells, Has.Count.EqualTo(Math.Min(lot.Count, ColonyLayoutBuilder.MaxCellsPerLot)));
            Assert.That(lot.Cells.SelectMany(c => c.SlotIds), Is.EquivalentTo(byDesign[lot.Design.UniqueID].Select(i => i.SlotId)));
            Assert.That(Inside(lot.RectM, strip), lot.Design.Name);
            foreach (var cell in lot.Cells)
            {
                Assert.That(Inside(cell.RectM, lot.RectM), lot.Design.Name);
                Assert.That(cell.RectM.Length, Is.EqualTo(lot.Footprint.LengthM).Within(1e-9));
            }
        }
        for (int i = 0; i < layout.Lots.Count; i++)
            for (int j = i + 1; j < layout.Lots.Count; j++)
                Assert.That(layout.Lots[i].RectM.OverlapArea(layout.Lots[j].RectM), Is.EqualTo(0).Within(1e-6),
                    $"{layout.Lots[i].Design.Name} overlaps {layout.Lots[j].Design.Name}");

        var again = Layout();
        Assert.That(again.Lots.Select(l => l.RectM), Is.EqualTo(layout.Lots.Select(l => l.RectM)), "deterministic");
    }

    [Test]
    public void Shipyards_AreListedRightAfterTheSpaceport()
    {
        // Where a shipyard stands beside the spaceport is the spaceport complex's rule now (ColonyComplexTests); the hard-coded yard lane is
        // retired. The listing order stays, as ShipBuildScene.YardOf still reads it until slice 5 moves launches to stored positions.
        var layout = Layout();
        var spaceport = layout.Lots.SingleOrDefault(l => l.Kind == "spaceport");
        var yards = layout.Lots.Where(l => l != spaceport && ColonyLayoutBuilder.IsShipyard(l.Design)).ToList();
        Assert.That(spaceport, Is.Not.Null, "the quickstart colony has a spaceport");
        Assert.That(yards, Is.Not.Empty, "the quickstart colony has a shipyard");

        int at = layout.Lots.ToList().IndexOf(spaceport!);
        for (int k = 0; k < yards.Count; k++)
            Assert.That(layout.Lots[at + 1 + k], Is.SameAs(yards[k]), "shipyards follow the spaceport");
    }

    [Test]
    public void GroundInstallations_GetTheirSiteKindAndGroundArea()
    {
        var layout = Layout();
        var shaped = layout.Lots.Where(l => l.Shape.Site != null).ToList();
        Assert.That(shaped, Is.Not.Empty);
        foreach (var lot in shaped)
        {
            Assert.That(lot.Kind, Is.EqualTo(lot.Shape.Site!.Kind));
            Assert.That(lot.Footprint.HeightM, Is.EqualTo(lot.Shape.Site.HeightM));
            if (lot.Shape.Site.AreaProperty is { } property && lot.Design.DisplayProperties.TryGetValue(property, out double area))
                Assert.That(lot.Footprint.AreaM2, Is.EqualTo(area).Within(area * 1e-9), lot.Design.Name);
        }
    }

    [Test]
    public void ManyInstallations_AreDealtOverAtMost36Cells()
    {
        var entity = Entity.Create();
        _colony.Manager!.AddEntity(entity, new[] { new ComponentInstancesDB() });
        var design = Instances.ComponentsByDesign.Values.First(l => l.Count > 0)[0].Design;
        entity.AddComponent(design, 100);
        if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var entityComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var layout = ColonyLayoutBuilder.Build(entityComponentInstancesDB, _game.StartingGameData);
        var lot = layout.Lots.Single();
        Assert.That(lot.Count, Is.EqualTo(100));
        Assert.That(lot.Cells, Has.Count.EqualTo(ColonyLayoutBuilder.MaxCellsPerLot));
        Assert.That(lot.Cells.Sum(c => c.SlotIds.Count), Is.EqualTo(100));
        Assert.That(lot.Cells.SelectMany(c => c.SlotIds), Is.Unique);
        Assert.That(lot.Cells.Max(c => c.SlotIds.Count) - lot.Cells.Min(c => c.SlotIds.Count), Is.LessThanOrEqualTo(1), "dealt evenly");

        var cut = ColonySideCut.Of(layout);
        Assert.That(cut.Lots.Single().Cells, Has.Count.EqualTo(lot.Columns), "one column of the lot each");
        Assert.That(cut.Lots.Single().Cells.SelectMany(c => c.SlotIds), Is.EquivalentTo(lot.Cells.SelectMany(c => c.SlotIds)), "the columns stand for all 100");
        var scene = ColonySceneBuilder.Build(cut, _game.StartingGameData, null, "test");
        double expected = 100.0 * design.MassPerUnit;
        Assert.That(scene.Slices[0].Blocks.Where(b => !b.SlotId.StartsWith("ground.")).Sum(b => b.MassKg), Is.EqualTo(expected).Within(expected * 1e-9),
            "the columns weigh all 100");
    }

    [Test]
    public void Scene_IsTheSideCut_ColumnsInsideTheirLots_WeighingTheInstallations_OnDugGround()
    {
        var layout = Layout();
        var cut = ColonySideCut.Of(layout);
        var scene = ColonySceneBuilder.Build(_colony);
        var slice = scene.Slices.Single();
        Assert.That(slice.SliceId, Is.EqualTo(ColonySceneBuilder.SideSliceId));
        Assert.That(slice.WidthM, Is.EqualTo(cut.LengthM + 2 * ColonySceneBuilder.MarginM).Within(1e-9));
        Assert.That(cut.LengthM, Is.EqualTo(layout.Lots.Sum(l => l.RectM.Length) + (layout.Lots.Count - 1) * layout.RoadM).Within(1e-6), "one street, a road apart");
        Assert.That(cut.TopM, Is.EqualTo(cut.Lots.Max(l => l.Elevation.TopM)));
        Assert.That(cut.BottomM, Is.LessThan(0), "the mines dig into the ground");
        var keys = scene.Materials.Select(m => m.Key).ToHashSet();

        var columnOf = cut.Lots.SelectMany(l => l.Cells.Select(c => (Lot: l, Cell: c))).ToDictionary(x => x.Cell.SlotIds[0]);
        var ground = slice.Blocks.Where(b => b.SlotId is ColonySceneBuilder.RegolithSlot or ColonySceneBuilder.RockSlot).ToList();
        var buildings = slice.Blocks.Where(b => b.SlotId is not (ColonySceneBuilder.RegolithSlot or ColonySceneBuilder.RockSlot)).ToList();
        foreach (var block in buildings)
        {
            Assert.That(keys, Does.Contain(block.MaterialKey));
            Assert.That(columnOf.ContainsKey(block.SlotId), $"block of unknown slot {block.SlotId}");
            var (lot, cell) = columnOf[block.SlotId];
            double half = lot.Lot.Footprint.LengthM / 2;
            Assert.That(block.BoundsM.X, Is.GreaterThanOrEqualTo(cell.CentreX - half - 1e-6), block.SlotId);
            Assert.That(block.BoundsM.MaxX, Is.LessThanOrEqualTo(cell.CentreX + half + 1e-6), block.SlotId);
            Assert.That(block.BoundsM.MaxY, Is.LessThanOrEqualTo(lot.Elevation.TopM + 1e-6), block.SlotId);
            Assert.That(block.BoundsM.Y, Is.GreaterThanOrEqualTo(lot.Elevation.BottomM - 1e-6), block.SlotId);
        }
        // No building block overlaps the ground: pits and buried pieces are dug out of it.
        foreach (var g in ground)
            foreach (var b in buildings)
            {
                double ox = Math.Min(g.BoundsM.MaxX, b.BoundsM.MaxX) - Math.Max(g.BoundsM.X, b.BoundsM.X);
                double oy = Math.Min(g.BoundsM.MaxY, b.BoundsM.MaxY) - Math.Max(g.BoundsM.Y, b.BoundsM.Y);
                Assert.That(ox <= 1e-6 || oy <= 1e-6, Is.True, $"{b.SlotId} overlaps the ground");
            }
        Assert.That(ground.Max(g => g.BoundsM.MaxY), Is.EqualTo(0).Within(1e-9), "the ground's top is Y = 0");
        Assert.That(ground.Min(g => g.BoundsM.Y), Is.LessThanOrEqualTo(cut.BottomM - ColonySceneBuilder.RockUnderDigM + 1e-6));
        var mine = cut.Lots.First(l => l.Lot.Kind == "mine");
        var pitFloor = buildings.Where(b => b.SlotId == mine.Cells[0].SlotIds[0]).Min(b => b.BoundsM.Y);
        Assert.That(pitFloor, Is.LessThan(0), "the mine's pit floor is below the ground");
        Assert.That(ground.Any(g => g.BoundsM.X < mine.Cells[0].CentreX && g.BoundsM.MaxX > mine.Cells[0].CentreX && g.BoundsM.MaxY < -1e-6 && g.BoundsM.MaxY > pitFloor - 1e-6),
            Is.True, "under the pit the ground starts at the pit's floor");

        double installed = Instances.ComponentsByDesign.Values.Sum(l => l.Sum(i => (double)i.Design.MassPerUnit));
        double built = buildings.Where(b => !(b.Bond == BondKind.Loose && b.Contents is BlockContents.Cargo or BlockContents.Fuel)).Sum(b => b.MassKg);
        Assert.That(built, Is.EqualTo(installed).Within(installed * 1e-6), "structure weighs the installations");
        Assert.That(buildings.Any(b => b.Shape == BlockShape.RectangleShell), Is.True, "halls and tanks are hollow");

        Assert.That(scene.Geometry3D, Is.Not.Null);
        Assert.That(scene.Geometry3D!.Modules, Has.Count.EqualTo(buildings.Count));

        var again = ColonySceneBuilder.Build(_colony);
        Assert.That(again.SceneHash, Is.EqualTo(scene.SceneHash));
        Assert.That(again.Slices[0].Blocks, Is.EqualTo(slice.Blocks));
    }

    [Test]
    public void View_CarriesTheSideCut_AsTheSceneHasIt()
    {
        var layout = Layout();
        var cut = ColonySideCut.Of(layout);
        var side = ColonyLayoutViews.Of(layout).Side!;
        Assert.That(side.LengthM, Is.EqualTo(cut.LengthM));
        Assert.That((side.TopM, side.BottomM), Is.EqualTo((cut.TopM, cut.BottomM)));
        Assert.That(side.GroundDepthM, Is.EqualTo(ColonySceneBuilder.GroundDepthM(cut)));
        Assert.That(side.Lots.Select(l => l.Lot), Is.EqualTo(Enumerable.Range(0, layout.Lots.Count)), "each side lot names its plan lot");
        for (int i = 0; i < cut.Lots.Count; i++)
        {
            Assert.That(side.Lots[i].Cells.Select(c => (c.CentreX, c.Units)), Is.EqualTo(cut.Lots[i].Cells.Select(c => (c.CentreX, c.SlotIds.Count))));
            Assert.That(side.Lots[i].Pieces, Has.Count.EqualTo(cut.Lots[i].Elevation.Pieces.Count));
            Assert.That(side.Lots[i].Cuts, Has.Count.EqualTo(cut.Lots[i].Elevation.Cuts.Count));
        }
    }

    [Test]
    public void View_CarriesEveryLotAndItsZones_AndTheSignatureFollowsTheCounts()
    {
        var layout = Layout();
        var view = ColonyLayoutViews.Of(layout);
        Assert.That(view.Lots, Has.Count.EqualTo(layout.Lots.Count));
        for (int i = 0; i < layout.Lots.Count; i++)
        {
            var lot = view.Lots[i];
            Assert.That(lot.Zones, Has.Count.EqualTo(layout.Lots[i].Shape.Zones.Count));
            Assert.That(lot.Cells.Sum(c => c.Units), Is.EqualTo(lot.Count));
            Assert.That(lot.Zones.Where(z => z.MassShare > 0).Sum(z => z.MassShare), Is.EqualTo(1).Within(1e-9), lot.Name);
            foreach (var zone in lot.Zones)
            {
                Assert.That(zone.MinX, Is.GreaterThanOrEqualTo(-lot.CellLengthM / 2 - 1e-6), lot.Name + "." + zone.Id);
                Assert.That(zone.MaxY, Is.LessThanOrEqualTo(lot.CellWidthM / 2 + 1e-6), lot.Name + "." + zone.Id);
            }
            var hit = ColonyLayoutMath.HitTest(view, lot.Cells[0].CentreX, lot.Cells[0].CentreY);
            Assert.That(hit, Is.Not.Null);
            Assert.That(hit!.Value.Lot, Is.SameAs(lot));
            Assert.That(ColonyLayoutMath.Tooltip(hit.Value), Does.StartWith(lot.Name));
        }

        var entity = Entity.Create();
        _colony.Manager!.AddEntity(entity, new[] { new ComponentInstancesDB() });
        var design = layout.Lots[0].Design;
        entity.AddComponent(design, 1);
        if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var db)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        string one = ColonyLayoutViews.Signature(db);
        entity.AddComponent(design, 1);
        Assert.That(ColonyLayoutViews.Signature(db), Is.Not.EqualTo(one));
    }

    [Test]
    public void Projector_SendsTheLayoutToTheOwnerOnly()
    {
        var projector = new GameProjector(_game);
        var view = projector.ProjectEntity(_colony, _faction.Id).GetView<ColonyLayoutView>();
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Lots.Sum(l => l.Count), Is.EqualTo(Instances.AllComponents.Count));
        Assert.That(projector.ProjectEntity(_colony, _faction.Id).GetView<ColonyLayoutView>(), Is.SameAs(view), "cached while nothing changes");
        foreach (int rival in _game.Factions.Keys.Where(id => id != _faction.Id))
            Assert.That(projector.ProjectEntity(_colony, rival).HasView<ColonyLayoutView>(), Is.False);
    }

    /// <summary>
    /// Item 64 round 3, slices 8 and 9: the generated colony's stock facilities go into their complexes, and in multiplayer only its owner
    /// gets the saved layout with its reserved outlines, growth corridors and approach zones; a second player's client gets none of it.
    /// </summary>
    [Test]
    public void TheSavedLayout_FillsTheStockComplexes_AndItsReservedOutlinesGoToTheOwnerOnly()
    {
        var second = FactionFactory.CreateBasicFaction(_game, "Second Player", "SP", 0);
        var layout = ColonyLayouts.Ensure(_colony)!;
        Assert.That(layout, Is.Not.Null);
        var data = _game.StartingGameData;
        // Every member of a further complex has a plot: in a complex of its own kind, or alone where no such complex fits the ground.
        // (The founding spaceport's members are refused when it has no room; that is its own rule.)
        foreach (var instance in Instances.AllComponents.Values)
        {
            var bp = data.FacilityComplexes.Values.FirstOrDefault(b => b.Full.Members.Any(m => m.TemplateIds.Contains(instance.Design.TemplateID ?? "")));
            if (bp == null || bp.ReservedAtFounding)
                continue;
            var plot = layout.Plots.SingleOrDefault(p => p.InstallationId == instance.UniqueID);
            Assert.That(plot, Is.Not.Null, $"{instance.Design.TemplateID} has a plot");
            if (plot!.ComplexId != null)
                Assert.That(layout.Complexes.Single(c => c.Id == plot.ComplexId).DefinitionId, Is.EqualTo(bp.UniqueID), instance.Design.TemplateID);
        }
        Assert.That(layout.Complexes.Any(c => c.DefinitionId != "spaceport-complex"), "some further complex is reserved");
        Assert.That(layout.Plots.Any(p => p.Status == PlotStatus.Reserved && p.InstallationId == null), "the colony has reserved empty ground");

        var projector = new GameProjector(_game);
        var mine = projector.ProjectEntity(_colony, _faction.Id).GetView<ColonyLayoutView>()!.Saved!;
        Assert.That(mine.Outlines.Select(o => o.Kind), Has.Member("Complex").And.Member("Corridor"));
        Assert.That(mine.Plots.Any(p => p.Status == nameof(PlotStatus.Reserved)), "the owner sees its reserved plots");

        var theirs = projector.ProjectEntity(_colony, second.Id);
        Assert.That(theirs.HasView<ColonyLayoutView>(), Is.False, "no reserved outline, corridor or approach zone reaches the second player");
        Assert.That(theirs.HasView<ColonyGroundView>(), Is.False, "nor the owner's terrain");
    }

    Entity EarthHq => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
        .Single(c => c.TryGetDataBlob<NameDB>(out var name) && name.DefaultName == "Earth HQ");

    /// <summary>
    /// Item 64 round 3, follow-up 3 (Decision 2), and round 4 fix 2: every surface colony of the start gets its saved layout at game start.
    /// The player's are made by the end of game start, on their own ground; another faction's stays pending (nothing generated) until first
    /// use, and reading it makes it in place.
    /// </summary>
    [Test]
    public void GameStart_MakesThePlayersColonyLayouts_AndAttachesTheOthersPending()
    {
        var colonies = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => !Pulsar4X.Ships.Stations.IsStation(c)).ToList();
        Assert.That(colonies, Is.Not.Empty);
        foreach (var colony in colonies)
            Assert.That(colony.HasDataBlob<ColonyLayoutDB>(), colony.GetDataBlob<NameDB>().DefaultName);
        var players = colonies.Where(c => _game.IsHumanFaction(c.FactionOwnerID)).ToList();
        Assert.That(players, Has.Member(EarthHq));
        foreach (var colony in players)
        {
            var made = ColonyLayouts.Made(colony);
            Assert.That(made, Is.Not.Null, $"{colony.GetDataBlob<NameDB>().DefaultName} is made at game start");
            Assert.That(made!.Terrain.IsFlat, Is.False, "on its own ground");
            Assert.That(made.Plots.Any(p => p.Status == PlotStatus.Built), Is.True, "with its installations placed");
        }
        var other = colonies.First(c => !_game.IsHumanFaction(c.FactionOwnerID));
        var stub = other.GetDataBlob<ColonyLayoutDB>();
        Assert.That(stub.Pending, Is.True, "another faction's waits for first use");
        var saved = ColonyLayouts.Saved(other)!;
        Assert.That(saved, Is.SameAs(stub), "made in place");
        Assert.That(saved.Pending, Is.False);
    }

    /// <summary>
    /// Item 64 round 3, follow-up 1: Earth HQ's site is steeper than a runway is laid on (0.03), so earthworks grade the runway flat (up to
    /// 0.08 natural slope) in the saved heights. It gets its Spaceport Complex, and its shipyard a plot in it.
    /// </summary>
    [Test]
    public void EarthHq_GetsItsSpaceportComplex_OnGradedGround_WithItsShipyardInIt()
    {
        var colony = EarthHq;
        var layout = ColonyLayouts.Ensure(colony)!;
        var port = layout.Complexes.SingleOrDefault(c => c.Founding && c.DefinitionId == "spaceport-complex");
        Assert.That(port, Is.Not.Null, "Earth HQ has its Spaceport Complex");
        var yards = colony.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.Where(i => i.Design.TemplateID == "shipyard").ToList();
        Assert.That(yards, Is.Not.Empty, "Earth HQ starts with a shipyard");
        foreach (var yard in yards)
        {
            var plot = layout.Plots.Single(p => p.InstallationId == yard.UniqueID);
            Assert.That(plot.ComplexId, Is.EqualTo(port!.Id), "the shipyard is in the Spaceport Complex");
            Assert.That(plot.Role, Is.EqualTo("shipyard"));
        }
        var runway = layout.Plots.Single(p => p.ComplexId == port!.Id && p.Role == ColonyComplexes.RunwayRole).Envelope;
        Assert.That(layout.Terrain.SlopesUnder(runway).Spread, Is.LessThanOrEqualTo(ColonyTerrain.RunwaySlopeLimit), "the runway lies level");
        // Earth HQ's 50 m cells are rougher than 0.18 nearly everywhere: earthworks grade the complex's pads, recorded for the views.
        Assert.That(layout.Terrain.Graded, Is.Not.Empty, "Earth HQ needs earthworks");
        Assert.That(ColonyLayoutViews.Of(layout).Outlines.Count(o => o.Kind == "Graded"), Is.EqualTo(layout.Terrain.Graded.Count), "the Layout tab draws each graded pad");
        var plots = layout.Plots.Where(p => p.ComplexId == port!.Id).Select(p => p.Envelope).ToList();
        foreach (var graded in layout.Terrain.Graded.Where(g => plots.Contains(g.Pad)))
            Assert.That(layout.Terrain.SlopesUnder(graded.Pad).Spread, Is.LessThanOrEqualTo(ColonyTerrain.RunwaySlopeLimit), "a graded pad lies level");
        if (layout.Terrain.Graded.LastOrDefault(g => g.Pad == runway) is { } level)
            foreach (int cell in layout.Terrain.CellsUnder(runway.Corners()))
                Assert.That(layout.Terrain.HeightsM[cell], Is.EqualTo(level.ElevationM).Within(1e-3), "the runway graded to one elevation");
    }

    /// <summary>
    /// Item 64 round 3, follow-up 2 (Decision 1): on a small, a medium and a large colony the founding Spaceport Complex stands at the colony's
    /// edge, past the town core; no town lot enters its approach zones or growth corridor, and the town grows on the other side of it.
    /// </summary>
    [TestCase(6)]
    [TestCase(30)]
    [TestCase(90)]
    public void TheSpaceportComplex_StandsAtTheColonysEdge_AndTheTownGrowsOnTheOtherSide(int lots)
    {
        var all = Instances.ComponentsByDesign.SelectMany(kv => kv.Value).ToList();
        var others = all.Where(i => !new[] { "spaceport", "airfield", "shipyard", "planetary-spaceport-crate" }.Contains(i.Design.TemplateID ?? "")).ToList();
        var layout = new ColonyLayoutDB(ColonyTerrain.Flat());
        Assert.That(ColonyComplexes.ReserveAtFounding(layout, _game.StartingGameData), Is.Null);
        ColonyPlacement.RerouteRegionalRoads(layout);
        for (int i = 0; i < lots; i++)
            ColonyLayouts.Place(_colony, layout, new ComponentInstance(others[i % others.Count].Design), true, out _);

        var port = layout.Complexes.Single(c => c.Founding);
        var outward = new Pulsar4X.Ships.Layout.Vec2(-Math.Sin(port.Transform.HeadingRad), Math.Cos(port.Transform.HeadingRad));
        double Out(Pulsar4X.Ships.Layout.Vec2 p) => p.X * outward.X + p.Y * outward.Y;
        double anchor = Out(port.Transform.OriginM);
        Assert.That(anchor, Is.GreaterThanOrEqualTo(ColonyComplexes.TownCoreM - 1e-6), "the complex stands at the edge, past the town core");
        Assert.That(port.ReservedBoundary.Min(Out), Is.GreaterThanOrEqualTo(anchor - 1e-6), "all of it on the outward side");

        // Mines, factories and houses join their own complexes; the rest are the town's standalone lots.
        var town = layout.Plots.Where(p => p.ComplexId == null).ToList();
        if (lots >= 30)
            Assert.That(town, Is.Not.Empty, "a medium or large colony has town lots");
        var keepOut = layout.ClearanceZones.Where(z => z.ComplexId == port.Id).Select(z => (IReadOnlyList<Pulsar4X.Ships.Layout.Vec2>)z.Polygon).ToList();
        if (port.GrowthCorridor is { } corridor)
            keepOut.Add(corridor.Corners());
        keepOut.Add(port.ReservedBoundary);
        foreach (var lot in town)
            foreach (var zone in keepOut)
                Assert.That(ColonyGeometry.PolygonsOverlap(lot.Envelope.Corners(), zone), Is.False, "no town lot in the complex, its approaches or its corridor");
        int behind = town.Count(p => p.Envelope.Corners().All(c => Out(c) <= anchor));
        Assert.That(behind, Is.GreaterThanOrEqualTo(town.Count * 9 / 10), "the town is on the other side of the complex");

        // Every other complex (mines, industry park, military base, housing, farms) is clear of the spaceport complex, its approaches and its
        // corridor, and never further out than the corridor's outer edge. On a small or medium colony each is wholly on the town side, behind
        // the anchor line, with its plots, so the spaceport complex is truly at the colony's edge; a large one fills the town side of this
        // map and the last few stand beside the spaceport complex.
        double outer = keepOut.SelectMany(z => z).Max(Out);
        foreach (var other in layout.Complexes.Where(c => c.Id != port.Id))
        {
            foreach (var zone in keepOut)
                Assert.That(ColonyGeometry.PolygonsOverlap(other.ReservedBoundary, zone), Is.False, $"{other.DefinitionId} is clear of the spaceport complex");
            Assert.That(other.ReservedBoundary.Max(Out), Is.LessThanOrEqualTo(outer + 1e-6), $"{other.DefinitionId} is not past the spaceport complex");
            if (lots <= 30)
                Assert.That(other.ReservedBoundary.Max(Out), Is.LessThanOrEqualTo(anchor + 1e-6), $"{other.DefinitionId} is on the town side");
        }
        if (lots <= 30)
            foreach (var plot in layout.Plots.Where(p => p.ComplexId != null && p.ComplexId != port.Id))
                Assert.That(plot.Envelope.Corners().Max(Out), Is.LessThanOrEqualTo(anchor + 1e-6), $"{plot.Role} plot is on the town side");
    }

    /// <summary>
    /// Item 64 round 3, follow-up C: on flat ground and on the colony's own generated ground, every built plot has a road at its side, and
    /// that road is joined to the network (a regional road, or the one network where there is none). A further complex's members stand
    /// together from its gate, each within a lane and two gaps of another, not spread over its reserved ground. No road runs through a
    /// built plot or a runway except the ways of its own complex.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void EveryBuiltPlot_IsReachedByTheRoadNetwork_AndAComplexsMembersStandTogether(bool generated)
    {
        var layout = new ColonyLayoutDB(generated ? ColonyTerrain.For(_colony)! : ColonyTerrain.Flat());
        Assert.That(ColonyComplexes.ReserveAtFounding(layout, _game.StartingGameData), Is.Null);
        ColonyPlacement.RerouteRegionalRoads(layout);
        foreach (var complex in layout.Complexes.Where(c => c.Founding))
            ColonyPlacement.ConnectComplex(layout, complex);
        var all = Instances.ComponentsByDesign.SelectMany(kv => kv.Value).ToList();
        foreach (var instance in all.Concat(all).Take(80))
            ColonyLayouts.Place(_colony, layout, new ComponentInstance(instance.Design), true, out _);
        var built = layout.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null).ToList();
        Assert.That(built.Count, Is.GreaterThan(30), "most facilities are placed");

        // The roads that meet, end to side; a complex's own ways meet through its apron.
        var roads = layout.Roads.Where(r => r.Kind != LayoutRoadKind.Taxiway).ToList();
        static double ToSegment(Pulsar4X.Ships.Layout.Vec2 p, Pulsar4X.Ships.Layout.Vec2 a, Pulsar4X.Ships.Layout.Vec2 b)
        {
            var ab = b - a;
            double l2 = ab.X * ab.X + ab.Y * ab.Y, t = l2 < 1e-12 ? 0 : Math.Clamp(((p - a).X * ab.X + (p - a).Y * ab.Y) / l2, 0, 1);
            return (a + ab * t - p).Length;
        }
        bool EndOn(ColonyLayoutRoad r, ColonyLayoutRoad s)
            => new[] { r.Points[0], r.Points[^1] }.Any(e => Enumerable.Range(1, s.Points.Count - 1).Any(i => ToSegment(e, s.Points[i - 1], s.Points[i]) <= (r.WidthM + s.WidthM) / 2 + 2));
        var group = Enumerable.Range(0, roads.Count).ToArray();
        int Find(int i) => group[i] == i ? i : group[i] = Find(group[i]);
        for (int i = 0; i < roads.Count; i++)
            for (int j = 0; j < roads.Count; j++)
                if (i != j && (EndOn(roads[i], roads[j]) || roads[i].Id.Split("-way-")[0] is var c && c != roads[i].Id && roads[j].Id.StartsWith(c + "-way-")))
                    group[Find(i)] = Find(j);
        bool hasRegional = roads.Any(r => r.Kind == LayoutRoadKind.Regional);
        var networked = Enumerable.Range(0, roads.Count).Where(i => hasRegional ? roads.Where((r, k) => r.Kind == LayoutRoadKind.Regional && Find(k) == Find(i)).Any() : true).Select(Find).ToHashSet();
        if (!hasRegional)
            Assert.That(networked, Has.Count.EqualTo(1), "one network where there is no regional road");
        foreach (var plot in built)
        {
            var f = plot.Footprint!.Value;
            var at = Enumerable.Range(0, roads.Count).Where(i => Enumerable.Range(1, roads[i].Points.Count - 1)
                .Any(k => ColonyGeometry.SegmentHitsPolygon(roads[i].Points[k - 1], roads[i].Points[k], f.Expanded(ColonyPlacement.LotGapM + roads[i].WidthM / 2 + 1.5).Corners()))).ToList();
            Assert.That(ColonyPlacement.Reached(layout, f), $"{plot.Id} ({plot.Role}) has a road at its side");
            Assert.That(at.Any(i => networked.Contains(Find(i))), $"{plot.Id} ({plot.Role}): its road is joined to the network");
        }

        // A further complex's members stand together.
        foreach (var complex in layout.Complexes.Where(c => c.Packed))
        {
            var members = built.Where(p => p.ComplexId == complex.Id).Select(p => p.Footprint!.Value).ToList();
            if (members.Count < 2)
                continue;
            // A gap each side of a lane: the lane is the blueprint's way, 10 m wide; across the spine, a lane's width again.
            double near = ColonyPlacement.LotGapM * 2 + 20;
            var reached = new HashSet<int> { 0 };
            while (Enumerable.Range(0, members.Count).Where(i => !reached.Contains(i) && reached.Any(j => members[i].Expanded(near / 2).Overlaps(members[j].Expanded(near / 2)))).ToList() is { Count: > 0 } next)
                reached.UnionWith(next);
            Assert.That(reached, Has.Count.EqualTo(members.Count), $"{complex.DefinitionId}: its {members.Count} members stand together: {string.Join("; ", members)}");
        }

        // No road through a built plot or a runway, but its own complex's ways.
        foreach (var plot in layout.Plots.Where(p => p.Footprint != null && p.Status == PlotStatus.Built || p.Role == ColonyComplexes.RunwayRole))
        {
            var rect = plot.Footprint ?? plot.Envelope;
            var inner = rect with { Length = rect.Length - 1, Width = rect.Width - 1 };
            foreach (var road in layout.Roads.Where(r => plot.ComplexId == null || !r.Id.StartsWith(plot.ComplexId + "-way-")))
                for (int i = 1; i < road.Points.Count; i++)
                    Assert.That(ColonyGeometry.SegmentHitsPolygon(road.Points[i - 1], road.Points[i], inner.Corners()), Is.False, $"{road.Id} through {plot.Id} ({plot.Role})");
        }
    }

    [Test]
    public void Designer_ShowsAFacilityAtItsGroundArea()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var template = _game.StartingGameData.ComponentTemplates["factory-site"];
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(template, info.Data, factionTechDB);
        double size = designer.ComponentDesignProperties["Size"].Value;
        var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);
        Assert.That(footprint.PlanAreaM2, Is.EqualTo(size * 20).Within(1e-6), "Ground Area = Size * 20");
        Assert.That(footprint.DepthM, Is.EqualTo(template.Shape!.Site!.HeightM));
        var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out bool own);
        Assert.That(own, Is.True);
        Assert.That(ComponentDetailPreviewMath.ExposureLabel(spec, own), Does.Contain("industry"));
    }

    [Test]
    public void NoRoadSegment_CrossesLakeWater_WithoutABridge()
    {
        // 1. Synthetic terrain with a lake directly across a regional road's straight path: rerouting goes around the lake.
        int cols = 60, rows = 40;
        double cellM = 50;
        var origin = new Pulsar4X.Ships.Layout.Vec2(cols * cellM / 2, rows * cellM / 2);
        var heights = new float[cols * rows];
        var ground = Enumerable.Repeat(Pulsar4X.Api.Surfaces.SurfaceKind.Lowland, cols * rows).ToArray();
        var water = new Pulsar4X.GroundCombat.TerrainWater[cols * rows];
        var ways = new GroundWay[cols * rows];
        for (int r = 14; r <= 25; r++)
            for (int c = 25; c <= 34; c++)
            {
                water[r * cols + c] = Pulsar4X.GroundCombat.TerrainWater.Lake;
                ground[r * cols + c] = Pulsar4X.Api.Surfaces.SurfaceKind.Ocean;
            }
        var straight = new ColonyRegionalRoad
        {
            Id = "regional-lake",
            OriginM = new(-1400, 0),
            DestinationM = new(1400, 0),
            PointsM = new() { new(-1400, 0), new(0, 0), new(1400, 0) },
            Bridge = new() { false, false, false },
        };
        var terrain = new ColonyTerrain(ColonyTerrain.GeneratedSource, new ColonyFrame(0, 0, origin), cellM, cols, rows,
            heights, ground, water, ways, regionalRoads: new() { straight });
        var layout = new ColonyLayoutDB(terrain);
        Assert.That(ColonyPlacement.RerouteRegionalRoads(layout), Is.True);
        Assert.That(layout.Roads, Has.Count.EqualTo(1));
        Assert.That(ColonyPlacement.CrossesNonRiverWater(layout, layout.Roads[0]), Is.False, "rerouted road must avoid the lake");

        // 2. Real Earth HQ colony layout: no road segment crosses lake water.
        var earthLayout = ColonyLayouts.Ensure(EarthHq)!;
        foreach (var road in earthLayout.Roads)
            Assert.That(ColonyPlacement.CrossesNonRiverWater(earthLayout, road), Is.False,
                $"Earth HQ road {road.Id} ({road.Kind}) crosses non-river water");
    }
}
