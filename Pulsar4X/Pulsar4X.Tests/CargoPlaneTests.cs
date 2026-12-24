using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Cargo planes 1222: goods moved between two colonies on one body are flown on the map as cargo planes. The schedule
/// (<see cref="CargoPlaneSchedule"/>), the plane geometry (<see cref="CargoPlane"/>), and the engine's note of a move
/// (<see cref="CargoPlanes"/>) that the map reads until the last plane is home.
/// </summary>
[TestFixture]
public class CargoPlaneTests
{
    static readonly DateTime T0 = new(2050, 1, 1);

    [Test]
    public void Schedule_OnePlanePerLoad_UpToSix_EachFlyingTheSameRoundTrips()
    {
        Assert.That(CargoPlaneSchedule.Planes(50_000), Is.EqualTo(1));
        Assert.That(CargoPlaneSchedule.RoundTrips(50_000), Is.EqualTo(1));
        Assert.That(CargoPlaneSchedule.Planes(250_000), Is.EqualTo(3));
        Assert.That(CargoPlaneSchedule.RoundTrips(250_000), Is.EqualTo(1));
        Assert.That(CargoPlaneSchedule.Planes(1_000_000), Is.EqualTo(CargoPlaneSchedule.MaxPlanes));
        Assert.That(CargoPlaneSchedule.RoundTrips(1_000_000), Is.EqualTo(2), "10 loads over 6 planes");
        Assert.That(CargoPlaneSchedule.RoundTrips(1e12), Is.EqualTo(CargoPlaneSchedule.MaxRoundTrips));
        Assert.That(CargoPlaneSchedule.LegSeconds(5_000_000), Is.EqualTo(20_000));
        Assert.That(CargoPlaneSchedule.LegSeconds(0), Is.EqualTo(CargoPlaneSchedule.MinLegS), "neighbours still get a flight");
    }

    [Test]
    public void Phase_OutThenBack_PlanesLeaveInTurn_AndAllAreHomeAtTheEnd()
    {
        const double leg = 3600;
        Assert.That(CargoPlaneSchedule.Phase(T0, leg, 2, 1, 0, T0), Is.EqualTo((0.0, false)));
        Assert.That(CargoPlaneSchedule.Phase(T0, leg, 2, 1, 0, T0.AddSeconds(leg / 2))!.Value.Along, Is.EqualTo(0.5).Within(1e-9));
        var back = CargoPlaneSchedule.Phase(T0, leg, 2, 1, 0, T0.AddSeconds(leg * 1.25))!.Value;
        Assert.That(back.Returning, Is.True);
        Assert.That(back.Along, Is.EqualTo(0.75).Within(1e-9), "a quarter of the way home");

        Assert.That(CargoPlaneSchedule.Phase(T0, leg, 2, 1, 1, T0.AddSeconds(leg / 2)), Is.Null, "the second plane leaves a round trip over two later");
        Assert.That(CargoPlaneSchedule.Phase(T0, leg, 2, 1, 1, T0.AddSeconds(leg * 1.5))!.Value.Along, Is.EqualTo(0.5).Within(1e-9));

        var end = CargoPlaneSchedule.EndOf(T0, leg, 2, 1);
        Assert.That(end, Is.EqualTo(T0.AddSeconds(leg + 2 * leg)));
        for (int i = 0; i < 2; i++)
            Assert.That(CargoPlaneSchedule.Phase(T0, leg, 2, 1, i, end), Is.Null, "every plane home");
    }

    [Test]
    public void Arc_StartsAndEndsOnTheGround_AndClimbsMidLeg()
    {
        var centre = new Vector3(1e11, 2e10, 0);
        const double r = 6_378_000;
        var from = centre + new Vector3(r, 0, 0);
        var to = centre + new Vector3(0, r, 0);

        Assert.That((CargoPlane.ArcPoint(centre, from, to, 0, r) - from).Length(), Is.LessThan(1e-3));
        Assert.That((CargoPlane.ArcPoint(centre, from, to, 1, r) - to).Length(), Is.LessThan(1e-3));
        var mid = CargoPlane.ArcPoint(centre, from, to, 0.5, r) - centre;
        Assert.That(mid.Length(), Is.EqualTo(r * (1 + CargoPlane.CruiseAltitudeShare)).Within(1));
        Assert.That(Math.Atan2(mid.Y, mid.X), Is.EqualTo(Math.PI / 4).Within(1e-9), "half way along the great circle");
    }

