using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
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
        /// <summary>With <see cref="Flag"/>: the Earth close-up detail job's shots (<see cref="EarthDetailScript"/>).</summary>
        public const string EarthDetailFlag = "--dev-autotest-earth-detail";

        static bool EarthDetailFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, EarthDetailFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>Coastal sites (latitude, longitude, name) to put a ship over: spread round the world, so one is in a wanted
        /// place (facing the camera in daylight, or near the limb by the day/night line) at some time of the day.</summary>
        static readonly (double Lat, double Lon, string Name)[] CoastSites =
        {
            (36.0, -5.6, "gibraltar"), (41.7, 12.3, "rome"), (40.6, -74.0, "new-york"), (37.8, -122.5, "san-francisco"),
            (35.3, 139.8, "tokyo"), (31.2, 121.8, "shanghai"), (19.0, 72.8, "mumbai"), (-22.9, -43.2, "rio"),
            (38.7, -9.2, "lisbon"), (44.6, -63.5, "halifax"), (49.3, -123.2, "vancouver"), (31.2, 29.9, "alexandria"),
            (-33.9, 151.2, "sydney"), (-31.9, 115.8, "perth"), (-12.0, -77.1, "lima"), (14.7, -17.5, "dakar"),
            (59.9, 10.7, "oslo"), (61.2, -149.9, "anchorage"), (53.0, 158.6, "kamchatka"), (-18.9, 49.4, "madagascar"),
            (-12.5, 130.8, "darwin"), (24.8, 67.0, "karachi"), (13.5, 100.5, "bangkok"), (-34.6, -58.4, "buenos-aires"),
            (-34.0, 18.4, "cape-town"), (56.0, -5.0, "scotland"), (64.1, -21.9, "iceland"), (25.8, -80.1, "miami"),
            (10.4, -75.5, "cartagena"), (-6.1, 106.8, "jakarta"), (22.3, 114.2, "hong-kong"), (43.3, 5.4, "marseille"),
        };

        /// <summary>
        /// The Earth close-up detail job's shots, the same views before and after (Jon, 18 Dec 2026). In the Warp Tech start
        /// (Sol), each with the photo look and the generated look (photo textures off): Earth whole at 350 px of radius (no
        /// close-up detail there), at 1500 px, and at 4e11 pinned on its centre; a ship in low orbit over the limb near the
        /// day/night line at 3e8 and 1e9 (the curved horizon), and a ship over a coast in daylight at 3e9 and 3e10. The game time
        /// is moved on to when a coastal site is in each wanted place; the ships are placed for the shots only.
        /// </summary>
        IEnumerable<int> EarthDetailScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            const string scenario = "Pulsar4x.Scenario.WarpTechStart";
            Log($"Starting {scenario} (Earth detail); window {_window.Width} x {_window.Height}");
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

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));

            var body = _state.GameClient?.Galaxy.GetSystem(activation.SystemId)?.Entities.FirstOrDefault(e => e.Id == earth.Id)?.GetView<BodyView>()
                ?? throw new InvalidOperationException("no BodyView for Earth");
            double daySeconds = body.DayLength.TotalSeconds;
            double tilt = body.AxialTiltDegrees * Math.PI / 180, poleAz = body.PoleAzimuthDeg * Math.PI / 180;
            Log(FormattableString.Invariant($"Earth radius {R / 1000:0} km, day {daySeconds:0} s, axial tilt {body.AxialTiltDegrees:0.0} deg, pole azimuth {body.PoleAzimuthDeg:0.0} deg"));

            (double x, double y, double z) SunDir()
            {
                if (!sun.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!earth.TryGetDataBlob<PositionDB>(out var earthPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var d = positionDB.AbsolutePosition - earthPositionDB.AbsolutePosition;
                double l = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                return (d.X / l, d.Y / l, d.Z / l);
            }

            // A site's system-frame direction at a time (the spin as the map draws it: the star's direction in the map plane).
            (double x, double y, double z) Site(DateTime t, double lat, double lon, (double x, double y, double z) sunDir)
            {
                double spin = BodySpin.SpinAt(t, daySeconds, tilt, poleAz, sunDir.x, sunDir.y);
                return BodySpin.SiteDirection(lat, lon, spin, tilt, poleAz);
            }

            // The first time (5-minute steps over two days) a site meets the test, and that site.
            (DateTime t, (double Lat, double Lon, string Name) site, (double x, double y, double z) dir)? Find(Func<(double x, double y, double z), double, bool> wanted)
            {
                var start = game.TimePulse.GameGlobalDateTime;
                var sunDir = SunDir();
                for (int m = 0; m <= 2 * 24 * 60; m += 5)
                {
                    var t = start + TimeSpan.FromMinutes(m);
                    foreach (var s in CoastSites)
                    {
                        var d = Site(t, s.Lat, s.Lon, sunDir);
                        double sunCos = d.x * sunDir.x + d.y * sunDir.y + d.z * sunDir.z;
                        if (wanted(d, sunCos))
                            return (t, s, d);
                    }
                }
                return null;
            }

            Entity? ship = null;
            void PlaceShip(double x, double y, double altitudeM)
            {
                // Screen position (x, y) from Earth (the untilted map draws a ship at its x, y), on the viewer's side.
                double r = R + altitudeM;
                double z = Math.Sqrt(Math.Max(0, r * r - x * x - y * y));
                var pos = new Vector3(x, y, z);
                var vel = new Vector3(-y, x, 0);
                if (vel.Length() < 1)
                    vel = new Vector3(0, -z, y);
                double v = Math.Sqrt(GeneralMath.StandardGravitationalParameter(earthMass + design.MassPerUnit) / r);
                vel = vel * (v / vel.Length());
                var orbit = OrbitDB.FromVector(earth, design.MassPerUnit, earthMass, pos, vel, game.TimePulse.GameGlobalDateTime);
                if (ship == null)
                    ship = ShipFactory.CreateShip(design, faction, orbit, earth, "Polaris");
                else
                    ship.SetDataBlob(orbit);
            }

            IEnumerable<int> Both(string name, Entity focus, float zoom, int settle = 600)
            {
                foreach (bool photo in new[] { true, false })
                {
                    _state.GameSettings.MapPhotoTextures = photo;
                    _state.Camera.PinToEntity(focus.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return settle;
                    string shot = $"earthdetail-{name}-{(photo ? "photo" : "generated")}";
                    Shot(shot);
                    yield return 3;
                    Log(FormattableString.Invariant($"Shot {shot}: pinned {NameOf(focus)}, zoom {zoom:0.###e0}, Earth radius {R * zoom / AU:0} px, tilt {_state.Camera.TiltDegrees:0.0} deg, date {game.TimePulse.GameGlobalDateTime:u}"));
                    if (name is "whole-1500px" or "limb-3e8" or "coast-3e9")
                        foreach (var f in TimeFrames(shot))
                            yield return f;
                }
                _state.GameSettings.MapPhotoTextures = true;
            }

            static float ZoomFor(double radiusM, double px) => (float)(px * AU / radiusM);

            // Earth whole: no close-up detail at 350 px (nothing may change there), some at 1500 px; then its centre at 4e11.
            foreach (var f in Both("mid-350px", earth, ZoomFor(R, 350))) yield return f;
            foreach (var f in Both("whole-1500px", earth, ZoomFor(R, 1500))) yield return f;
            foreach (var f in Both("centre-4e11", earth, 4e11f)) yield return f;

            // The target view: a ship 400 km up over the limb by the day/night line (day side), a coast on the ground in view.
            // From the untilted camera a site faces the viewer by its z; a site at z 0.08 to 0.2 lies 30 to 130 km (foreshortened)
            // inside the limb, in a 3e8 view.
            var limb = Find((d, sunCos) => d.z is > 0.08 and < 0.2 && sunCos is > 0.03 and < 0.25);
            if (limb is { } l)
            {
                StepTo(game, l.t);
                yield return 5;
                double h = Math.Sqrt(l.dir.x * l.dir.x + l.dir.y * l.dir.y);
                PlaceShip(l.dir.x / h * R * 1.0005, l.dir.y / h * R * 1.0005, 400_000);
                yield return 10;
                Log(FormattableString.Invariant($"Limb: over {l.site.Name} ({l.site.Lat:0.0}, {l.site.Lon:0.0}), site z {l.dir.z:0.00}, date {l.t:u}"));
                foreach (var zoom in new[] { 3e8f, 1e9f })
                    foreach (var f in Both($"limb-{zoom:0e0}", ship!, zoom)) yield return f;
            }
            else
                Log("Limb: no coastal site near the limb by the day/night line in two days");

            // A coast close up: the ship over a coastal site that faces the camera in daylight.
            var coast = Find((d, sunCos) => d.z > 0.6 && sunCos > 0.5);
            if (coast is { } c)
            {
                StepTo(game, c.t);
                yield return 5;
                PlaceShip(c.dir.x * R, c.dir.y * R, 400_000);
                yield return 10;
                Log(FormattableString.Invariant($"Coast: over {c.site.Name} ({c.site.Lat:0.0}, {c.site.Lon:0.0}), site z {c.dir.z:0.00}, date {c.t:u}"));
                foreach (var zoom in new[] { 3e9f, 3e10f })
                    foreach (var f in Both($"coast-{zoom:0e0}", ship!, zoom)) yield return f;
            }
            else
                Log("Coast: no coastal site faces the camera in daylight in two days");
            Log("Earth detail shots done");
        }
    }
}
