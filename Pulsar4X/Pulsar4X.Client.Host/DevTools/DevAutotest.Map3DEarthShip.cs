using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: a ship in a polar low Earth orbit passing over Earth's disc, close up and tilted (Jon, 17 Dec 2026).</summary>
        public const string Map3DEarthShipFlag = "--dev-autotest-map3d-earthship";
        public static bool Map3DEarthShipFrom(string[] args) => args.Any(a => string.Equals(a, Map3DEarthShipFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Warp Tech Start (Earth). A gunship is put in a polar circular orbit 600 km up, starting over the pole, so on the flat map
        /// it passes over Earth's disc. The game is stepped in small steps; whenever the ship's map position is within 0.8 of
        /// Earth's radius from Earth's centre, the camera pins to the ship at several close zooms (3D hull, tilted) and shoots,
        /// three passes in all. Each shot logs the ground under the ship; the 3e7 Earth view and the first pass's 3e7 and 4e11
        /// views are timed.
        /// </summary>
        IEnumerable<int> Map3DEarthShipScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false;
            const string scenario = "Pulsar4x.Scenario.WarpTechStart";
            Log($"Starting {scenario}");
            var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var earth = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => NameOf(b) == "Earth");
            double earthR = earth.GetDataBlob<MassVolumeDB>().RadiusInM;
            var faction = game.Factions.Values.First(f => f.GetDataBlob<FactionInfoDB>().ShipDesigns.ContainsKey("default-ship-design-gunship"));
            var design = faction.GetDataBlob<FactionInfoDB>().ShipDesigns["default-ship-design-gunship"];
            double r = earthR + 600_000;
            var ship = ShipFactory.CreateShip(design, faction, new Vector3(0, 0, r), earth, "Polaris");
            Log(FormattableString.Invariant($"Spawned Polaris in a polar orbit at {r / 1000:0} km; Earth radius {earthR / 1000:0} km; start {game.TimePulse.GameGlobalDateTime:u}"));

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;

            // Log the starting Earth ships' map offsets for reference.
            foreach (var s in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                var p = s.GetDataBlob<PositionDB>();
                if (p.Parent?.Id != earth.Id) continue;
                var rel = p.RelativePosition;
                Log(FormattableString.Invariant($"Earth ship {NameOf(s)}: map offset ({rel.X / 1000:0} , {rel.Y / 1000:0}) km, z {rel.Z / 1000:0} km"));
            }

            foreach (var zoom in new[] { 7.7e6f, 3e7f, 1e8f, 3e8f, 1e9f })
            {
                _state.Camera.PinToEntity(earth.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                yield return 150;
                Shot($"map3d-earthzoom-{zoom:0e0}");
                yield return 2;
                Log(FormattableString.Invariant($"Shot earthzoom {zoom:0e0}: Earth radius {earthR / 1.495978707e11 * zoom:0} px, tilt {_state.Camera.TiltDegrees:0.0} deg"));
                if (zoom == 3e7f)
                    foreach (var f in TimeFrames($"earthzoom-{zoom:0e0}"))
                        yield return f;
            }
            int shots = 0, over = 0;
            var start = game.TimePulse.GameGlobalDateTime;
            for (int step = 0; step <= 400 && shots < 3; step++)
            {
                var rel = ship.GetDataBlob<PositionDB>().RelativePosition;
                double mapDist = Math.Sqrt(rel.X * rel.X + rel.Y * rel.Y);
                Log(FormattableString.Invariant($"step {step} {game.TimePulse.GameGlobalDateTime:u}: Polaris map offset ({rel.X / 1000:0}, {rel.Y / 1000:0}) km, |xy| {mapDist / 1000:0} km = {mapDist / earthR:0.00} R"));
                if (mapDist < 0.8 * earthR && ++over % 2 == 1)
                {
                    shots++;
                    _state.Camera.PinToEntity(earth.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(3e7f);
                    yield return 90;
                    Shot($"map3d-earthctx-{shots}");
                    yield return 2;
                    foreach (var zoom in new[] { 3e7f, 6e7f, 2e9f, 4e10f, 4e11f })
                    {
                        _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 150;
                        string name = $"earthship-{shots}-{zoom:0e0}";
                        Shot("map3d-" + name);
                        yield return 2;
                        Log(FormattableString.Invariant($"Shot {name}: Polaris {mapDist / earthR:0.00} R from Earth's centre on the map, tilt {_state.Camera.TiltDegrees:0.0} deg; {GroundUnder(earth, rel.X, rel.Y, earthR)}"));
                        if (shots == 1 && zoom is 3e7f or 4e11f)
                            foreach (var f in TimeFrames(name))
                                yield return f;
                    }
                }
                StepTo(game, start + TimeSpan.FromMinutes(1 * (step + 1)));
                yield return 5;
            }
        }

        /// <summary>The ground Earth's globe shows under a point (x, y) metres from its centre on the map: the visible surface
        /// at that screen point, in the body frame the map draws (spin, axial tilt, camera tilt), and what the generated surface
        /// (with Earth's land mask) has there.</summary>
        string GroundUnder(Entity body, double x, double y, double radiusM)
        {
            var info = body.GetDataBlob<SystemBodyInfoDB>();
            double tilt = _state.Camera.TiltRad;
            double vx = x / radiusM, vy = y * Math.Cos(tilt) / radiusM;
            double vz = Math.Sqrt(Math.Max(0, 1 - vx * vx - vy * vy));
            var (wx, wy, wz) = Rendering.MapFrames.ViewToWorld(vx, vy, vz, tilt);
            double day = info.LengthOfDay.TotalSeconds;
            double spin = day > 0 && _state.GameClient?.Galaxy.Time.GameDateTime is { } now ? SysBodyIcon.SpinAt(now, day) : 0;
            var (bx, by, bz) = Rendering.MapFrames.WorldToBody(wx, wy, wz, spin, info.AxialTilt * Math.PI / 180);
            var sample = BodySurfaces.SurfaceFor(body).SampleAt(bx, by, bz);
            return FormattableString.Invariant($"ground under it lat {Math.Asin(Math.Clamp(bz, -1, 1)) * 180 / Math.PI:0.0}, lon {Math.Atan2(by, bx) * 180 / Math.PI:0.0}, {sample.Kind}");
        }

        /// <summary>Times the view on screen over <c>Frames</c> frames: the wall clock and the map's MapUpdate and DrawUpdate markers.</summary>
        IEnumerable<int> TimeFrames(string name)
        {
            var draw = Profiler.Metrics["DrawUpdate"];
            var update = Profiler.Metrics["MapUpdate"];
            const int Frames = 60;
            double drawMs = 0, updateMs = 0;
            var wall = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < Frames; f++)
            {
                yield return 0;
                drawMs += draw.Last.TotalMilliseconds;
                updateMs += update.Last.TotalMilliseconds;
            }
            Log(FormattableString.Invariant($"Frame time, {name} (zoom {_state.Camera.ZoomLevel:0.###e0} px/AU, tilt {_state.Camera.TiltDegrees:0.0} deg): {wall.Elapsed.TotalMilliseconds / Frames:0.00} ms a frame, map update {updateMs / Frames:0.000} ms, map draw {drawMs / Frames:0.000} ms"));
        }
    }
}