    [Test]
    public void Silhouette_IsClosed_Symmetric_AndPointsItsNoseAlongTheHeading()
    {
        var centre = new Vector2(100, 50);
        var outline = CargoPlane.Silhouette(centre, new Vector2(0, 3), 20);
        Assert.That(outline.First().X, Is.EqualTo(outline.Last().X).Within(1e-9));
        Assert.That(outline.First().Y, Is.EqualTo(outline.Last().Y).Within(1e-9));
        Assert.That(outline[0].X, Is.EqualTo(100).Within(1e-9), "nose straight ahead");
        Assert.That(outline[0].Y, Is.EqualTo(60).Within(1e-9), "half a length forward");
        double span = outline.Max(p => p.X) - outline.Min(p => p.X);
        Assert.That(span, Is.EqualTo(0.96 * 20).Within(1e-9), "wings out to either side");
        Assert.That(outline.Sum(p => p.X - 100), Is.EqualTo(100 - outline[0].X).Within(1e-6), "mirror on both sides");
    }

    [Test]
    public void DrawnLength_IsCheatedUpWhenZoomedOut_AndTrueWhenClose()
    {
        Assert.That(CargoPlane.DrawnLengthPx(1e-6), Is.EqualTo(CargoPlane.MinLengthPx));
        Assert.That(CargoPlane.DrawnLengthPx(1), Is.EqualTo(CargoPlane.LengthM));
    }

    [Test]
    public void Contrail_TrailsBehindTheWayThePlaneFlies()
    {
        var outbound = CargoPlane.ContrailAlongs(0.5, returning: false);
        Assert.That(outbound[0], Is.EqualTo(0.5));
        Assert.That(outbound.Last(), Is.EqualTo(0.5 - CargoPlane.ContrailShare).Within(1e-9));
        var home = CargoPlane.ContrailAlongs(0.5, returning: true);
        Assert.That(home.Last(), Is.EqualTo(0.5 + CargoPlane.ContrailShare).Within(1e-9));
        Assert.That(CargoPlane.ContrailAlongs(0.02, returning: false), Is.All.GreaterThanOrEqualTo(0));
    }

    [Test]
    public void SameBodyMove_IsFlownOnTheMap_UntilTheLastPlaneIsHome()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        var (game, player) = (result!.Value.game, result.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        var company = colonies.Single(c => c.FactionOwnerID == player.Id
            && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        if (!company.TryGetDataBlob<ColonyInfoDB>(out var companyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var earth = companyColonyInfoDB.PlanetEntity;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var second = ColonyFactory.CreateColony(player, factionInfoDB.Species[0], earth);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var iron = playerFactionInfoDB.Data.CargoGoods["iron"];
        if (!second.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TypeStores[iron.CargoTypeID] = new TypeStore(1_000_000_000);
        var projector = new GameProjector(game);
        Assert.That(projector.ProjectEntity(company, player.Id).GetView<CargoPlaneFlightsView>(), Is.Null, "no planes before a move");

        var moved = SameBody.Move(company, second, new List<(ICargoable, long)> { (iron, 250_000) });
        Assert.That(moved[0], Is.GreaterThan(0), "precondition: iron moved");

        var view = projector.ProjectEntity(company, player.Id).GetView<CargoPlaneFlightsView>();
        Assert.That(view, Is.Not.Null);
        var flight = view!.Flights.Single();
        Assert.That(flight.ToColonyId, Is.EqualTo(second.Id));
        Assert.That(flight.PlanetId, Is.EqualTo(earth.Id));
        Assert.That(flight.Planes, Is.EqualTo(CargoPlaneSchedule.Planes(moved[0] * iron.MassPerUnit)));
        Assert.That(flight.LegS, Is.EqualTo(CargoPlaneSchedule.LegSeconds(CargoPlanes.GroundDistanceM(company, second))));
        Assert.That(CargoPlanes.GroundDistanceM(company, second), Is.GreaterThan(0), "two sites apart on Earth");

        var end = CargoPlaneSchedule.EndOf(flight.StartedAt, flight.LegS, flight.Planes, flight.RoundTrips);
        game.TimePulse.TimeStep(end + TimeSpan.FromMinutes(1));
        game.TimePulse.WaitUntilStopped();
        Assert.That(projector.ProjectEntity(company, player.Id).GetView<CargoPlaneFlightsView>(), Is.Null, "every plane home: the map shows none");
    }
}
