using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Client.Host;
using Pulsar4X.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Map3DEarthShipFlag"/>: put Polaris over Earth's limb as the tilted camera sees it (Jon, 17 Dec 2026).</summary>
        public const string Map3DEarthLimbFlag = "--dev-autotest-map3d-earthship-limb";

        /// <summary>
        /// Limb setups. The map draws a ship at its (x, y) only; its z does not move it on screen, and the tilt shortens y by
        /// cos(tilt). So a ship at offset (x, y, z) from Earth is over the limb when sqrt(x² + (y cos tilt)²) = Earth's radius.
        /// Each setup names the altitude, the side of the limb on screen (left, right, top, bottom), the sun wanted on that limb
        /// (terminator, day, night) and the offset from the limb in screen pixels (+ outside, space behind the ship; - inside).
        /// The day of the year is searched for the sun, then the ship is put on a circular orbit at the point that projects there.
        /// </summary>
        static readonly (string Name, double AltKm, string Side, double OffsetPx, float[] Zooms)[] LimbSetups =
        {
            ("a2000-ang165", 2000, "165", 0, new[] { 1.2e11f, 1.5e11f, 2.5e11f, 4e11f }),
            ("a2000-ang195", 2000, "195", 0, new[] { 1.2e11f, 1.5e11f, 2.5e11f, 4e11f }),
            ("a2000-ang160", 2000, "160", 0, new[] { 1.5e11f, 2.5e11f }),
            ("a2000-ang165-out", 2000, "165", 60, new[] { 2.5e11f, 4e11f }),
            ("geo-ang210", 35786, "210", 0, new[] { 1.2e11f, 1.5e11f, 2.5e11f, 4e11f }),
            ("geo-ang150", 35786, "150", 0, new[] { 2.5e11f, 4e11f }),
            ("luna-ang210", 378022, "210", 0, new[] { 2.5e11f, 4e11f }),
            ("geo-top-out", 35786, "90", 60, new[] { 2.5e11f, 4e11f }),
            ("a400-ang180", 400, "180", 0, new[] { 1.5e11f, 4e11f }),
            ("ctx-a2000-ang165", 2000, "165", 0, new[] { 3e7f, 1e8f, 3e8f, 1e9f, 1e10f, 3e10f }),
            ("ctx-geo-ang210", 35786, "210", 0, new[] { 3e6f, 1e7f, 3e7f, 1e8f, 1e9f }),
        };

        static bool LimbFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, Map3DEarthLimbFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> Map3DEarthLimbScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false;
            const string scenario = "Pulsar4x.Scenario.WarpTechStart";
            Log($"Starting {scenario} (limb setups)");
            var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var earth = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => NameOf(b) == "Earth");
            var sun = system.GetAllEntitiesWithDataBlob<StarInfoDB>().First();
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double R = massVolumeDB.RadiusInM;
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double earthMass = earthMassVolumeDB.MassDry;
            var faction = game.Factions.Values.First(f => (f.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).ShipDesigns.ContainsKey("default-ship-design-gunship"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var design = factionFactionInfoDB.ShipDesigns["default-ship-design-gunship"];
            const double AU = 1.495978707e11;

            Vector3 SunDir()
            {
                if (!sun.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!earth.TryGetDataBlob<PositionDB>(out var earthPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var d = positionDB.AbsolutePosition - earthPositionDB.AbsolutePosition;
                double l = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                return new Vector3(d.X / l, d.Y / l, d.Z / l);
            }

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            Log($"Start date {game.TimePulse.GameGlobalDateTime:u}, running {game.TimePulse.IsRunning}");
            yield return 60;

            var start = game.TimePulse.GameGlobalDateTime;
            Entity? ship = null;
            foreach (var s in LimbSetups)
            {
                double r = R + s.AltKm * 1000;
                double angR = double.Parse(s.Side, CultureInfo.InvariantCulture) * Math.PI / 180;
                (double ux, double uy) = (Math.Cos(angR), Math.Sin(angR));

                double tilt = (Camera.MaxTiltDegrees * Math.PI / 180);
                int bestDay = 0;
                StepTo(game, start);
                yield return 5;
                var sunD = SunDir();

                foreach (var zoom in s.Zooms)
                {
                    tilt = (Camera.MaxTiltDegrees * Math.PI / 180);
                    double ppm = zoom / AU;
                    double rho = R + s.OffsetPx / ppm;
                    double sx = ux * rho, sy = uy * rho;
                    double x = sx, y = sy / Math.Cos(tilt);
                    double z2 = r * r - x * x - y * y;
                    if (z2 < 0)
                    {
                        Log(FormattableString.Invariant($"Limb {s.Name} zoom {zoom:0e0}: unreachable (needs map offset {Math.Sqrt(x * x + y * y) / 1000:0} km, orbit radius {r / 1000:0} km)"));
                        continue;
                    }
                    double z = Math.Sqrt(z2);
                    var pos = new Vector3(x, y, z);
                    var vel = new Vector3(-y, x, 0);
                    if (vel.Length() < 1) vel = new Vector3(0, -z, y);
                    double v = Math.Sqrt(GeneralMath.StandardGravitationalParameter(earthMass + design.MassPerUnit) / r);
                    vel = vel * (v / vel.Length());
                    var orbit = OrbitDB.FromVector(earth, design.MassPerUnit, earthMass, pos, vel, game.TimePulse.GameGlobalDateTime);
                    if (ship == null)
                        ship = ShipFactory.CreateShip(design, faction, orbit, earth, "Polaris");
                    else
                        ship.SetDataBlob(orbit);
                    yield return 10;
                    if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    var rel = shipPositionDB.RelativePosition;
                    double screenDist = Math.Sqrt(rel.X * rel.X + rel.Y * Math.Cos(tilt) * rel.Y * Math.Cos(tilt));
                    var (twx, twy, twz) = Rendering.MapFrames.ViewToWorld(ux, uy, 0, tilt);
                    double limbSun = twx * sunD.X + twy * sunD.Y + twz * sunD.Z;

                    _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return 120;
                    string name = $"limb-{s.Name}-{zoom:0.#e0}";
                    Shot("map3d-" + name);
                    yield return 3;
                    Log(FormattableString.Invariant($"Shot {name}: altitude {s.AltKm:0} km, orbit radius {r / 1000:0} km, angle {s.Side} deg, offset {s.OffsetPx:0} px; day {bestDay} {game.TimePulse.GameGlobalDateTime:u}; sun dir ({sunD.X:0.00}, {sunD.Y:0.00}, {sunD.Z:0.00}), sun cos on the limb {limbSun:0.00}; tilt {_state.Camera.TiltDegrees:0.0} deg; Polaris offset ({rel.X / 1000:0}, {rel.Y / 1000:0}, {rel.Z / 1000:0}) km, screen distance {screenDist / R:0.0000} R; Earth radius {R * ppm:0} px, {(screenDist - R) * ppm:0} px from the limb"));
                }
            }
        }
    }
}
