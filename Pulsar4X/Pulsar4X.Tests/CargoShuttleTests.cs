using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Shuttle job: the cargo shuttles a ship with a shuttlebay flies while it moves cargo. How many (by its transfer rate and its bays'
/// volume), when (each trip set by the transfer's progress: the first leaves as it starts, the last is back as it ends), where
/// (out of the door on the other end's side and back), and only for a ship with a shuttlebay that is moving cargo. Visual only.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CargoShuttleTests
{
    static readonly ShuttleBay Bay = new(-5, 0, 0, 20, 12, 8, 9, 2500, 1);

    [Test]
    public void Count_ScalesWithTheTransferRate_UpToWhatTheBaysHold()
    {
        Assert.That(CargoShuttle.Count(0, 5000), Is.EqualTo(0), "no rate (no crew, out of range): no shuttles");
        Assert.That(CargoShuttle.Count(2, 0), Is.EqualTo(0), "no bay: no shuttles");
        Assert.That(CargoShuttle.Count(0.1, 5000), Is.EqualTo(1), "a trickle still flies one");
        Assert.That(CargoShuttle.Count(0.5, 5000), Is.EqualTo(1));
        Assert.That(CargoShuttle.Count(0.6, 5000), Is.EqualTo(2));
        Assert.That(CargoShuttle.Count(2, 5000), Is.EqualTo(4), "the stock 5000 m³ bay at 2 kg/s");
        Assert.That(CargoShuttle.Count(2, 2500), Is.EqualTo(2), "a 2500 m³ bay holds two");
        Assert.That(CargoShuttle.Count(2, 500), Is.EqualTo(1), "a small bay still holds one");
        Assert.That(CargoShuttle.Count(1000, 1e6), Is.EqualTo(CargoShuttle.MaxShuttles));
        int last = 0;
        foreach (double rate in new[] { 0.25, 0.75, 1.25, 1.75, 2.5, 3.5 })
        {
            int n = CargoShuttle.Count(rate, 1e5);
            Assert.That(n, Is.GreaterThan(last), $"more rate, more shuttles ({rate} kg/s)");
            last = n;
        }
        Assert.That(CargoShuttle.Count(2 * 0.25, 5000), Is.LessThan(CargoShuttle.Count(2, 5000)), "a half-crewed bay (F² = 1/4) flies fewer");
    }

    [Test]
    public void TripsPerShuttle_FollowTheTransfersLength()
    {
        Assert.That(CargoShuttle.TripsPerShuttle(36_000, 1), Is.EqualTo(10), "10 h of transfer: ten hour-long round trips");
        Assert.That(CargoShuttle.TripsPerShuttle(100, 1), Is.EqualTo(1), "a short transfer: one trip");
        Assert.That(CargoShuttle.TripsPerShuttle(1e12, 1), Is.EqualTo(CargoShuttle.MaxTripsPerShuttle), "a very long one: longer trips");
        Assert.That(CargoShuttle.TripsPerShuttle(0, 1), Is.EqualTo(1));
        Assert.That(CargoShuttle.TripsPerShuttle(100, 0), Is.EqualTo(1));
    }

    [Test]
    public void Phase_FirstLeavesAtTheStart_LastIsBackAtTheEnd_EachFliesItsTrips()
    {
        foreach (var (count, trips) in new[] { (1, 1), (4, 1), (4, 10), (3, 7) })
        {
            Assert.That(CargoShuttle.Phase(0, 0, count, trips), Is.EqualTo(0), $"{count}x{trips}: the first leaves as the transfer starts");
            for (int i = 1; i < count; i++)
                Assert.That(CargoShuttle.Phase(0, i, count, trips), Is.Null, "the others wait in the bay");
            for (int i = 0; i < count; i++)
                Assert.That(CargoShuttle.Phase(1, i, count, trips), Is.Null, "all back in the bay when it ends");
            Assert.That(CargoShuttle.Phase(1 - 1e-9, count - 1, count, trips), Is.GreaterThan(0.99), "the last trip ends with the transfer");

            // Count the trips each shuttle starts over the whole transfer.
            var started = new int[count];
            var last = new double?[count];
            const int steps = 20000;
            for (int s = 0; s <= steps; s++)
            {
                double p = (double)s / steps;
                for (int i = 0; i < count; i++)
                {
                    var phase = CargoShuttle.Phase(p, i, count, trips);
                    if (phase is { } now && (last[i] is not { } before || now < before))
                        started[i]++;
                    last[i] = phase;
                }
            }
            Assert.That(started, Is.All.EqualTo(trips), $"{count}x{trips}: each shuttle flies its round trips");
        }
        Assert.That(CargoShuttle.Phase(0.5, 0, 0, 1), Is.Null);
        Assert.That(CargoShuttle.Phase(0.5, 5, 4, 1), Is.Null);
    }

    [Test]
    public void ProgressNow_RunsOnAtTheRate_NeverPastTheEnd()
    {
        Assert.That(CargoShuttle.ProgressNow(0.25, 0, 2, 1000), Is.EqualTo(0.25));
        Assert.That(CargoShuttle.ProgressNow(0.25, 100, 2, 1000), Is.EqualTo(0.45).Within(1e-12), "200 kg of 1000 more");
        Assert.That(CargoShuttle.ProgressNow(0.25, 1e6, 2, 1000), Is.EqualTo(1), "held at the end");
        Assert.That(CargoShuttle.ProgressNow(0.25, 100, 0, 1000), Is.EqualTo(0.25), "out of range: it waits");
        Assert.That(CargoShuttle.ProgressNow(null, 100, 2, 1000), Is.Null, "no measured progress");
    }

    [Test]
    public void Pose_LeavesThroughTheDoorOnTheTargetsSide_StopsThere_AndComesBack()
    {
        var target = (X: 40.0, Y: 300.0, Z: 0.0);
        var bay = (X: Bay.X, Y: Bay.Y, Z: Bay.Z);
        var start = CargoShuttle.Pose(0, bay, 15, 1, target, 2, false);
        Assert.That(start.At, Is.EqualTo(bay), "starts in the bay");
        var door = CargoShuttle.Pose(0.08, bay, 15, 1, target, 2, false);
        Assert.That(door.At.Y, Is.EqualTo(15).Within(1e-9), "out of the port door");
        Assert.That(door.At.X, Is.EqualTo(Bay.X).Within(1e-9));
        var there = CargoShuttle.Pose(0.42, bay, 15, 1, target, 2, false);
        Assert.That(there.At.X, Is.EqualTo(target.X).Within(1e-9));
        Assert.That(there.At.Y, Is.EqualTo(target.Y).Within(1e-9));
        Assert.That(there.At.Z, Is.EqualTo(2).Within(1e-9), "outbound in the upper lane");
        Assert.That(there.Visible, Is.True);
        Assert.That(CargoShuttle.Pose(0.5, bay, 15, 1, target, 2, true).Visible, Is.False, "landed at a colony: out of sight");
        var back = CargoShuttle.Pose(0.75, bay, 15, 1, target, 2, false);
        Assert.That(back.At.Z, Is.EqualTo(-2).Within(1e-9), "returning in the lower lane");
        Assert.That(back.Heading.Y, Is.LessThan(0), "heading back toward the ship");
        Assert.That(CargoShuttle.Pose(0.999999, bay, 15, 1, target, 2, false).At.Y, Is.EqualTo(Bay.Y).Within(1e-3), "back in the bay");
        foreach (double phase in new[] { 0.0, 0.1, 0.3, 0.5, 0.7, 0.95 })
        {
            var h = CargoShuttle.Pose(phase, bay, 15, 1, target, 2, false).Heading;
            Assert.That(Math.Sqrt(h.X * h.X + h.Y * h.Y + h.Z * h.Z), Is.EqualTo(1).Within(1e-9), $"unit heading at {phase}");
        }
    }

    [Test]
    public void Target_IsShortOfTheOtherEnd_OrBesideTheShipWhenItIsClose()
    {
        double len = CargoShuttle.LengthM(Bay.VolumeM3);
        var far = CargoShuttle.Target(Bay, Bay.X, -1000, 100);
        Assert.That(far.X, Is.EqualTo(Bay.X).Within(1e-9));
        Assert.That(far.Y, Is.EqualTo(-1000 + 100 + len).Within(1e-9), "stops a shuttle length short of its edge");
        var near = CargoShuttle.Target(Bay, Bay.X + 1, -2, 0);
        Assert.That(near.Y, Is.EqualTo(-(Bay.DoorY + 4 * len)).Within(1e-9), "beside the ship on the other end's side");
        var onTop = CargoShuttle.Target(Bay, Bay.X, 0, 0);
        Assert.That(onTop.Y, Is.GreaterThan(Bay.DoorY), "right on the ship: beside it, to port");
    }

    [Test]
    public void AShuttlesEngines_AreOff_WhileItIsStopped()
    {
        bool Lit(double progress)
        {
            var b = new ModelMeshBuilder();
            Assert.That(CargoShuttle.AddFleet(b, Bay, progress, 1, 1, (0, 500, 0), false), Is.EqualTo(1));
            return b.ToMesh().Parts.Contains(CargoShuttle.Glow);
        }
        Assert.That(Lit(0.3), Is.True, "on its way");
        Assert.That(Lit(0.5), Is.False, "at the far end");
        Assert.That(Lit(0.7), Is.True, "on its way back");
        Assert.That(CargoShuttle.Stopped.TriangleCount, Is.EqualTo(CargoShuttle.Model.Parts.Count(p => p != CargoShuttle.Glow)));
    }

    [Test]
    public void AddFleet_AddsOnlyTheShuttlesOutOfTheBay()
    {
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddFleet(b, Bay, 1, 4, 3, (0, 500, 0), false), Is.EqualTo(0), "done: none out");
        Assert.That(b.ToMesh().TriangleCount, Is.EqualTo(0));
        Assert.That(CargoShuttle.AddFleet(b, Bay, 0.5, 4, 1, (0, 500, 0), false), Is.EqualTo(4), "half way through one trip each: all out");
        var mesh = b.ToMesh();
        Assert.That(mesh.Parts.Count(p => p != CargoShuttle.Glow), Is.EqualTo(4 * CargoShuttle.Stopped.TriangleCount));
        Assert.That(mesh.Parts.Distinct(), Is.SubsetOf(new[] { CargoShuttle.Body, CargoShuttle.Trim, CargoShuttle.Window, CargoShuttle.Glow }));
    }

    // Playtest 1223: the shuttles are their own small mesh drawn with the cached ship model (ShipModelRenderer.Build's with), not
    // copied with the model into a new mesh each frame. Drawn together they are sorted as one mesh, so the picture is the same.
    [Test]
    public void ShuttlesDrawnBesideTheModel_GiveTheSameTrianglesAsOneMergedMesh()
    {
        var hull = new ModelMeshBuilder();
        hull.Revolve(new double[] { -30, -10, 10, 30 }, new double[] { 2, 6, 6, 2 }, ShipMapModel.Hull);
        hull.Cap(-30, 2, ShipMapModel.Hull);
        var ship = hull.ToMesh();
        var fleet = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddFleet(fleet, Bay, 0.5, 4, 1, (0, 60, 0), false), Is.EqualTo(4));
        var shuttles = fleet.ToMesh();
        var merged = new ModelMeshBuilder();
        merged.Add(ship);
        merged.Add(shuttles);
        var one = merged.ToMesh();

        foreach (double tilt in new[] { 0, 0.6, Math.PI * 55 / 180 })
        {
            var together = new ShipModelRenderer();
            together.Build(one, 0.4, 3, 500, 400, tilt, 1, 0.3, (128, 128, 128), (255, 200, 100), 1, doorsOpen: true);
            var beside = new ShipModelRenderer();
            beside.Build(ship, 0.4, 3, 500, 400, tilt, 1, 0.3, (128, 128, 128), (255, 200, 100), 1, doorsOpen: true, with: shuttles);
            var alone = new ShipModelRenderer();
            alone.Build(ship, 0.4, 3, 500, 400, tilt, 1, 0.3, (128, 128, 128), (255, 200, 100), 1, doorsOpen: true);

            Assert.That(beside.TriangleCount, Is.GreaterThan(alone.TriangleCount), $"tilt {tilt}: the shuttles are drawn");
            Assert.That(beside.TriangleCount, Is.EqualTo(together.TriangleCount), $"tilt {tilt}");
            Assert.That(beside.Vertices.ToArray(), Is.EqualTo(together.Vertices.ToArray()), $"tilt {tilt}: the same triangles, sorted the same");
        }
    }

    [Test]
    public void Model_IsASmallClosedBlockyShuttle_NoseForward()
    {
        var m = CargoShuttle.Model;
        Assert.That(m.TriangleCount, Is.InRange(80, 600), "a few hundred triangles at most");
        var xs = Enumerable.Range(0, m.TriangleCount).Where(k => m.Parts[k] != CargoShuttle.Glow)
            .SelectMany(k => new[] { m.Triangles[3 * k], m.Triangles[3 * k + 1], m.Triangles[3 * k + 2] }).Select(i => m.Points[3 * i]).ToList();
        Assert.That(xs.Min(), Is.EqualTo(-0.52).Within(1e-6), "the engine pods' backs");
        Assert.That(xs.Max(), Is.EqualTo(0.5).Within(1e-6), "1 m long, nose along +X");
        var glow = Enumerable.Range(0, m.TriangleCount).Where(k => m.Parts[k] == CargoShuttle.Glow)
            .SelectMany(k => new[] { m.Triangles[3 * k], m.Triangles[3 * k + 1], m.Triangles[3 * k + 2] }).Select(i => m.Points[3 * i]).ToList();
        Assert.That(glow, Is.Not.Empty.And.All.LessThanOrEqualTo(-0.52 + 1e-6), "the glow behind the engines");
        Assert.That(m.Parts, Has.Some.EqualTo(CargoShuttle.Window), "a windscreen");
        Assert.That(m.Parts, Has.Some.EqualTo(CargoShuttle.Trim), "cargo-yellow trim");
        for (int k = 0; k < m.TriangleCount; k++)
        {
            double nx = m.Normals[3 * k], ny = m.Normals[3 * k + 1], nz = m.Normals[3 * k + 2];
            Assert.That(Math.Sqrt(nx * nx + ny * ny + nz * nz), Is.EqualTo(1).Within(1e-5));
        }
    }

    [Test]
    public void Snapshot_OnlyAShipWithAShuttlebay_MovingCargo_HasShuttles()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var data = kit.Game.StartingGameData;
        var colony = kit.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == kit.Faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == kit.Planet);
        var withBay = kit.Info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>())
            && d.Components.Any(c => c.design.HasAttribute<CargoStorageAtb>()));
        var noBay = kit.Info.ShipDesigns.Values.First(d => !d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>())
            && d.Components.Any(c => c.design.HasAttribute<CargoStorageAtb>()));
        withBay.GetOrCreateLayout(data);
        kit.ShipDesign = withBay;
        var freighter = kit.Ship(kit.Faction, "Shuttle Test");
        kit.ShipDesign = noBay;
        var other = kit.Ship(kit.Faction, "No Bay");
        var projector = new GameProjector(kit.Game);
        Assert.That(projector.ProjectEntity(freighter, kit.Faction.Id).GetView<CargoShuttleView>(), Is.Null, "not moving cargo: no shuttles");

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var item = store.TypeStores.Values.SelectMany(t => t.CurrentStoreInUnits.Where(kv => kv.Value >= 200)
                .Select(kv => t.Cargoables[kv.Key]))
            .First(c => c is not SpeciesCargo && c.MassPerUnit > 0 && CargoMath.GetFreeUnitSpace(freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB)), c) >= 100
                && CargoMath.GetFreeUnitSpace(other.TryGetDataBlob<CargoStorageDB>(out var otherCargoStorageDB) ? otherCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB)), c) >= 100);
        Start(freighter, colony, item);
        Start(other, colony, item);

        var view = projector.ProjectEntity(freighter, kit.Faction.Id).GetView<CargoShuttleView>()!;
        Assert.That(view, Is.Not.Null, "a ship with a shuttlebay moving cargo flies shuttles");
        Assert.That(view.PartnerId, Is.EqualTo(colony.Id));
        Assert.That(view.PartnerPositionId, Is.EqualTo(kit.Planet.Id), "to a colony: down to its planet");
        if (!kit.Planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(view.PartnerRadiusM, Is.EqualTo(massVolumeDB.RadiusInM));
        Assert.That(view.Progress, Is.EqualTo(0));
        Assert.That(view.TotalKg, Is.EqualTo(100 * item.MassPerUnit).Within(1e-6));
        if (!freighter.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        double bays = componentInstancesDB.BySlot.Values
            .Where(c => c.Design.HasAttribute<CargoTransferAtb>()).Sum(c => c.Design.VolumePerUnit);
        Assert.That(view.BayVolumeM3, Is.EqualTo(bays).Within(1e-6));
        // Shuttlebay rework 1219: only the ship's bays whose own range covers the delta-v work the transfer.
        double dv = CargoTransferProcessor.CalcDVDifference_m(freighter, colony);
        if (!freighter.TryGetDataBlob<CargoStorageDB>(out var freighterCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        TestContext.Out.WriteLine($"{withBay.Name}: dv to the colony {dv:0} m/s, own range {freighterCargoStorageDB.TransferRangeDv_mps:0} m/s");
        if (!freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(view.OwnRateKgPerSec, Is.EqualTo(cargoStorageDB2.RateAt(dv) * ShipCrew.WorkRate(freighter)).Within(1e-9));
        Assert.That(view.RateKgPerSec, Is.GreaterThanOrEqualTo(view.OwnRateKgPerSec));
        TestContext.Out.WriteLine($"{withBay.Name}: {view}");
        // Refuel animation 1222: a ship with no shuttlebay still has a view, for the colony Spaceport's shuttles visiting it.
        var noBayView = projector.ProjectEntity(other, kit.Faction.Id).GetView<CargoShuttleView>();
        Assert.That(noBayView, Is.Not.Null, "no shuttlebay: the colony's shuttles still come");
        Assert.That(noBayView!.OwnRateKgPerSec, Is.EqualTo(0), "none of its own");
        Assert.That(noBayView.BayVolumeM3, Is.EqualTo(0));
        Assert.That(projector.ProjectEntity(colony, kit.Faction.Id).GetView<CargoShuttleView>(), Is.Null, "a colony flies none");

        // The transfer moves on: so does the progress, by the mass moved.
        if (!freighter.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        new CargoTransferProcessor().ProcessEntity(cargoTransferDB, 60);
        var later = projector.ProjectEntity(freighter, kit.Faction.Id).GetView<CargoShuttleView>()!;
        if (!freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB3)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double moved = cargoStorageDB3.GetUnitsStored(item, false) * item.MassPerUnit;
        Assert.That(later.Progress, Is.EqualTo(moved / later.TotalKg).Within(1e-9));
        if (view.RateKgPerSec > 0)
            Assert.That(later.Progress, Is.GreaterThan(0));

        var model = ShipMapModels.Of(withBay, data)!;
        Assert.That(model.ShuttleBays, Has.Count.EqualTo(withBay.Components.Where(c => c.design.HasAttribute<CargoTransferAtb>()).Sum(c => c.count)));
        foreach (var bay in model.ShuttleBays)
        {
            Assert.That(bay.DoorY, Is.GreaterThanOrEqualTo(bay.WidthM / 2 - 1e-9), "the doors are at the hull's side");
            Assert.That(bay.VolumeM3, Is.GreaterThan(0));
        }
        Assert.That(ShipMapModels.Of(noBay, data)?.ShuttleBays ?? Array.Empty<ShuttleBay>(), Is.Empty);
    }

    /// <summary>
    /// Zoomed shuttles 1220 (Jon's Luna run): a Move Goods load at a home colony on a world only a Spaceport lifts off (Earth). The
    /// ship's own shuttles cannot climb to orbit, so its own rate is 0 and the colony's Spaceport flies the whole load; the view
    /// says so (own 0, the colony's share above it, down to the planet), so the map draws the Spaceport's shuttles visiting the
    /// ship rather than nothing.
    /// </summary>
    [Test]
    public void Snapshot_MoveGoodsLoad_FromASpaceportOnlyWorld_ShowsTheColonysShare()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var colony = kit.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == kit.Faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == kit.Planet);
        var withBay = kit.Info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>())
            && d.Components.Any(c => c.design.HasAttribute<CargoStorageAtb>()));
        kit.ShipDesign = withBay;
        var freighter = kit.Ship(kit.Faction, "Move Goods Test");
        var leg = SurfaceLaunch.LegOf(colony, freighter);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        TestContext.Out.WriteLine($"leg {leg}; colony rate {colonyCargoStorageDB.TransferRate} range {cargoStorageDB.TransferRangeDv_mps}; "
            + $"ship range {cargoStorageDB2.TransferRangeDv_mps}");
        Assert.That(leg.Surface, Is.EqualTo(colony), "the colony stands on the planet the ship orbits");
        Assert.That(leg.NeedsSpaceport, Is.True, "only a Spaceport lifts off the home world");

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var item = store.TypeStores.Values.SelectMany(t => t.CurrentStoreInUnits.Where(kv => kv.Value >= 200)
                .Select(kv => t.Cargoables[kv.Key]))
            .First(c => c is not SpeciesCargo && !DropPods.IsDropPod(c) && c.MassPerUnit > 0
                && CargoMath.GetFreeUnitSpace(freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB3) ? cargoStorageDB3 : throw new KeyNotFoundException(nameof(CargoStorageDB)), c) >= 100);
        var (shipOrder, colonyOrder) = CargoTransferOrder.CreateLoadPair(kit.Faction.Id, freighter, colony,
            new List<(ICargoable, long)> { (item, 100) });
        Assert.That(shipOrder.IsValidCommand(kit.Game), Is.True);
        shipOrder.Execute(freighter.StarSysDateTime);
        Assert.That(kit.Game.OrderHandler.HandleOrder(colonyOrder), Is.True);

        var view = new GameProjector(kit.Game).ProjectEntity(freighter, kit.Faction.Id).GetView<CargoShuttleView>();
        Assert.That(view, Is.Not.Null, "loading by shuttle: a shuttle view, not a drop pod one");
        TestContext.Out.WriteLine(view!.ToString());
        Assert.That(view.OwnRateKgPerSec, Is.EqualTo(0), "the ship's own shuttles cannot lift off this world");
        Assert.That(view.RateKgPerSec, Is.GreaterThan(0), "the Spaceport lifts the load");
        Assert.That(view.PartnerId, Is.EqualTo(colony.Id));
        Assert.That(view.PartnerPositionId, Is.EqualTo(kit.Planet.Id), "the Spaceport's shuttles come up from the planet");
        Assert.That(CargoShuttle.VisitorCount(view.RateKgPerSec - view.OwnRateKgPerSec), Is.GreaterThan(0), "so the map flies them");
    }

    /// <summary>
    /// Zoomed shuttles 1220: a colony Spaceport's shuttles visiting a ship come in from the planet's side, stop at the ship's docking
    /// point (a fuel tank for fuel, else a cargo hatch; beside the hull when it has none) and go back.
    /// </summary>
    [Test]
    public void Visitors_FlyFromThePlanet_ToTheShipsDockingPoint_AndBack()
    {
        var far = (X: 0.0, Y: -1000.0, Z: 0.0);
        var dock = (X: 2.0, Y: -6.0, Z: 0.0);
        var (start, _) = CargoShuttle.VisitorPose(0, far, dock, 0);
        Assert.That(start.Y, Is.EqualTo(far.Y).Within(1e-9), "a round trip starts at the planet end");
        var (stopped, _) = CargoShuttle.VisitorPose(0.5, far, dock, 0);
        Assert.That(stopped, Is.EqualTo(dock), "half way it is stopped at the dock");
        var (back, heading) = CargoShuttle.VisitorPose(0.99, far, dock, 0);
        Assert.That(back.Y, Is.LessThan(-900), "and goes back");
        Assert.That(heading.Y, Is.LessThan(0), "nose toward the planet");

        var points = new List<DockingPoint>
        {
            new(5, 4, 0, 1, false), new(5, -4, 0, -1, false), new(-10, -4, 0, -1, true),
        };
        // One shuttle half way through its only trip: docked. The planet is to starboard (-Y), 1000 km off.
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(b, points, fuel: true, progress: 0.5, count: 1, trips: 1, 0, -1e6, 6e5, 5), Is.EqualTo(1));
        var mesh = b.ToMesh();
        var (cx, cy) = Centre(mesh);
        Assert.That(cx, Is.EqualTo(-10).Within(CargoShuttle.VisitorLengthM), "fuel: at the fuel tank");
        Assert.That(cy, Is.EqualTo(-4 - CargoShuttle.VisitorLengthM / 2).Within(CargoShuttle.VisitorLengthM), "outside it");

        b = new ModelMeshBuilder();
        CargoShuttle.AddVisitors(b, Array.Empty<DockingPoint>(), fuel: false, progress: 0.5, count: 1, trips: 1, 0, -1e6, 6e5, 5);
        (cx, cy) = Centre(b.ToMesh());
        Assert.That(cy, Is.LessThan(-5), "no docking point: beside the hull on the planet's side");

        Assert.That(CargoShuttle.AddVisitors(new ModelMeshBuilder(), points, false, progress: 1, count: 3, trips: 2, 0, -1e6, 6e5, 5),
            Is.EqualTo(0), "the transfer done: all home");
        Assert.That(CargoShuttle.VisitorCount(0), Is.EqualTo(0));
        Assert.That(CargoShuttle.VisitorCount(55), Is.EqualTo(CargoShuttle.MaxShuttles));
    }

    /// <summary>The ship designer's "Shuttles" box: for a ship with a hatch or a tank and no shuttlebay too, with visiting shuttles in view.</summary>
    [Test]
    public void DesignerPreview_WithoutAShuttlebay_ShowsShuttlesVisitingTheTanksAndHatches()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var data = kit.Game.StartingGameData;
        var noBay = kit.Info.ShipDesigns.Values.First(d => !d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>())
            && d.Components.Any(c => c.design.TryGetAttribute<CargoStorageAtb>(out var store) && store.StoreTypeID == ShipDesignLayout.FuelStoreTypeId));
        var scene = ShipSceneBuilder.BuildForDesign(noBay, data)!;
        var view = new Pulsar4X.Client.Model3DView
        {
            ShuttleBays = CargoShuttles.BaysOf(noBay),
            DockingPoints = CargoShuttles.DockingPointsOf(noBay, scene, data),
        };
        Assert.That(view.ShuttleBays, Is.Empty);
        Assert.That(view.HasShuttlePreview, Is.True, noBay.Name);
        for (double t = 0; t < Pulsar4X.Client.Model3DView.PreviewRoundTripS; t += 1)
        {
            var b = new ModelMeshBuilder();
            int added = view.AddShuttles(b, t);
            Assert.That(added, Is.GreaterThan(0), $"at {t} s");
            var (x, y) = Centre(b.ToMesh());
            Assert.That(Math.Sqrt(x * x + y * y), Is.LessThan(250), "near the ship, where the view shows them");
        }

        Assert.That(new Pulsar4X.Client.Model3DView().HasShuttlePreview, Is.False, "nothing to fly to: no box");
    }

    /// <summary>
    /// ADA-323: a Spaceport shuttle coming up flies a lane above the docking point's level and one going back a lane below, so two
    /// passing on the same line do not fly through each other. Each is level with the dock only half way through its stop.
    /// </summary>
    [Test]
    public void Visitors_ComingInAndGoingBack_FlyOnSeparateLevels()
    {
        var far = (X: 0.0, Y: -1000.0, Z: 1.0);
        var dock = (X: 2.0, Y: -6.0, Z: 1.0);
        double lane = CargoShuttle.VisitorLaneShare * CargoShuttle.VisitorLengthM;
        foreach (double phase in new[] { 0.0, 0.1, 0.3, 0.41 })
            Assert.That(CargoShuttle.VisitorPose(phase, far, dock, lane).At.Z, Is.EqualTo(dock.Z + lane).Within(1e-9), $"in at {phase}");
        foreach (double phase in new[] { 0.59, 0.7, 0.9, 0.99 })
            Assert.That(CargoShuttle.VisitorPose(phase, far, dock, lane).At.Z, Is.EqualTo(dock.Z - lane).Within(1e-9), $"out at {phase}");
        Assert.That(CargoShuttle.VisitorPose(0.5, far, dock, lane).At.Z, Is.EqualTo(dock.Z).Within(1e-9), "level with the dock half way through the stop");

        // Two shuttles of one transfer passing on the line (the first going back, the second coming in) clear each other.
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(b, Array.Empty<DockingPoint>(), false, progress: 0.5, count: 2, trips: 1, 0, -1e6, 6e5, 5),
            Is.EqualTo(2));
        var points = b.ToMesh().Points;
        var zs = Enumerable.Range(0, points.Length / 3).Select(i => (double)points[3 * i + 2]).ToList();
        Assert.That(zs.Max() - zs.Min(), Is.GreaterThanOrEqualTo(2 * lane), "one above the other");
    }

    // Shuttle travel 1220: a ship in a 400 km orbit round Earth, the planet straight to starboard (-Y); the camera on the ship,
    // 1 px a metre (a 100 m ship is 100 px long), nose to screen right, top-down, in a 1920 x 1080 window.
    const double EarthRadiusM = 6.371e6, EarthCentreM = EarthRadiusM + 4e5;
    static readonly CargoShuttle.ScreenFrame OnTheShip = new(960, 540, 0, 1, 0, 1920, 1080);

    // A single visiting shuttle's middle (ship frame) at progress (its only trip's phase), no docking point (it stops 11 m to starboard).
    static (double X, double Y) Visitor(double progress, CargoShuttle.ScreenFrame? screen)
    {
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(b, Array.Empty<DockingPoint>(), false, progress, 1, 1, 0, -EarthCentreM, EarthRadiusM, 5, screen),
            Is.EqualTo(1));
        return Centre(b.ToMesh());
    }

    static (double X, double Y) OnScreen(CargoShuttle.ScreenFrame f, (double X, double Y) p)
        => (f.CentreX + (p.X * Math.Cos(f.Heading) - p.Y * Math.Sin(f.Heading)) * f.Ppm,
            f.CentreY - (p.X * Math.Sin(f.Heading) + p.Y * Math.Cos(f.Heading)) * Math.Cos(f.Tilt) * f.Ppm);

    static bool Seen(CargoShuttle.ScreenFrame f, (double X, double Y) p)
    {
        var (sx, sy) = OnScreen(f, p);
        return sx >= 0 && sx <= f.WidthPx && sy >= 0 && sy <= f.HeightPx;
    }

    [Test]
    public void MetresToLeave_IsTheDistanceToTheWindowsEdgePlusTheMargin()
    {
        Assert.That(CargoShuttle.MetresToLeave(100, 100, 2, 0, 1000, 500, 10), Is.EqualTo(455).Within(1e-9), "right: (1010 - 100) / 2");
        Assert.That(CargoShuttle.MetresToLeave(100, 100, 0, -1, 1000, 500, 10), Is.EqualTo(110).Within(1e-9), "up");
        Assert.That(CargoShuttle.MetresToLeave(100, 100, 1, 1, 1000, 500, 0), Is.EqualTo(400).Within(1e-9), "the nearer edge");
        Assert.That(CargoShuttle.MetresToLeave(2000, 100, 1, 0, 1000, 500, 0), Is.EqualTo(0), "already out that way");
        Assert.That(CargoShuttle.MetresToLeave(100, 100, 0, 0, 1000, 500, 0), Is.EqualTo(double.PositiveInfinity), "no motion on screen");
    }

    /// <summary>
    /// Shuttle travel 1220 (Jon's playtest: the Earth Spaceport's shuttles popped in at the ship and vanished). Zoomed in on the ship
    /// the planet is 400 km off screen; the far end comes in to just off the screen's edge on the planet's side, so a shuttle comes in
    /// from off screen, stops at the ship and flies back out, on screen most of the trip and never jumping. Without the view it still
    /// starts at the planet's surface, 400 km off, and is on screen only for a sliver of the trip.
    /// </summary>
    [Test]
    public void Visitors_ZoomedInOnTheShip_FlyInFromOffScreenOnThePlanetsSide()
    {
        var f = OnTheShip;
        var start = Visitor(0, f);
        var (sx, sy) = OnScreen(f, start);
        Assert.That(sy, Is.GreaterThan(f.HeightPx + CargoShuttle.VisitorLengthM / 2 * f.Ppm), "starts wholly off screen below (starboard)");
        Assert.That(sy, Is.LessThan(f.HeightPx + 3 * CargoShuttle.VisitorLengthM * f.Ppm), "just off it, not 400 km away");
        Assert.That(sx, Is.EqualTo(f.CentreX).Within(CargoShuttle.VisitorLengthM), "on the line to the planet");
        Assert.That(OnScreen(f, Visitor(0.9999, f)).Y, Is.GreaterThan(f.HeightPx), "and ends the trip off screen there");
        var docked = Visitor(0.5, f);
        Assert.That(docked.Y, Is.EqualTo(-11).Within(CargoShuttle.VisitorLengthM), "stopped beside the hull half way");

        int seen = 0, seenUnclamped = 0, steps = 2000;
        double reach = Math.Abs(start.Y - docked.Y), biggest = 0;
        var last = start;
        for (int i = 0; i <= steps; i++)
        {
            double phase = i / (double)steps * 0.9999;
            var p = Visitor(phase, f);
            if (Seen(f, p))
                seen++;
            if (Seen(f, Visitor(phase, null)))
                seenUnclamped++;
            biggest = Math.Max(biggest, Math.Abs(p.Y - last.Y));
            last = p;
        }
        Assert.That(seen, Is.GreaterThan(0.7 * steps), "on screen most of the round trip");
        Assert.That(seenUnclamped, Is.LessThan(0.3 * steps), "the old way (planet's surface as the far end): seen a sliver at the dock");
        Assert.That(biggest, Is.LessThan(0.01 * reach), "flies smoothly (no jump)");
    }

    [Test]
    public void Visitors_PlanetOnScreen_FlyFromItsSurface()
    {
        // Zoomed out: 10 km a pixel, the planet's near side well on screen.
        var f = OnTheShip with { Ppm = 1e-4 };
        var start = Visitor(0, f);
        Assert.That(start.Y, Is.EqualTo(-(EarthCentreM - EarthRadiusM - CargoShuttle.VisitorLengthM)).Within(CargoShuttle.VisitorLengthM),
            "from the planet's surface, a shuttle length up");
        Assert.That(Visitor(0, null).Y, Is.EqualTo(start.Y).Within(1e-6), "as without the view");
    }

    [Test]
    public void Visitors_Tilted_StillComeInFromJustOffScreen()
    {
        var f = OnTheShip with { Tilt = 55 * Math.PI / 180, Heading = 0.4 };
        var (sx, sy) = OnScreen(f, Visitor(0, f));
        bool off = sx < 0 || sx > f.WidthPx || sy < 0 || sy > f.HeightPx;
        Assert.That(off, Is.True, $"starts off screen ({sx:0}, {sy:0})");
        Assert.That(Math.Max(Math.Max(-sx, sx - f.WidthPx), Math.Max(-sy, sy - f.HeightPx)), Is.LessThan(3 * CargoShuttle.VisitorLengthM),
            "just off it");
    }

    [Test]
    public void Target_PartnerOffScreen_IsJustOffScreenOnItsSide()
    {
        double len = CargoShuttle.LengthM(Bay.VolumeM3);
        var f = OnTheShip;
        var t = CargoShuttle.Target(Bay, Bay.X, -EarthCentreM, EarthRadiusM, f);
        Assert.That(t.X, Is.EqualTo(Bay.X).Within(1e-9));
        Assert.That(-t.Y, Is.EqualTo(540 + len * f.Ppm).Within(1e-6), "the screen's bottom edge, a shuttle length past it");
        var zoomedOut = CargoShuttle.Target(Bay, Bay.X, -EarthCentreM, EarthRadiusM, f with { Ppm = 1e-4 });
        Assert.That(zoomedOut, Is.EqualTo(CargoShuttle.Target(Bay, Bay.X, -EarthCentreM, EarthRadiusM)), "the planet on screen: at it");
        var near = CargoShuttle.Target(Bay, Bay.X, -EarthCentreM, EarthRadiusM, f with { Ppm = 100 });
        Assert.That(-near.Y, Is.EqualTo(Bay.DoorY + 4 * len).Within(1e-9), "never nearer than beside the ship");
    }

    static (double X, double Y) Centre(Mesh3D mesh)
    {
        double x = 0, y = 0;
        int n = mesh.Points.Length / 3;
        for (int i = 0; i < n; i++)
        {
            x += mesh.Points[3 * i];
            y += mesh.Points[3 * i + 1];
        }
        return (x / n, y / n);
    }

    static void Start(Entity ship, Entity colony, ICargoable item)
    {
        var data = new CargoTransferDataDB(ship, colony, new List<(ICargoable, long)> { (item, 100) });
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        ship.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = shipCargoStorageDB });
    }
}
