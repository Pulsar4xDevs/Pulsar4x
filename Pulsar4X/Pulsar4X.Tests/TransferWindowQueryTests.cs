using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine.Api;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

[TestFixture]
[NonParallelizable]
public class TransferWindowQueryTests
{
    const double Au = 149597870700;
    const double MuSun = 1.32712440018e20;
    const double Day = 86400;

    [Test]
    public void EarthOrigin_InSol_MarsWindowLunaAnyTime()
    {
        var (game, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var mars = Body(sol, "Mars");
        var luna = Body(sol, "Luna");
        var now = sol.StarSysDateTime;

        var table = TransferWindowQuery.Compute(earth, now, parallel: false);
        Assert.That(table.Reason, Is.Empty);
        foreach (var row in table.Targets.Where(r => r.TargetId == mars.Id || r.TargetId == luna.Id))
            TestContext.WriteLine(row);
        Assert.That(table.Targets.Any(r => r.TargetId == earth.Id), Is.False, "origin is not a target");

        var m = table.Targets.Single(r => r.TargetId == mars.Id);
        Assert.That(m.Status, Is.EqualTo(TransferWindowStatus.Window), m.Reason);
        Assert.That(m.SynodicPeriod!.Value.TotalDays, Is.InRange(760, 800));
        Assert.That(m.TimeToWindow!.Value, Is.GreaterThanOrEqualTo(TimeSpan.Zero).And.LessThan(m.SynodicPeriod.Value));
        Assert.That(m.WindowAt, Is.EqualTo(now + m.TimeToWindow.Value));
        Assert.That(m.TransferTime!.Value.TotalDays, Is.InRange(230, 290));
        Assert.That(m.DeltaV, Is.InRange(4000, 8000), "low Earth orbit to low Mars orbit");

        // At the window Mars leads Earth by the Hohmann phase angle.
        double phase = Angle(mars, m.WindowAt!.Value) - Angle(earth, m.WindowAt.Value);
        if (!mars.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!earth.TryGetDataBlob<OrbitDB>(out var earthOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!mars.TryGetDataBlob<OrbitDB>(out var marsOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double required = HohmannWindow.RequiredPhase(
            orbitDB.GravitationalParameter_m3S2,
            earthOrbitDB.SemiMajorAxis, marsOrbitDB.SemiMajorAxis);
        Assert.That(Math.Abs(HohmannWindow.WrapPi(phase - required)) * 180 / Math.PI, Is.LessThan(3));

        var l = table.Targets.Single(r => r.TargetId == luna.Id);
        Assert.That(l.Status, Is.EqualTo(TransferWindowStatus.AnyTime), l.Reason);
        Assert.That(l.TimeToWindow, Is.EqualTo(TimeSpan.Zero));
        Assert.That(l.DeltaV, Is.InRange(3000, 5000), "trans-lunar injection plus capture");
        Assert.That(l.TransferTime!.Value.TotalDays, Is.InRange(3, 7));

        // From Luna, Mars's window is Earth's.
        var fromLuna = TransferWindowQuery.Compute(luna, now, parallel: false);
        var lm = fromLuna.Targets.Single(r => r.TargetId == mars.Id);
        Assert.That(lm.Status, Is.EqualTo(TransferWindowStatus.Window));
        Assert.That(lm.Reason, Does.Contain("Earth to Mars"));
        Assert.That(lm.WindowAt, Is.EqualTo(m.WindowAt));
        var le = fromLuna.Targets.Single(r => r.TargetId == earth.Id);
        Assert.That(le.Status, Is.EqualTo(TransferWindowStatus.AnyTime), le.Reason);
    }

    [Test]
    public void Get_IsCached_RollsPassedWindowsForward_AndInvalidates()
    {
        var (game, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var t0 = sol.StarSysDateTime;
        TransferWindowQuery.Invalidate(game);

        var first = TransferWindowQuery.Get(earth, t0);
        Assert.That(first.ComputedAt, Is.EqualTo(t0));
        // A window that opens well inside MaxAge (Mercury's synodic period is ~116 days).
        var m0 = first.Targets
            .Where(r => r.Status == TransferWindowStatus.Window && r.WindowAt < t0 + TransferWindowQuery.MaxAge - TimeSpan.FromDays(2))
            .OrderBy(r => r.WindowAt).First();

        var later = t0 + TimeSpan.FromDays(10);
        var second = TransferWindowQuery.Get(earth, later);
        Assert.That(second.ComputedAt, Is.EqualTo(t0), "cache hit");
        Assert.That(second.AsOf, Is.EqualTo(later));
        var m1 = second.Targets.Single(r => r.TargetId == m0.TargetId);
        Assert.That(m1.TimeToWindow, Is.EqualTo(m1.WindowAt - later));

        // Past the window: the next one is a whole synodic period later, still from the cache.
        var past = m0.WindowAt!.Value + TimeSpan.FromDays(1);
        var rolled = TransferWindowQuery.Get(earth, past).Targets.Single(r => r.TargetId == m0.TargetId);
        Assert.That(rolled.WindowAt, Is.EqualTo(m0.WindowAt + m0.SynodicPeriod));
        Assert.That(TransferWindowQuery.Get(earth, past).ComputedAt, Is.EqualTo(t0));

        TransferWindowQuery.Invalidate(game, sol.ID);
        Assert.That(TransferWindowQuery.Get(earth, later).ComputedAt, Is.EqualTo(later), "recomputed after Invalidate");
        Assert.That(TransferWindowQuery.Get(earth, t0).ComputedAt, Is.EqualTo(t0), "an earlier date (a load) recomputes");
        var old = t0 + TransferWindowQuery.MaxAge;
        Assert.That(TransferWindowQuery.Get(earth, old).ComputedAt, Is.EqualTo(old), "recomputed after MaxAge");
    }

    [Test]
    public void Parallel_EqualsSequential()
    {
        var (_, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var now = sol.StarSysDateTime;
        var sequential = TransferWindowQuery.Compute(earth, now, parallel: false);
        var parallel = TransferWindowQuery.Compute(earth, now, parallel: true);
        Assert.That(sequential.Targets.Count, Is.GreaterThan(5));
        Assert.That(parallel.Targets, Is.EqualTo(sequential.Targets));
    }

    [Test]
    public void Api_DefaultsToStartColony_AndNamesTargets()
    {
        var (game, sol) = StartEarlyTech();
        var server = new EngineGameServer(game);
        try
        {
            var faction = game.Factions.Values.First(f => f.Id != game.GameMasterFaction.Id
                && (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).Colonies.Count > 0);
            var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;
            var earth = Body(sol, "Earth");
            var mars = Body(sol, "Mars");

            var table = server.PreviewTransferWindows(session, sol.ID);
            Assert.That(table.Reason, Is.Empty);
            Assert.That(table.OriginId, Is.EqualTo(earth.Id), "start colony is on Earth");
            Assert.That(table.Targets.Single(r => r.TargetId == mars.Id).TargetName, Is.EqualTo("Mars"));

            var fromMars = server.PreviewTransferWindows(session, sol.ID, mars.Id);
            Assert.That(fromMars.OriginId, Is.EqualTo(mars.Id));
            Assert.That(fromMars.Targets.Single(r => r.TargetId == earth.Id).Status, Is.EqualTo(TransferWindowStatus.Window));

            Assert.That(server.PreviewTransferWindows(session, "no-such-system").Reason, Is.EqualTo("system not known"));
        }
        finally
        {
            server.Dispose();
        }
    }


    [Test]
    public void LowThrust_EarthToMars_IsAnyTimeEdelbaum()
    {
        var (game, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var mars = Body(sol, "Mars");
        var luna = Body(sol, "Luna");
        var now = sol.StarSysDateTime;
        // 0.001 m/s², 30 km/s exhaust: typical ion-scale, well under the 0.01 m/s² cutoff.
        const double mass = 10000, thrust = 10, ve = 30000, burn = 10.0 / 30000;

        var hohmann = TransferWindowQuery.Compute(earth, now, parallel: false);
        var low = TransferWindowQuery.Compute(earth, now, parallel: false, thrust, mass, ve, burn);
        Assert.That(hohmann.LowThrust, Is.False);
        Assert.That(low.LowThrust, Is.True);

        var hm = hohmann.Targets.Single(r => r.TargetId == mars.Id);
        var lm = low.Targets.Single(r => r.TargetId == mars.Id);
        Assert.That(lm.Status, Is.EqualTo(TransferWindowStatus.AnyTime), lm.Reason);
        Assert.That(lm.LowThrust, Is.True);
        Assert.That(lm.TimeToWindow, Is.EqualTo(TimeSpan.Zero));
        Assert.That(lm.DeltaV, Is.GreaterThan(hm.DeltaV), "parking spirals lose Oberth, so Edelbaum Δv is larger");
        Assert.That(lm.TransferTime!.Value, Is.EqualTo(
            TimeSpan.FromSeconds(Edelbaum.TransferSeconds(lm.DeltaV!.Value, mass, thrust, ve, burn))));
        Assert.That(lm.Reason, Does.Contain("low-thrust spiral"));

        if (!earth.TryGetDataBlob<OrbitDB>(out var earthOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!mars.TryGetDataBlob<OrbitDB>(out var marsOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double expected = Edelbaum.DeltaV(
            earthOrbit.GravitationalParameter_m3S2, earthOrbit.SemiMajorAxis, marsOrbit.SemiMajorAxis,
            GeneralMath.StandardGravitationalParameter(massVolumeDB.MassTotal),
            OrbitMath.LowOrbitRadius((earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB) ? earthMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM),
            GeneralMath.StandardGravitationalParameter((mars.TryGetDataBlob<MassVolumeDB>(out var marsMassVolumeDB) ? marsMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassTotal),
            OrbitMath.LowOrbitRadius((mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2) ? massVolumeDB2 : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM));
        Assert.That(lm.DeltaV, Is.EqualTo(expected).Within(1));

        var ll = low.Targets.Single(r => r.TargetId == luna.Id);
        var hl = hohmann.Targets.Single(r => r.TargetId == luna.Id);
        Assert.That(ll.Status, Is.EqualTo(TransferWindowStatus.AnyTime));
        Assert.That(ll.LowThrust, Is.True);
        Assert.That(ll.DeltaV, Is.GreaterThan(hl.DeltaV));

        // High acceleration still uses the Hohmann table.
        var high = TransferWindowQuery.Compute(earth, now, parallel: false, 260000, 1_000_000);
        Assert.That(high.LowThrust, Is.False);
        var highMars = high.Targets.Single(r => r.TargetId == mars.Id);
        Assert.That(highMars.Status, Is.EqualTo(TransferWindowStatus.Window));
        Assert.That(highMars.LowThrust, Is.False);
        Assert.That(highMars.DeltaV, Is.EqualTo(hm.DeltaV));
        Assert.That(highMars.WindowAt, Is.EqualTo(hm.WindowAt));
    }

    [Test]
    public void LowThrust_IsCachedSeparately_AndInvalidates()
    {
        var (game, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var t0 = sol.StarSysDateTime;
        TransferWindowQuery.Invalidate(game);

        const double mass = 10000, thrust = 10, ve = 30000, burn = 10.0 / 30000;
        var first = TransferWindowQuery.Get(earth, t0, thrust, mass, ve, burn);
        Assert.That(first.LowThrust, Is.True);
        Assert.That(first.ComputedAt, Is.EqualTo(t0));
        var later = t0 + TimeSpan.FromDays(10);
        var second = TransferWindowQuery.Get(earth, later, thrust, mass, ve, burn);
        Assert.That(second.ComputedAt, Is.EqualTo(t0), "low-thrust cache hit");
        Assert.That(second.AsOf, Is.EqualTo(later));

        var mars = Body(sol, "Mars");
        var other = TransferWindowQuery.Get(earth, t0, 20, mass, ve, 20.0 / ve);
        Assert.That(other.ComputedAt, Is.EqualTo(t0), "a different acceleration is its own entry, computed at t0");
        var firstMars = first.Targets.Single(r => r.TargetId == mars.Id);
        var otherMars = other.Targets.Single(r => r.TargetId == mars.Id);
        Assert.That(otherMars.TransferTime, Is.Not.EqualTo(firstMars.TransferTime), "twice the thrust, shorter spiral");

        var hohmann = TransferWindowQuery.Get(earth, t0);
        Assert.That(hohmann.LowThrust, Is.False);
        Assert.That(hohmann.ComputedAt, Is.EqualTo(t0));

        TransferWindowQuery.Invalidate(game, sol.ID);
        Assert.That(TransferWindowQuery.Get(earth, later, thrust, mass, ve, burn).ComputedAt, Is.EqualTo(later),
            "low-thrust cache dropped by Invalidate");
        Assert.That(TransferWindowQuery.Get(earth, later).ComputedAt, Is.EqualTo(later),
            "Hohmann cache dropped by the same Invalidate");
    }

    [Test]
    public void Api_HidesUnknownBodies_FlagsUnsurveyed_SurveyShowsWithoutRecompute()
    {
        var (game, sol) = StartEarlyTech();
        var server = new EngineGameServer(game);
        try
        {
            var faction = game.Factions.Values.First(f => f.Id != game.GameMasterFaction.Id
                && (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var fFactionInfoDB) ? fFactionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).Colonies.Count > 0);
            var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;
            var mars = Body(sol, "Mars");
            var venus = Body(sol, "Venus");
            if (!mars.TryGetDataBlob<Pulsar4X.GeoSurveys.GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(Pulsar4X.GeoSurveys.GeoSurveyableDB));
            geo.GeoSurveyStatus.Remove(faction.Id);

            var before = server.PreviewTransferWindows(session, sol.ID);
            var m = before.Targets.Single(r => r.TargetId == mars.Id);
            Assert.That(m.Surveyed, Is.False, "Mars not geo-surveyed yet");
            Assert.That(m.Status, Is.EqualTo(TransferWindowStatus.Window), "estimate still there; the UI decides to hide it");

            // Survey state is applied per call, outside the faction-neutral cache.
            geo.GeoSurveyStatus[faction.Id] = 0;
            var after = server.PreviewTransferWindows(session, sol.ID);
            Assert.That(after.ComputedAt, Is.EqualTo(before.ComputedAt), "no recompute needed");
            Assert.That(after.Targets.Single(r => r.TargetId == mars.Id).Surveyed, Is.True);

            sol.HideNeutralEntityFromFaction(faction.Id, venus.Id);
            var hidden = server.PreviewTransferWindows(session, sol.ID);
            Assert.That(hidden.Targets.Any(r => r.TargetId == venus.Id), Is.False, "unknown body is left out");
            Assert.That(server.PreviewTransferWindows(session, sol.ID, venus.Id).Reason,
                Is.EqualTo("origin body not found in this system"), "unknown body is not an origin");
            Assert.That(TransferWindowQuery.Get(Body(sol, "Earth")).Targets.Any(r => r.TargetId == venus.Id), Is.True,
                "engine query stays faction-neutral");
        }
        finally
        {
            server.Dispose();
        }
    }

    [Test]
    public void BodyOrbitChange_InvalidatesTheSystemCache()
    {
        var (game, sol) = StartEarlyTech();
        var earth = Body(sol, "Earth");
        var mars = Body(sol, "Mars");
        var t0 = sol.StarSysDateTime;
        TransferWindowQuery.Invalidate(game);
        Assert.That(TransferWindowQuery.Get(earth, t0).ComputedAt, Is.EqualTo(t0));
        var later = t0 + TimeSpan.FromDays(3);
        Assert.That(TransferWindowQuery.Get(earth, later).ComputedAt, Is.EqualTo(t0), "cached");

        if (!mars.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!mars.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
        mars.SetDataBlob(OrbitDB.FromKeplerElements(orbit.Parent!, massVolumeDB.MassDry, orbit.GetElements(), t0));
        Assert.That(TransferWindowQuery.Get(earth, later).ComputedAt, Is.EqualTo(later), "a body's new OrbitDB drops the system's tables");
    }

    static (Game game, StarSystem sol) StartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        var game = result!.Value.game;
        game.Settings.EnforceSingleThread = true;
        return (game, game.Systems.Single(s => s.ID == "system-sol"));
    }

    static Entity Body(StarSystem sol, string name) => NameLookup.GetFirstEntityWithName(sol, name);

    static double Angle(Entity body, DateTime at)
    {
        if (!body.TryGetDataBlob<OrbitDB>(out var bodyOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var p = OrbitMath.GetPosition(bodyOrbitDB, at);
        return Math.Atan2(p.Y, p.X);
    }
}
