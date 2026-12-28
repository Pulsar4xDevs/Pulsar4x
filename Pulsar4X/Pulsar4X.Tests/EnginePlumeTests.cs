using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Plumes job: ship engine plumes on the map and in the 3D views, from each engine's nozzle, as long and bright as the share of
/// full thrust the engines fire at (<see cref="NewtonMoveView.ThrottleFraction"/>), none while they are idle; the missile plume
/// (map-zoom job) built by the same code and looking as it did.
/// </summary>
[TestFixture]
[NonParallelizable]
public class EnginePlumeTests
{
    static readonly EngineNozzle Astern = new(-10, 4, 0.5, -1, 0, 0, 1.5);

    [Test]
    public void ShipPlume_IsNone_AtZeroThrust_AndGrowsAndBrightensWithThrust()
    {
        Assert.That(EnginePlume.ShipLengthM(1.5, 0), Is.EqualTo(0), "idle: no plume");
        Assert.That(EnginePlume.ShipLengthM(1.5, -0.2), Is.EqualTo(0));
        Assert.That(EnginePlume.ShipLengthM(1.5, double.NaN), Is.EqualTo(0));
        Assert.That(EnginePlume.Glow(0), Is.EqualTo(0));

        Assert.That(EnginePlume.ShipLengthM(1.5, 1), Is.EqualTo(EnginePlume.ShipPlumeDiameters * 3).Within(1e-12), "full thrust: 8 lip diameters");
        Assert.That(EnginePlume.ShipLengthM(1.5, 2), Is.EqualTo(EnginePlume.ShipLengthM(1.5, 1)), "capped at full thrust");
        Assert.That(EnginePlume.ShipLengthM(3, 1), Is.EqualTo(2 * EnginePlume.ShipLengthM(1.5, 1)).Within(1e-12), "a bigger nozzle, a longer plume");
        Assert.That(EnginePlume.ShipLengthM(1.5, 0.25), Is.EqualTo(0.5 * EnginePlume.ShipLengthM(1.5, 1)).Within(1e-12), "by the square root of the throttle");
        Assert.That(EnginePlume.ShipLengthM(1.5, 1e-6), Is.EqualTo(EnginePlume.MinLengthShare * EnginePlume.ShipLengthM(1.5, 1)).Within(1e-12),
            "a trickle still shows");
        Assert.That(EnginePlume.Glow(1), Is.EqualTo(1).Within(1e-12));
        Assert.That(EnginePlume.Glow(1e-6), Is.EqualTo(EnginePlume.MinGlow).Within(1e-5));

        double lastLength = 0, lastGlow = 0;
        foreach (double t in new[] { 0.05, 0.1, 0.3, 0.6, 1.0 })
        {
            Assert.That(EnginePlume.ShipLengthM(1.5, t), Is.GreaterThan(lastLength), $"longer at {t}");
            Assert.That(EnginePlume.Glow(t), Is.GreaterThan(lastGlow), $"brighter at {t}");
            lastLength = EnginePlume.ShipLengthM(1.5, t);
            lastGlow = EnginePlume.Glow(t);
        }
    }

