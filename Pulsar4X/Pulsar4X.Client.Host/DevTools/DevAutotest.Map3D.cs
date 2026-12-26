using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// The system map's 3D look (<see cref="Map3DFlag"/>): the Sol Flashpoint (MCRN) map zoomed out on the Sun, then pinned to
        /// Earth, Mars and Jupiter (the last two also closer, wider than the window), Saturn (a generated surface), Luna, an
        /// asteroid and the MCRN Tachi's task force at several zooms (the camera tilt comes in as the zoom rises). Each view is
        /// shot, then timed over <c>Frames</c> frames: the wall clock and the map's own <c>MapUpdate</c> and <c>DrawUpdate</c>
        /// profile markers, averaged.
        /// </summary>
        IEnumerable<int> Map3DScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // the briefing window would cover the map (not saved: the run never saves settings)
            Log($"Starting {Scenario}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().ToList();
            Entity Body(string name) => bodies.First(b => NameOf(b) == name);
            var ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().ToList();
            var tachi = ships.Single(s => NameOf(s) == OwnShip);
            var sun = system.GetAllEntitiesWithDataBlob<StarInfoDB>().First();

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;

            // Pixels per AU that put a body's radius at px pixels.
            static float ZoomFor(Entity body, double px) => (float)(px / ((body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM / UniversalConstants.Units.MetersPerAu));

            var views = new List<(string Name, Entity Focus, float Zoom)>
            {
                ("sol-zoomed-out", sun, 100f),
                ("sol-inner", sun, 400f),
                ("earth", Body("Earth"), ZoomFor(Body("Earth"), 330)),
                ("earth-mid", Body("Earth"), ZoomFor(Body("Earth"), 40)),
                ("mars", Body("Mars"), ZoomFor(Body("Mars"), 330)),
                ("jupiter", Body("Jupiter"), ZoomFor(Body("Jupiter"), 330)),
                ("jupiter-close", Body("Jupiter"), ZoomFor(Body("Jupiter"), 1500)),
                ("mars-close", Body("Mars"), ZoomFor(Body("Mars"), 1500)),
                ("saturn", Body("Saturn"), ZoomFor(Body("Saturn"), 330)),
                ("luna", Body("Luna"), ZoomFor(Body("Luna"), 330)),
                ("ceres", Body("Ceres"), ZoomFor(Body("Ceres"), 250)),
            };
            var asteroid = bodies.Where(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Asteroid && b.HasDataBlob<MassVolumeDB>())
                .OrderByDescending(b => (b.TryGetDataBlob<MassVolumeDB>(out var bMassVolumeDB) ? bMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM).FirstOrDefault();
            if (asteroid != null)
                views.Add(("asteroid-" + FileSafe(NameOf(asteroid)), asteroid, ZoomFor(asteroid, 250)));
            foreach (var zoom in new[] { 5e9f, 3e10f, 1e11f, 4e11f, 1.2e12f })
                views.Add(($"fleet-{zoom:0e0}", tachi, zoom));
            // The ships at Ceres, close in and tilted.
            if (ships.FirstOrDefault(s => NameOf(s).Contains("Tsundoku")) is { } atCeres)
                foreach (var zoom in new[] { 4e11f, 1.2e12f })
                    views.Add(($"ceres-ship-{zoom:0e0}", atCeres, zoom));

            var draw = Profiler.Metrics["DrawUpdate"];
            var update = Profiler.Metrics["MapUpdate"];
            const int Frames = 60;
            foreach (var (name, focus, zoom) in views)
            {
                _state.Camera.PinToEntity(focus.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                // Body textures fill on a background task; a 2048 map takes a second or two.
                yield return 120;
                Shot("map3d-" + name);
                yield return 2;
                double drawMs = 0, updateMs = 0;
                var wall = Stopwatch.StartNew();
                for (int f = 0; f < Frames; f++)
                {
                    yield return 0;
                    drawMs += draw.Last.TotalMilliseconds;
                    updateMs += update.Last.TotalMilliseconds;
                }
                Log(FormattableString.Invariant($"Frame time, {name} (zoom {zoom:0.###e0} px/AU, tilt {_state.Camera.TiltDegrees:0.0} deg): {wall.Elapsed.TotalMilliseconds / Frames:0.00} ms a frame, map update {updateMs / Frames:0.000} ms, map draw {drawMs / Frames:0.000} ms"));
            }
        }
    }
}
