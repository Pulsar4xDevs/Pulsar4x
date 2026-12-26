using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.DataStructures;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the comets job's shots (<see cref="CometsScript"/>).</summary>
        public const string CometsFlag = "--dev-autotest-comets";

        static bool CometsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, CometsFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The comets job's shots. In the Early Tech quickstart (Sol): Halley's comet where the start puts it (far out), then moved
        /// along its own orbit (same elements, a new mean anomaly at today's date; for the shots only) to perihelion and to 1.5,
        /// 2.5, 3.5 and 4.5 AU from the Sun on the way in. Shot at system zoom and close up (the 3D nucleus), and turned and tilted.
        /// Runs on the build before the comets job too.
        /// </summary>
        IEnumerable<int> CometsScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting Pulsar4x.Scenario.EarlyTech; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var comets = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .Where(e => (e.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Comet).ToList();
            Log($"Comets in {activation.SystemId}: {string.Join(", ", comets.Select(NameOf))}");
            var comet = comets.FirstOrDefault(c => NameOf(c).Contains("Halley", StringComparison.OrdinalIgnoreCase)) ?? comets.FirstOrDefault();
            if (comet == null)
            {
                Log("No comet in the start system");
                yield break;
            }
            // Halley is not visible by default (no VisibleByDefaultDB, no sensor contact at the start): show it to the player.
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            system.ShowNeutralEntityToFaction(faction.Id, comet.Id);
            yield return 20;
            if (!comet.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            var sun = orbit.Parent!;
            Log(FormattableString.Invariant($"{NameOf(comet)}: radius {(comet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM:0} m, a {Distance.MToAU(orbit.SemiMajorAxis):0.00} AU, e {orbit.Eccentricity:0.0000}, i {Angle.ToDegrees(orbit.Inclination):0.0} deg"));

            double SunAu() => Distance.MToAU(((comet.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition - (sun.TryGetDataBlob<PositionDB>(out var sunPositionDB) ? sunPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition).Length());

            IEnumerable<int> ShootAt(string tag, float zoom, int entityId)
            {
                _state.Camera.PinToEntity(entityId, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                yield return 60;
                Shot($"comet-{tag}-{zoom:0.#e0}");
                yield return 2;
            }

            // ---- where the start puts it ----
            Log(FormattableString.Invariant($"Start: {SunAu():0.00} AU from the Sun"));
            foreach (var zoom in new[] { 15f, 250f, 2e9f })
                foreach (int w in ShootAt("start-far", zoom, comet.Id))
                    yield return w;

            // ---- moved along its orbit: perihelion, then further out on the way in ----
            foreach (var (tag, au) in new[] { ("perihelion", 0.0), ("1.5au", 1.5), ("2.5au", 2.5), ("3.5au", 3.5), ("4.5au", 4.5) })
            {
                PlaceComet(game, comet, au);
                yield return 20;
                Log(FormattableString.Invariant($"{tag}: {SunAu():0.00} AU from the Sun"));
                var zooms = tag == "perihelion" ? new[] { 15f, 60f, 250f, 1000f, 2e7f, 2e8f, 2e9f } : new[] { 60f, 250f };
                foreach (var zoom in zooms)
                    foreach (int w in ShootAt(tag, zoom, comet.Id))
                        yield return w;
                if (tag == "perihelion")
                {
                    foreach (int w in ShootAt("perihelion-sun", 120f, sun.Id))
                        yield return w;
                    // Turned and tilted (a right drag) round the close-up nucleus, and at the coma's scale.
                    foreach (var zoom in new[] { 2e9f, 2e7f })
                    {
                        _state.Camera.PinToEntity(comet.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 60;
                        _state.Camera.Orbit(220, -60);
                        yield return 40;
                        Shot($"comet-perihelion-orbited-{zoom:0.#e0}");
                        yield return 2;
                        _state.Camera.ResetOrbit();
                    }
                }
            }
            Log("Comets autotest done");
        }

        /// <summary>Puts <paramref name="comet"/> on its own orbit <paramref name="au"/> from its star on the way in (0: perihelion),
        /// by a new mean anomaly at today's date, then steps an hour so the orbit processor moves it. For the shots only.</summary>
        static void PlaceComet(Game game, Entity comet, double au)
        {
            if (!comet.TryGetDataBlob<OrbitDB>(out var o)) throw new KeyNotFoundException(nameof(OrbitDB));
            double a = o.SemiMajorAxis, e = o.Eccentricity;
            double meanAnomaly = 0;
            if (au > 0)
            {
                double eccentricAnomaly = -Math.Acos(Math.Clamp((1 - Distance.AuToMt(au) / a) / e, -1, 1));
                meanAnomaly = Angle.NormaliseRadiansPositive(eccentricAnomaly - e * Math.Sin(eccentricAnomaly));
            }
            var now = game.TimePulse.GameGlobalDateTime;
            var parent = o.Parent!;
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!comet.TryGetDataBlob<MassVolumeDB>(out var cometMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            comet.SetDataBlob(OrbitDB.FromAsteroidFormat_r(parent, parentMassVolumeDB.MassDry, cometMassVolumeDB.MassDry,
                a, e, o.Inclination, o.LongitudeOfAscendingNode, o.ArgumentOfPeriapsis, meanAnomaly, now));
            StepTo(game, now + TimeSpan.FromHours(1));
        }
    }
}