    [Test]
    public void WithPlumes_Idle_IsTheModelItself_Firing_AddsAPlumeAstOfEachNozzle()
    {
        var hull = MissileModel.Body(TrueScaleOutline.MissileOutline(20, 4));
        Assert.That(EnginePlume.WithPlumes(hull, new[] { Astern }, 0), Is.SameAs(hull), "no plume at zero thrust");
        Assert.That(EnginePlume.WithPlumes(hull, Array.Empty<EngineNozzle>(), 1), Is.SameAs(hull), "no nozzles, no plume");
        Assert.That(EnginePlume.PlumesOnly(new[] { Astern }, 0), Is.Null);

        var second = Astern with { Y = -4 };
        var full = EnginePlume.WithPlumes(hull, new[] { Astern, second }, 1);
        var half = EnginePlume.WithPlumes(hull, new[] { Astern, second }, 0.3);
        Assert.That(full.TriangleCount, Is.GreaterThan(hull.TriangleCount));
        Assert.That(full.Parts.Count(EnginePlume.IsPlume), Is.EqualTo(full.TriangleCount - hull.TriangleCount), "every added triangle is plume");
        for (int layer = 0; layer < EnginePlume.Layers; layer++)
            for (int band = 0; band < EnginePlume.Bands; band++)
                Assert.That(full.Parts.Count(p => p == EnginePlume.VacuumBand(layer, band)), Is.GreaterThan(0), $"layer {layer} band {band}");

        // The plume corners: aft of the nozzle, the farthest at the nozzle plus the plume's length, round each nozzle's axis, the
        // veil fanning out to VeilSpread times the gas's radius at the nozzle.
        var corners = PlumeCorners(full, hull).ToList();
        Assert.That(corners.Min(c => c.x), Is.EqualTo(Astern.X - EnginePlume.ShipLengthM(Astern.RadiusM, 1)).Within(1e-3));
        Assert.That(corners.Max(c => c.x), Is.EqualTo(Astern.X).Within(1e-4), "nothing ahead of the nozzle");
        Assert.That(corners.Max(c => c.z), Is.GreaterThan(Astern.Z)
            .And.LessThanOrEqualTo(Astern.Z + EnginePlume.VeilSpread * EnginePlume.LipShare * Astern.RadiusM + 1e-9));
        Assert.That(corners.Count(c => c.y > 0), Is.EqualTo(corners.Count / 2), "one plume per nozzle");
        Assert.That(PlumeCorners(half, hull).Min(c => c.x), Is.GreaterThan(corners.Min(c => c.x)), "shorter at part thrust");
    }

    /// <summary>
    /// Plume upgrade 1222: a ship's plume is a vacuum plume. No ambient pressure, so no Mach diamonds: along the exhaust the plume and
    /// veil only ever widen (no waist and re-widening, no shock rings), the white-hot core is short and closes, the layers nest (core
    /// inside plume inside veil), and every layer fades downstream and outward.
    /// </summary>
    [Test]
    public void ShipPlume_IsAVacuumPlume_NoShockDiamonds_LayersNestAndFade()
    {
        var plume = EnginePlume.PlumesOnly(new[] { Astern }, 1)!;
        double len = EnginePlume.ShipLengthM(Astern.RadiusM, 1);
        // Each layer's ring radii, by distance aft of the nozzle.
        var rings = new Dictionary<int, SortedDictionary<double, double>>();
        for (int k = 0; k < plume.TriangleCount; k++)
        {
            var (layer, _) = EnginePlume.LayerBandOf(plume.Parts[k]);
            var radii = rings.TryGetValue(layer, out var r) ? r : rings[layer] = new SortedDictionary<double, double>();
            for (int v = 0; v < 3; v++)
            {
                int i = plume.Triangles[3 * k + v];
                double s = Math.Round(Astern.X - plume.Points[3 * i], 6);
                double radius = Math.Sqrt(Math.Pow(plume.Points[3 * i + 1] - Astern.Y, 2) + Math.Pow(plume.Points[3 * i + 2] - Astern.Z, 2));
                radii[s] = Math.Max(radii.GetValueOrDefault(s), radius);
            }
        }
        Assert.That(rings.Keys, Is.EquivalentTo(new[] { EnginePlume.CoreLayer, EnginePlume.PlumeLayer, EnginePlume.VeilLayer }));
        foreach (int layer in new[] { EnginePlume.PlumeLayer, EnginePlume.VeilLayer })
        {
            var radii = rings[layer].Values.ToList();
            for (int k = 1; k < radii.Count; k++)
                Assert.That(radii[k], Is.GreaterThanOrEqualTo(radii[k - 1] - 1e-9), $"layer {layer} widens smoothly: no shock diamond");
        }
        Assert.That(rings[EnginePlume.CoreLayer].Keys.Max(), Is.LessThan(0.3 * len), "the white-hot core is right at the nozzle");
        Assert.That(rings[EnginePlume.CoreLayer].Values.Last(), Is.EqualTo(0).Within(1e-9), "the core closes");
        Assert.That(rings[EnginePlume.VeilLayer].Keys.Max(), Is.EqualTo(len).Within(1e-6), "the veil is the plume's length");
        Assert.That(rings[EnginePlume.PlumeLayer].Values.Max(), Is.LessThan(rings[EnginePlume.VeilLayer].Values.Max()), "the veil is the widest");
        Assert.That(rings[EnginePlume.CoreLayer].Values.Max(), Is.LessThan(rings[EnginePlume.PlumeLayer].Values.Max()), "the core inside the plume");

        for (int layer = 0; layer < EnginePlume.Layers; layer++)
            for (int band = 0; band < EnginePlume.Bands; band++)
            {
                if (band > 0)
                    Assert.That(EnginePlume.BandOpacity(layer, band), Is.LessThan(EnginePlume.BandOpacity(layer, band - 1)), "fades downstream");
                if (layer > 0)
                    Assert.That(EnginePlume.BandOpacity(layer, band), Is.LessThan(EnginePlume.BandOpacity(layer - 1, band)), "fades outward");
            }
    }

