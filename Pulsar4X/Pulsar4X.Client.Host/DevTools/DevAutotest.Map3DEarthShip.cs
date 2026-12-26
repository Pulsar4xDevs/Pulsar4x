using System;
using System.Collections.Generic;
using System.Globalization;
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
        public static bool Map3DEarthShipFrom(string[] args) => args.Any(a => string.Equals(a, Map3DEarthShipFlag, StringComparison.OrdinalIgnoreCase) || string.Equals(a, Map3DEarthLimbFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Warp Tech Start (Earth). A gunship is put in a polar circular orbit 600 km up in the map's x-z plane, so on the flat map
        /// it passes over Earth's disc, on the sunward half as well as the dark one. The game is stepped in small steps; whenever the ship's map position is within 0.8 of
        /// Earth's radius from Earth's centre, the camera pins to the ship at several close zooms (3D hull, tilted) and shoots,
        /// two passes as they come, then the first pass over sunlit, ice-free land (shots named earthship-best-*). Each shot logs
        /// the ground under the ship; the 3e7 Earth view and the first pass's 3e7 and 4e11 views are timed.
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
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double earthR = massVolumeDB.RadiusInM;
            var faction = game.Factions.Values.First(f => (f.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).ShipDesigns.ContainsKey("default-ship-design-gunship"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var design = factionFactionInfoDB.ShipDesigns["default-ship-design-gunship"];
            double r = earthR + 600_000;
            // A polar orbit in the map's x-z plane: on the flat map the ship runs back and forth along x, over the disc's sunward
            // half as well as the dark one (the star lies along about -x at the start).
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double earthMass = earthMassVolumeDB.MassDry;
            double v = Math.Sqrt(GeneralMath.StandardGravitationalParameter(earthMass + design.MassPerUnit) / r);
            var orbit = Orbits.OrbitDB.FromVector(earth, design.MassPerUnit, earthMass, new Vector3(r, 0, 0), new Vector3(0, 0, v), game.TimePulse.GameGlobalDateTime);
            var ship = ShipFactory.CreateShip(design, faction, orbit, earth, "Polaris");
            Log(FormattableString.Invariant($"Spawned Polaris in a polar orbit at {r / 1000:0} km; Earth radius {earthR / 1000:0} km; start {game.TimePulse.GameGlobalDateTime:u}"));

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;

            // Log the starting Earth ships' map offsets for reference.
            foreach (var s in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (!s.TryGetDataBlob<PositionDB>(out var p)) throw new KeyNotFoundException(nameof(PositionDB));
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
            // Two passes as they come, then the first pass over sunlit, ice-free land at the full tilt (the best shot).
            var sun = system.GetAllEntitiesWithDataBlob<StarInfoDB>().First();
            int shots = 0, over = 0;
            bool best = false;
            var start = game.TimePulse.GameGlobalDateTime;
            for (int step = 0; step <= 1500 && !best; step++)
            {
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var rel = positionDB.RelativePosition;
                double mapDist = Math.Sqrt(rel.X * rel.X + rel.Y * rel.Y);
                if (mapDist < 0.8 * earthR)
                {
                    var ground = GroundUnder(earth, sun, rel.X, rel.Y, earthR, (Camera.MaxTiltDegrees * Math.PI / 180));
                    Log(FormattableString.Invariant($"step {step} {game.TimePulse.GameGlobalDateTime:u}: Polaris map offset ({rel.X / 1000:0}, {rel.Y / 1000:0}) km = {mapDist / earthR:0.00} R; at full tilt {ground.Text}"));
                    string? set = null;
                    var zooms = new[] { 3e7f, 6e7f, 2e9f, 4e10f, 4e11f };
                    if (shots < 2 && ++over % 2 == 1)
                        set = (++shots).ToString(CultureInfo.InvariantCulture);
                    else if (shots >= 2 && ground.LitLand)
                    {
                        set = "best";
                        best = true;
                        zooms = new[] { 3e7f, 2e9f, 1e10f, 4e10f, 4e11f };
                    }
                    if (set != null)
                    {
                        _state.Camera.PinToEntity(earth.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(3e7f);
                        yield return 90;
                        Shot($"map3d-earthctx-{set}");
                        yield return 2;
                        foreach (var zoom in zooms)
                        {
                            _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                            _state.Camera.SetZoomLevel(zoom);
                            yield return 150;
                            string name = $"earthship-{set}-{zoom:0e0}";
                            Shot("map3d-" + name);
                            yield return 2;
                            Log(FormattableString.Invariant($"Shot {name}: Polaris {mapDist / earthR:0.00} R from Earth's centre on the map, tilt {_state.Camera.TiltDegrees:0.0} deg; {GroundUnder(earth, sun, rel.X, rel.Y, earthR, _state.Camera.TiltRad).Text}"));
                            if (set == "1" && zoom is 3e7f or 4e11f)
                                foreach (var f in TimeFrames(name))
                                    yield return f;
                        }
                    }
                }
                StepTo(game, start + TimeSpan.FromMinutes(1 * (step + 1)));
                yield return 5;
            }
            if (!best)
                Log("No pass over sunlit land found for the best shot");
        }

        /// <summary>The ground Earth's globe shows under a point (x, y) metres from its centre on the map, under a camera tilt of
        /// <paramref name="tilt"/>: the visible surface at that screen point in the body frame the map draws (spin, axial tilt),
        /// what the generated surface (with Earth's land mask) has there, and the cosine of the sun's angle on it. LitLand: ice-free
        /// land with the sun more than about 17° up.</summary>
        (string Text, bool LitLand) GroundUnder(Entity body, Entity sun, double x, double y, double radiusM, double tilt)
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            double vx = x / radiusM, vy = y * Math.Cos(tilt) / radiusM;
            double vz = Math.Sqrt(Math.Max(0, 1 - vx * vx - vy * vy));
            var (wx, wy, wz) = Rendering.MapFrames.ViewToWorld(vx, vy, vz, tilt);
            double spin = _state.GameClient?.Galaxy.Time.GameDateTime is { } now ? Pulsar4X.Galaxy.BodyOrientation.Spin(body, now) : 0;
            var (bx, by, bz) = Rendering.MapFrames.WorldToBody(wx, wy, wz, spin, info.AxialTilt * Math.PI / 180, Pulsar4X.Galaxy.BodyOrientation.PoleAzimuth(body));
            var kind = BodySurfaces.SurfaceFor(body).SampleAt(bx, by, bz).Kind;
            if (!sun.TryGetDataBlob<PositionDB>(out var sunPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var toSun = sunPositionDB.AbsolutePosition - bodyPositionDB.AbsolutePosition;
            double len = Math.Sqrt(toSun.X * toSun.X + toSun.Y * toSun.Y);
            double sunCos = len > 0 ? (wx * toSun.X + wy * toSun.Y) / len : 0;
            bool land = kind is not (Api.Surfaces.SurfaceKind.Ocean or Api.Surfaces.SurfaceKind.SeaIce or Api.Surfaces.SurfaceKind.Ice);
            return (FormattableString.Invariant($"ground under it lat {Math.Asin(Math.Clamp(bz, -1, 1)) * 180 / Math.PI:0.0}, lon {Math.Atan2(by, bx) * 180 / Math.PI:0.0}, {kind}, sun cos {sunCos:0.00}"),
                land && sunCos > 0.3);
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
