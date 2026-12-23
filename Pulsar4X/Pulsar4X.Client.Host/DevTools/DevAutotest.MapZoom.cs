using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the map-zoom job's close-zoom shots and frame times (<see cref="MapZoomScript"/>), in the MCRN
        /// Flashpoint's Sol: the Sun close up (and another system's star), Saturn's, Jupiter's, Uranus's and Neptune's rings, Earth
        /// close up with ships on the near and far side of its disc, the tilt as the pin switches from a ship to Ceres and back, and
        /// Earth's colony markers at two game times.
        /// </summary>
        public const string MapZoomFlag = "--dev-autotest-map-zoom";
        /// <summary>With <see cref="Flag"/>: a ground attack missile in the Orbital Strike QA start, shot while it coasts and while
        /// it burns, at several zooms (<see cref="MapZoomMissileScript"/>).</summary>
        public const string MapZoomMissileFlag = "--dev-autotest-map-zoom-missile";

        static bool MapZoomFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, MapZoomFlag, StringComparison.OrdinalIgnoreCase));
        static bool MapZoomMissileFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, MapZoomMissileFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> MapZoomScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false;
            Log($"Starting {Scenario} (map zoom)");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().ToList();
            Entity Body(string name) => bodies.First(b => NameOf(b) == name);
            var ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().ToList();
            var tachi = ships.Single(s => NameOf(s) == OwnShip);
            var sun = system.GetAllEntitiesWithDataBlob<StarInfoDB>().First();
            var earth = Body("Earth");
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double earthR = massVolumeDB.RadiusInM;
            Log($"Start {game.TimePulse.GameGlobalDateTime:u}");

            // Two ships 400 km up over Earth's equator in the map plane: one at +y (the far side of the disc once the camera tilts:
            // the tilted camera looks from -y), one at -y (the near side).
            if (!tachi.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            var faction = game.Factions[tachi.FactionOwnerID];
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double earthMass = earthMassVolumeDB.MassDry;
            double r = earthR + 400_000;
            double v = Math.Sqrt(GeneralMath.StandardGravitationalParameter(earthMass + design.MassPerUnit) / r);
            var farOrbit = OrbitDB.FromVector(earth, design.MassPerUnit, earthMass, new Vector3(0, r, 0), new Vector3(-v, 0, 0), game.TimePulse.GameGlobalDateTime);
            var nearOrbit = OrbitDB.FromVector(earth, design.MassPerUnit, earthMass, new Vector3(0.05 * r, -r, 0), new Vector3(v, 0, 0), game.TimePulse.GameGlobalDateTime);
            var farShip = ShipFactory.CreateShip(design, faction, farOrbit, earth, "Farside");
            var nearShip = ShipFactory.CreateShip(design, faction, nearOrbit, earth, "Nearside");

            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(0, 0, 0), CameraZoom = 100f });
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;

            static float ZoomFor(Entity body, double px) => (float)(px / ((body.TryGetDataBlob<MassVolumeDB>(out var bodyMassVolumeDB) ? bodyMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM / UniversalConstants.Units.MetersPerAu));

            IEnumerable<int> View(string name, Entity focus, float zoom, int settle = 120, bool timed = false)
            {
                _state.Camera.PinToEntity(focus.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                yield return settle;
                Shot("mapzoom-" + name);
                yield return 2;
                Log(FormattableString.Invariant($"Shot {name}: pinned {NameOf(focus)}, zoom {zoom:0.###e0}, tilt {_state.Camera.TiltDegrees:0.0} deg, date {game.TimePulse.GameGlobalDateTime:u}"));
                if (timed)
                    foreach (var f in TimeFrames(name))
                        yield return f;
            }

            foreach (var f in View("sol-zoomed-out", sun, 100f, timed: true)) yield return f;
            foreach (var f in View("sol-330px", sun, ZoomFor(sun, 330))) yield return f;
            foreach (var f in View("sol-1500px", sun, ZoomFor(sun, 1500))) yield return f;
            foreach (var f in View("sol-limb", sun, ZoomFor(sun, 20000))) yield return f;
            foreach (var f in View("saturn-150px", Body("Saturn"), ZoomFor(Body("Saturn"), 150))) yield return f;
            foreach (var f in View("saturn-close", Body("Saturn"), ZoomFor(Body("Saturn"), 400), timed: true)) yield return f;
            foreach (var f in View("saturn-1500px", Body("Saturn"), ZoomFor(Body("Saturn"), 1500))) yield return f;
            foreach (var f in View("jupiter-150px", Body("Jupiter"), ZoomFor(Body("Jupiter"), 150))) yield return f;
            foreach (var f in View("uranus-150px", Body("Uranus"), ZoomFor(Body("Uranus"), 150))) yield return f;
            foreach (var f in View("neptune-150px", Body("Neptune"), ZoomFor(Body("Neptune"), 150))) yield return f;

            // Earth close up at several zooms, then the two ships at ship scale.
            foreach (var zoom in new[] { 7.7e6f, 3e7f, 1e9f, 3e10f })
                foreach (var f in View($"earth-{zoom:0e0}", earth, zoom, 150, timed: zoom == 3e7f)) yield return f;
            // Item 7: Earth's generated look (photo textures off for these shots only): the detail tile fades in close up.
            bool photos = _state.GameSettings.MapPhotoTextures;
            _state.GameSettings.MapPhotoTextures = false;
            foreach (var zoom in new[] { 3e8f, 3e9f, 3e10f, 4e11f })
                foreach (var f in View($"earth-generated-{zoom:0e0}", earth, zoom, 240, timed: zoom == 3e10f)) yield return f;
            _state.GameSettings.MapPhotoTextures = photos;
            foreach (var zoom in new[] { 3e7f, 1e9f, 4e10f, 4e11f })
                foreach (var f in View($"earth-nearside-{zoom:0e0}", nearShip, zoom, 150, timed: zoom == 4e11f)) yield return f;
            foreach (var zoom in new[] { 3e7f, 1e9f, 4e10f, 4e11f })
                foreach (var f in View($"earth-farside-{zoom:0e0}", farShip, zoom, 150)) yield return f;
            foreach (var zoom in new[] { 1.2e12f, 2.9e12f })
                foreach (var f in View($"hull-outline-{zoom:0.#e0}", nearShip, zoom, 150)) yield return f;

            // Colony markers on Earth at two game times, two hours apart (stepped ten minutes at a time: the scenario's fights run).
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                if (info.PlanetEntity?.Id == earth.Id)
                    Log(FormattableString.Invariant($"Earth colony {NameOf(colony)}: site {info.SiteLatitudeDeg:0.0}, {info.SiteLongitudeDeg:0.0}"));
            }
            var t0 = game.TimePulse.GameGlobalDateTime;
            foreach (var f in View("colonies-t0", earth, ZoomFor(earth, 330), 150)) yield return f;
            for (int m = 10; m <= 120; m += 10)
            {
                StepTo(game, t0 + TimeSpan.FromMinutes(m));
                yield return 1;
            }
            foreach (var f in View("colonies-t2h", earth, ZoomFor(earth, 330), 150)) yield return f;

            // The tilt: pinned on a ship (Tsundoku, at Ceres), then on Ceres, then back, shot as the pin switches.
            var tsundoku = ships.FirstOrDefault(s => NameOf(s).Contains("Tsundoku"));
            var ceres = Body("Ceres");
            if (tsundoku != null)
            {
                foreach (var f in View("tilt-ship-4e11", tsundoku, 4e11f, 150)) yield return f;
                foreach (var f in View("tilt-ship-3e8", tsundoku, 3e8f, 150)) yield return f;
                // A right drag's turn and tilt about the pinned ship (item 1), then back.
                _state.Camera.PinToEntity(tsundoku.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(4e11f);
                yield return 90;
                _state.Camera.Orbit(150, -40);
                yield return 30;
                Shot("mapzoom-orbit-ship-4e11");
                yield return 2;
                Log(FormattableString.Invariant($"Shot orbit-ship-4e11: turned {_state.Camera.Azimuth * 180 / Math.PI:0.0} deg, tilt {_state.Camera.TiltDegrees:0.0} deg"));
                _state.Camera.ResetOrbit();
                _state.Camera.PinToEntity(ceres.Id, activation.SystemId, _state);
                foreach (var (frames, tag) in new[] { (1, "0.0s"), (8, "0.15s"), (8, "0.3s"), (14, "0.5s"), (30, "1s") })
                {
                    yield return frames;
                    Shot($"mapzoom-tilt-switch-to-ceres-{tag}");
                    yield return 1;
                    Log(FormattableString.Invariant($"Shot tilt-switch-to-ceres-{tag}: tilt {_state.Camera.TiltDegrees:0.0} deg"));
                }
                _state.Camera.PinToEntity(tsundoku.Id, activation.SystemId, _state);
                foreach (var (frames, tag) in new[] { (1, "0.0s"), (14, "0.25s"), (30, "1s") })
                {
                    yield return frames;
                    Shot($"mapzoom-tilt-switch-to-ship-{tag}");
                    yield return 1;
                    Log(FormattableString.Invariant($"Shot tilt-switch-to-ship-{tag}: tilt {_state.Camera.TiltDegrees:0.0} deg"));
                }
                foreach (var f in View("tilt-ceres-250px", ceres, ZoomFor(ceres, 250), 150)) yield return f;
            }
            else
                Log("No Tsundoku in the scenario");

            // Another system's star, generated by type.
            var other = game.Systems.FirstOrDefault(s => s.ID != activation.SystemId && _state.GameClient?.Galaxy.GetSystem(s.ID) != null);
            if (other != null && other.GetAllEntitiesWithDataBlob<StarInfoDB>().FirstOrDefault() is { } star)
            {
                _state.SetActiveSystem(other.ID);
                yield return 30;
                if (!star.TryGetDataBlob<StarInfoDB>(out var si)) throw new KeyNotFoundException(nameof(StarInfoDB));
                Log($"Other star {NameOf(star)}: {si.SpectralType}{si.SpectralSubDivision} {si.LuminosityClass}, {si.Temperature:0} C");
                _state.Camera.PinToEntity(star.Id, other.ID, _state);
                _state.Camera.SetZoomLevel(ZoomFor(star, 330));
                yield return 120;
                Shot("mapzoom-star-other-330px");
                yield return 2;
                _state.Camera.SetZoomLevel(ZoomFor(star, 2000));
                yield return 120;
                Shot("mapzoom-star-other-2000px");
                yield return 2;
            }
            else
                Log("No other system known to the player");
        }

        /// <summary>The ground attack missile of the Orbital Strike QA start: launched at the colony, followed until it burns, shot
        /// coasting and burning at several zooms.</summary>
        IEnumerable<int> MapZoomMissileScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false;
            Log($"Starting {StrikeScenario} (map zoom missile)");
            var activation = lifecycle.QuickstartScenario(StrikeScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
            var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fc = componentInstancesDB.BySlot.Values
                .Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>())
                .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
            if (!game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var missileDesign = factionInfo.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
            fc.GetChildrenInstances()[0].GetAbilityState<WeaponState>().AssignOrdnance(missileDesign);
            var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
            var now = game.TimePulse.GameGlobalDateTime;
            SetTargetFireControlOrder.CreateCommand(game, now, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId);
            SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
            string systemId = activation.SystemId;
            bool coastShot = false;
            int burnShots = 0;
            for (int i = 0; i < 3000 && burnShots < 2; i++)
            {
                var flying = ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().FirstOrDefault(m => m.LaunchedById == ship.Id);
                var m = flying?.OwningEntity;
                bool burning = m is { IsValid: true } && m.TryGetDataBlob<NewtonMoveDB>(out var move) && move.ManuverDeltaV.Length() > 0.5
                    && move.ActionOnDateTime <= game.TimePulse.GameGlobalDateTime;
                if (m is { IsValid: true } && (!coastShot && !burning || burning))
                {
                    systemId = m.Manager!.ManagerID;
                    string tag = burning ? $"burn{burnShots + 1}" : "coast";
                    if (!m.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                    if (!m.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                    Log(FormattableString.Invariant($"Missile {tag} at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}: phase {flying!.Phase}, Δv left {newtonThrustAbilityDB.DeltaV:0} m/s, manoeuvre {newtonMoveDB.ManuverDeltaV.Length():0} m/s"));
                    _state.Camera.PinToEntity(m.Id, systemId, _state);
                    foreach (var zoom in burning && burnShots == 0 ? new[] { 1e10f, 1e11f, 4e11f, 1.2e12f, 2.9e12f } : new[] { 4e11f, 2.9e12f })
                    {
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 60;
                        Shot($"mapzoom-missile-{tag}-{zoom:0.#e0}");
                        yield return 2;
                    }
                    if (burning)
                        burnShots++;
                    else
                        coastShot = true;
                }
                bool coasting = flying?.BurnAt is { } burnAt && burnAt > game.TimePulse.GameGlobalDateTime.AddSeconds(90);
                StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(coasting || flying == null ? 60 : 2));
                yield return 1;
            }
            if (burnShots == 0)
                Log("The missile never burned while followed");

            // Item 9: colony markers on the turning Earth at two game times two hours apart, with the engine's site positions.
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var body = colonyInfoDB.PlanetEntity;
            if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double radiusM = massVolumeDB.RadiusInM;
            float earthZoom = (float)(330 / (radiusM / UniversalConstants.Units.MetersPerAu));
            foreach (var tag in new[] { "t0", "t2h" })
            {
                if (tag == "t2h")
                {
                    var until = game.TimePulse.GameGlobalDateTime.AddHours(2);
                    while (game.TimePulse.GameGlobalDateTime < until)
                    {
                        StepTo(game, game.TimePulse.GameGlobalDateTime.AddMinutes(10) < until ? game.TimePulse.GameGlobalDateTime.AddMinutes(10) : until);
                        yield return 1;
                    }
                }
                _state.Camera.PinToEntity(body.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(earthZoom);
                yield return 120;
                Shot($"mapzoom-colonies-{tag}");
                yield return 2;
                foreach (var c in body.Manager!.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity?.Id == body.Id))
                {
                    if (!c.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                    if (!c.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
                    var rel = positionDB.RelativePosition;
                    var site = info.SiteLatitudeDeg is { } lat && info.SiteLongitudeDeg is { } lon
                        ? Pulsar4X.Colonies.ColonySites.UpAt(body, lat, lon, game.TimePulse.GameGlobalDateTime) * radiusM : rel;
                    Log(FormattableString.Invariant($"Colonies {tag} {game.TimePulse.GameGlobalDateTime:u}: {NameOf(c)} site {info.SiteLatitudeDeg:0.0}, {info.SiteLongitudeDeg:0.0}; engine position ({rel.X / 1000:0}, {rel.Y / 1000:0}, {rel.Z / 1000:0}) km, turned site now ({site.X / 1000:0}, {site.Y / 1000:0}, {site.Z / 1000:0}) km"));
                }
            }
        }
    }
}