    [Test]
    public void PlumeShimmer_IsDeterministic_SmallAndSmooth()
    {
        double least = double.MaxValue, most = double.MinValue;
        for (double t = 0; t < 10; t += 0.01)
            for (int layer = 0; layer < EnginePlume.Layers; layer++)
                for (int band = 0; band < EnginePlume.Bands; band++)
                {
                    double s = EnginePlume.Shimmer(t, layer, band);
                    Assert.That(EnginePlume.Shimmer(t, layer, band), Is.EqualTo(s), "the same time, the same flicker");
                    least = Math.Min(least, s);
                    most = Math.Max(most, s);
                    // Smooth: a 60 fps frame moves it only a little (no strobing).
                    Assert.That(Math.Abs(EnginePlume.Shimmer(t + 1.0 / 60, layer, band) - s), Is.LessThan(0.25 * EnginePlume.ShimmerAmplitude));
                }
        Assert.That(least, Is.GreaterThanOrEqualTo(1 - EnginePlume.ShimmerAmplitude - 1e-12));
        Assert.That(most, Is.LessThanOrEqualTo(1 + EnginePlume.ShimmerAmplitude + 1e-12));
        Assert.That(most - least, Is.GreaterThan(EnginePlume.ShimmerAmplitude), "it does flicker");
        Assert.That(EnginePlume.Shimmer(1.3, 1, 0), Is.Not.EqualTo(EnginePlume.Shimmer(1.3, 1, 2)), "the phase runs downstream");

        foreach (byte part in Enumerable.Range(EnginePlume.VacuumBandFirst, EnginePlume.Layers * EnginePlume.Bands).Select(p => (byte)p))
        {
            var (_, _, _, a) = EnginePlume.VacuumColour(part, 1, 2.5, EnginePlume.Propellant.Methalox);
            Assert.That(a, Is.InRange(0f, 1f));
            Assert.That(EnginePlume.VacuumColour(part, 0, 2.5, EnginePlume.Propellant.Methalox).A, Is.Zero, "idle: no glow");
        }
    }

    [Test]
    public void PlumeTint_FollowsThePropellant_WithACleanDefault()
    {
        Assert.That(EnginePlume.PropellantOf("methalox"), Is.EqualTo(EnginePlume.Propellant.Methalox));
        Assert.That(EnginePlume.PropellantOf("Hydrolox"), Is.EqualTo(EnginePlume.Propellant.Hydrolox));
        Assert.That(EnginePlume.PropellantOf("kerolox"), Is.EqualTo(EnginePlume.Propellant.Kerolox));
        Assert.That(EnginePlume.PropellantOf("xenon"), Is.EqualTo(EnginePlume.Propellant.Electric));
        Assert.That(EnginePlume.PropellantOf(null), Is.EqualTo(EnginePlume.Propellant.Default));
        Assert.That(EnginePlume.PropellantOf("water"), Is.EqualTo(EnginePlume.Propellant.Default));

        var methalox = EnginePlume.Tint(EnginePlume.Propellant.Methalox);
        var kerolox = EnginePlume.Tint(EnginePlume.Propellant.Kerolox);
        var ion = EnginePlume.Tint(EnginePlume.Propellant.Electric);
        Assert.That(methalox.B, Is.GreaterThan(methalox.R), "methalox burns blue-violet");
        Assert.That(kerolox.R, Is.GreaterThan(kerolox.B), "kerolox burns warm amber");
        Assert.That(ion.B, Is.GreaterThan(ion.R).And.GreaterThanOrEqualTo(ion.G), "an ion drive glows cyan-blue");
        var core = EnginePlume.CoreColour(kerolox);
        Assert.That(Math.Min(core.R, Math.Min(core.G, core.B)), Is.GreaterThan(0.85f), "the core is white-hot whatever the fuel");
    }

    [Test]
    public void APlume_PointsAlongItsNozzlesExhaust_EvenSideways()
    {
        var side = new EngineNozzle(1, 2, 0, 0, 1, 0, 0.5);
        var plume = EnginePlume.PlumesOnly(new[] { side }, 1)!;
        double len = EnginePlume.ShipLengthM(0.5, 1);
        var ys = Enumerable.Range(0, plume.Points.Length / 3).Select(i => plume.Points[3 * i + 1]).ToList();
        Assert.That(ys.Max(), Is.EqualTo(2 + len).Within(1e-3));
        Assert.That(ys.Min(), Is.EqualTo(2).Within(1e-4));
        // Outward normals: each triangle faces away from the plume's axis (the line x = 1, z = 0).
        for (int k = 0; k < plume.TriangleCount; k++)
        {
            int a = plume.Triangles[3 * k];
            double cx = plume.Points[3 * a] - 1, cz = plume.Points[3 * a + 2];
            Assert.That(plume.Normals[3 * k] * cx + plume.Normals[3 * k + 2] * cz, Is.GreaterThanOrEqualTo(-1e-4), $"triangle {k}");
        }
    }

    [Test]
    public void MissilePlume_IsBuiltByTheSharedCode_AndLooksAsBefore()
    {
        // The map-zoom job's missile plume, built as it was (revolved about X behind the tail), against the shared builder's.
        var outline = TrueScaleOutline.MissileOutline(4, 0.4);
        const double plume = 1.2;
        var now = MissileModel.WithPlume(outline, plume);
        double minX = Enumerable.Range(0, outline.Length / 2).Min(i => outline[2 * i]);
        double maxX = Enumerable.Range(0, outline.Length / 2).Max(i => outline[2 * i]);
        double nozzle = 0.7 * MissileModel.RadiusAt(outline, minX + 1e-3 * (maxX - minX));
        var b = new ModelMeshBuilder();
        b.Add(MissileModel.Body(outline));
        b.Revolve(new[] { minX, minX - 0.12 * plume, minX - 0.35 * plume, minX - 0.7 * plume, minX - plume },
            new[] { nozzle, nozzle * 1.8, nozzle * 1.6, nozzle * 0.8, 0 }, MissileModel.PlumeOuter, firstSections: 2, firstPart: MissileModel.PlumeCore);
        var before = b.ToMesh();
        Assert.That(now.Points, Is.EqualTo(before.Points));
        Assert.That(now.Triangles, Is.EqualTo(before.Triangles));
        Assert.That(now.Normals, Is.EqualTo(before.Normals));
        Assert.That(now.Parts, Is.EqualTo(before.Parts));
        Assert.That(MissileModel.PlumeCore, Is.EqualTo(EnginePlume.PlumeCore));
        Assert.That(MissileModel.IsPlume(MissileModel.PlumeOuter), Is.True);
        Assert.That(MissileModel.IsPlume(ShipMapModel.Hull), Is.False);
    }

    [Test]
    public void FlatNozzles_SitAtTheAftEdgeOfEachEnginePart()
    {
        var parts = new List<ExternalPartShape>
        {
            // Two zones of one engine: the bell (x -12..-10, y 1..3), and a collar ahead of it.
            new(ExternalPartKind.Engine, false, new double[] { -12, 1, -10, 1, -10, 3, -12, 3 }, -1, 0, "eng-1"),
            new(ExternalPartKind.Engine, false, new double[] { -10, 1.5, -9, 1.5, -9, 2.5, -10, 2.5 }, -1, 0, "eng-1"),
            new(ExternalPartKind.Engine, false, new double[] { -12, -3, -10, -3, -10, -1, -12, -1 }, -1, 0, "eng-2"),
            new(ExternalPartKind.Radiator, true, new double[] { 0, 5, 2, 5, 2, 9, 0, 9 }),
        };
        var nozzles = EnginePlume.FlatNozzles(parts);
        Assert.That(nozzles, Has.Count.EqualTo(2), "one per engine, none for the radiator");
        Assert.That(nozzles[0].X, Is.EqualTo(-12).Within(1e-9));
        Assert.That(nozzles[0].Y, Is.EqualTo(2).Within(1e-9));
        Assert.That(nozzles[0].RadiusM, Is.EqualTo(1).Within(1e-9));
        Assert.That((nozzles[0].AftX, nozzles[0].AftY), Is.EqualTo((-1.0, 0.0)));
        Assert.That(nozzles[1].Y, Is.EqualTo(-2).Within(1e-9));

        var flame = EnginePlume.FlatFlame(nozzles[0], 1)!;
        Assert.That(flame.Where((_, i) => i % 2 == 0).Min(), Is.EqualTo(-12 - EnginePlume.ShipLengthM(1, 1)).Within(1e-9));
        Assert.That(EnginePlume.FlatFlame(nozzles[0], 0), Is.Null, "idle: no flame");
        Assert.That(EnginePlume.FlatNozzles(null), Is.Empty);
    }

    [Test]
    public void ShipModels_CarryTheirEnginesNozzles_AftAndPointingAstern()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        var designs = created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Select(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design).Where(d => d?.Layout != null).Distinct().ToList();
        int withNozzles = 0;
        foreach (var design in designs)
        {
            var model = ShipMapModels.Of(design!, data)!;
            if (model.Nozzles.Count == 0)
                continue;
            withNozzles++;
            double hullMinX = Enumerable.Range(0, model.Fine.Points.Length / 3).Min(i => model.Fine.Points[3 * i]);
            double hullMaxX = Enumerable.Range(0, model.Fine.Points.Length / 3).Max(i => model.Fine.Points[3 * i]);
            foreach (var n in model.Nozzles)
            {
                Assert.That(n.AftX, Is.LessThan(-0.9), $"{design!.Name}: the exhaust leaves astern");
                Assert.That(Math.Sqrt(n.AftX * n.AftX + n.AftY * n.AftY + n.AftZ * n.AftZ), Is.EqualTo(1).Within(1e-9));
                Assert.That(n.RadiusM, Is.GreaterThan(0));
                Assert.That(n.X, Is.LessThan(hullMinX + 0.5 * (hullMaxX - hullMinX)), $"{design.Name}: the nozzle is in the aft half");
                Assert.That(n.X, Is.GreaterThanOrEqualTo(hullMinX - 1e-3), $"{design.Name}: the nozzle is the model's aft end or inside it");
            }
            TestContext.Out.WriteLine($"{design!.Name}: {model.Nozzles.Count} nozzles, "
                + string.Join("; ", model.Nozzles.Select(n => FormattableString.Invariant($"({n.X:0.##}, {n.Y:0.##}, {n.Z:0.##}) r {n.RadiusM:0.##}"))));
        }
        Assert.That(withNozzles, Is.GreaterThan(0), "some design has engines with nozzles");
    }

    [Test]
    public void Snapshot_ThrottleFraction_IsZeroIdle_AndOneWhileANewtonianBurnFires()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Plume Test");
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assume.That(newtonThrustAbilityDB.ThrustInNewtons, Is.GreaterThan(0));
        var projector = new GameProjector(kit.Game);
        Assert.That(EngineThrottle.Of(ship), Is.EqualTo(0), "parked in orbit: idle");

        var move = new NewtonMoveDB(kit.Planet, new Vector3(0, 7000, 0));
        ship.SetDataBlob(move);
        move.ActionOnDateTime = ship.StarSysDateTime;
        var coasting = projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonMoveView>()!;
        Assert.That(coasting.Burning, Is.False);
        Assert.That(coasting.ThrottleFraction, Is.EqualTo(0), "coasting: no plume");
        Assert.That(EngineThrottle.Of(ship), Is.EqualTo(0));

        move.ManuverDeltaV = new Vector3(0, 50, 0);
        var burning = projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonMoveView>()!;
        Assert.That(burning.Burning, Is.True);
        Assert.That(burning.ThrottleFraction, Is.EqualTo(1), "a Newtonian burn fires at full thrust");
        Assert.That(EngineThrottle.Of(ship), Is.EqualTo(1));

        move.ActionOnDateTime = ship.StarSysDateTime + TimeSpan.FromHours(1);
        var waiting = projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonMoveView>()!;
        Assert.That(waiting.Burning, Is.False, "a burn set for later has not lit yet");
        Assert.That(waiting.ThrottleFraction, Is.EqualTo(0));
    }

    /// <summary>
    /// Zoomed plumes 1220: a player manoeuvre (transfer, circularise, change of altitude, match orbit) burns on NewtonSimpleMoveDB,
    /// projected as NewtonSimpleMoveView. Its plume lights only while the burn runs: not before its time, not once it is complete
    /// or failed, and the ship is back on its orbit (no view) when the burn is done.
    /// </summary>
    [Test]
    public void Snapshot_ManoeuvreBurn_LightsOnlyWhileItRuns()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Manoeuvre Plume Test");
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assume.That(shipNewtonThrustAbilityDB.ThrustInNewtons, Is.GreaterThan(0));
        var projector = new GameProjector(kit.Game);
        var now = ship.StarSysDateTime;
        var parent = ship.GetSOIParentEntity()!;
        if (!ship.TryGetDataBlob<Pulsar4X.Orbits.OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Orbits.OrbitDB));
        double r = orbitDB.SemiMajorAxis;
        Assert.That(ChangeOrbitalAltitudeAction.TryPlanBurns(ship, r * 1.05, now, out var burns, out string reason), Is.True, reason);
        var (start, end, _) = burns[0];

        var later = new NewtonSimpleMoveDB(parent, start, end, now + TimeSpan.FromHours(1));
        Assert.That(EngineThrottle.Burning(later, now), Is.False, "waiting for its window");
        ship.SetDataBlob(later);
        var waiting = projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonSimpleMoveView>()!;
        Assert.That(waiting.Burning, Is.False);
        Assert.That(waiting.ThrottleFraction, Is.EqualTo(0));

        // Fuel for the burn (the kit's ship flies dry).
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!kit.Faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var fuel = factionInfoDB.Data.CargoGoods.GetAny(thrust.FuelType);
        Pulsar4X.Storage.CargoTransferProcessor.AddRemoveCargoMass(ship, fuel!, 5000);
        var burn = new NewtonSimpleMoveDB(parent, start, end, now);
        ship.SetDataBlob(burn);
        var running = projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonSimpleMoveView>()!;
        Assert.That(running.Burning, Is.True, "its time has come: the engines fire");
        Assert.That(running.ThrottleFraction, Is.EqualTo(1), "it burns at the engines' full rate");
        Assert.That(projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonMoveView>(), Is.Null, "not the other Newtonian view");

        // One second of the burn on: still burning (the burn is longer than a second).
        NewtonSimpleProcessor.ProcessEntity(ship, now + TimeSpan.FromSeconds(1));
        Assert.That(burn.IsComplete || burn.IsFailed, Is.False, $"fuel {burn.FuelTotal} kg, burned {burn.FuelBurned} kg");
        Assert.That(projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonSimpleMoveView>()!.Burning, Is.True);

        burn.IsFailed = true;
        Assert.That(projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonSimpleMoveView>()!.Burning, Is.False, "failed: out");
        burn.IsFailed = false;
        burn.IsComplete = true;
        Assert.That(projector.ProjectEntity(ship, kit.Faction.Id).GetView<NewtonSimpleMoveView>()!.Burning, Is.False, "complete: out");
        burn.IsComplete = false;

        // Run to the end: the ship is back on an orbit, no manoeuvre view, no plume.
        NewtonSimpleProcessor.ProcessEntity(ship, now + TimeSpan.FromDays(1));
        Assert.That(ship.HasDataBlob<NewtonSimpleMoveDB>(), Is.False, "the finished burn leaves the ship on its orbit");
        var after = projector.ProjectEntity(ship, kit.Faction.Id);
        Assert.That(after.GetView<NewtonSimpleMoveView>(), Is.Null);
        Assert.That(after.GetView<NewtonMoveView>(), Is.Null);
    }

    [Test]
    public void ReplayModelNozzles_CountOnlyEngineBells_NotAWarpRing()
    {
        var bell = new Pulsar4X.Damage.Abstractions.ReplaySolid3D(new Pulsar4X.Damage.Abstractions.ZoneSolid3D(Pulsar4X.Damage.Abstractions.SolidForm.Bell,
            new Pulsar4X.Damage.Abstractions.Vec3d(-9, 1, 0.5), new Pulsar4X.Damage.Abstractions.Vec3d(1, 0, 0), 2, 3, 3, 1)
        {
            Profile = new[] { new Pulsar4X.Damage.Abstractions.Vec2d(0, 1), new Pulsar4X.Damage.Abstractions.Vec2d(1, 0.4) },
        }, 0, 1, null, false);
        var ring = new Pulsar4X.Damage.Abstractions.ReplaySolid3D(new Pulsar4X.Damage.Abstractions.ZoneSolid3D(Pulsar4X.Damage.Abstractions.SolidForm.Torus,
            new Pulsar4X.Damage.Abstractions.Vec3d(0, 0, 0), new Pulsar4X.Damage.Abstractions.Vec3d(1, 0, 0), 1, 20, 20, 10), 0, 1, null, false);
        var model = new Pulsar4X.Damage.Abstractions.ReplayModel3D(Array.Empty<Pulsar4X.Damage.Abstractions.Vec3d>(),
            Array.Empty<Pulsar4X.Damage.Abstractions.ReplayPlate3D>(), new[]
            {
                new Pulsar4X.Damage.Abstractions.ReplayModule3D("e1", "Drive", "Engine", default, default, 10) { Solids = new[] { bell } },
                new Pulsar4X.Damage.Abstractions.ReplayModule3D("w1", "Warp", "Engine", default, default, 10) { Solids = new[] { ring } },
                new Pulsar4X.Damage.Abstractions.ReplayModule3D("t1", "Tank", "FuelTank", default, default, 10) { Solids = new[] { bell with { } } },
            }, 20, 6, 6);
        var nozzles = EngineNozzles.Of(model);
        Assert.That(nozzles, Has.Count.EqualTo(1));
        var n = nozzles[0];
        Assert.That((n.X, n.Y, n.Z), Is.EqualTo((-10.0, 1.0, 0.5)), "the lip: the bell's aft end");
        Assert.That((n.AftX, n.AftY, n.AftZ), Is.EqualTo((-1.0, 0.0, 0.0)));
        Assert.That(n.RadiusM, Is.EqualTo(1.5).Within(1e-12), "the lip's full width");
        Assert.That(EngineNozzles.Of(null), Is.Empty);
    }

    static IEnumerable<(double x, double y, double z)> PlumeCorners(Mesh3D withPlume, Mesh3D model)
    {
        for (int i = model.Points.Length / 3; i < withPlume.Points.Length / 3; i++)
            yield return (withPlume.Points[3 * i], withPlume.Points[3 * i + 1], withPlume.Points[3 * i + 2]);
    }
}
