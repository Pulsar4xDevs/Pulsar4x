using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Components;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the plumes job's shots (<see cref="PlumesScript"/>).</summary>
        public const string PlumesFlag = "--dev-autotest-plumes";

        static bool PlumesFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, PlumesFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The plumes job's shots. In the Early Tech quickstart: Starship I given a prograde burn and shot under thrust at several
        /// zooms (and turned and tilted), then hit by the dev test hit while burning (the hit replay's 3D X-ray), and its design in the
        /// Ship Design window's 3D view with the Burn preview at full and part thrust. In the Orbital Strike QA start: the ground
        /// attack missile burning at close zoom. Runs on the build before the plumes job too (the Burn preview is set by reflection,
        /// so it is skipped there).
        /// </summary>
        IEnumerable<int> PlumesScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            foreach (int wait in PlumesStarship())
                yield return wait;
            foreach (int wait in PlumesMissile())
                yield return wait;
        }

        IEnumerable<int> PlumesStarship()
        {
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting Pulsar4x.Scenario.EarlyTech; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var starship = system.GetAllEntitiesWithDataBlob<ShipInfoDB>()
                .FirstOrDefault(s => s.FactionOwnerID == faction.Id && NameOf(s).StartsWith("Starship", StringComparison.Ordinal));
            if (starship == null)
            {
                Log("No Starship in the start system");
                yield break;
            }

            // ---- a prograde burn, centred so the ship is a minute into it when shot ----
            if (!starship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!starship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double mass = massVolumeDB.MassTotal;
            double dv = Math.Min(1500, 0.6 * thrust.DeltaV);
            double fuel = OrbitalMath.TsiolkovskyFuelUse(mass, thrust.ExhaustVelocity, dv);
            double burnS = thrust.FuelBurnRate > 0 ? fuel / thrust.FuelBurnRate : 0;
            var now = game.TimePulse.GameGlobalDateTime;
            var node = now + TimeSpan.FromSeconds(burnS / 2 + 30);
            Log(FormattableString.Invariant($"Starship: thrust {thrust.ThrustInNewtons:0} N, mass {mass:0} kg, Δv {thrust.DeltaV:0} m/s; burn {dv:0} m/s prograde over {burnS:0} s, node at +{(node - now).TotalSeconds:0} s"));
            game.OrderHandler.HandleOrder(NewtonThrustAction.CreateCommand(faction.Id, starship, node, new Vector3(0, dv, 0), burnS, "Plumes test burn"));
            StepTo(game, now + TimeSpan.FromSeconds(Math.Min(90, burnS / 2 + 25)));
            yield return 30;
            bool burning = starship.TryGetDataBlob<NewtonMoveDB>(out var move) && move.ManuverDeltaV.Length() > 0 && move.ActionOnDateTime <= starship.StarSysDateTime;
            Log(FormattableString.Invariant($"Starship at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}: burning {burning}, manoeuvre left {(move?.ManuverDeltaV.Length() ?? 0):0} m/s"));

            foreach (var zoom in new[] { 1e11f, 4e11f, 1.2e12f, (float)Camera.MaxZoomLevel })
            {
                _state.Camera.PinToEntity(starship.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                yield return 150;
                Shot($"plumes-starship-burn-{zoom:0.#e0}");
                yield return 2;
                Log(FormattableString.Invariant($"Shot starship-burn-{zoom:0.#e0}: zoom {_state.Camera.ZoomLevel:0.###e0}, tilt {_state.Camera.TiltDegrees:0.0} deg"));
            }
            // Turned and tilted (a right drag), to see the plumes in 3D.
            _state.Camera.SetZoomLevel(1.2e12f);
            yield return 60;
            _state.Camera.Orbit(220, -60);
            yield return 40;
            Shot("plumes-starship-burn-orbited");
            yield return 2;
            Log(FormattableString.Invariant($"Shot starship-burn-orbited: turned {_state.Camera.Azimuth * 180 / Math.PI:0.0} deg, tilt {_state.Camera.TiltDegrees:0.0} deg"));
            _state.Camera.ResetOrbit();

            // ---- the hit replay: Starship hit while it burns ----
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            var scene = ShipSceneBuilder.Build(starship);
            string? problem = viewer.AutotestRunTestHit(starship, DamageSim3DTestHit.Hits(DamageReplayRecord.SnapshotOf(scene).WidthM).ToList());
            Log($"Test hit on the burning Starship: {problem ?? "ok"}");
            if (!viewer.AutotestMaximised)
                viewer.AutotestToggleMaximised();
            viewer.AutotestShowTab("3D X-ray");
            foreach (var (view, yaw, pitch) in new[] { ("iso", 210f, 30f), ("astern", 150f, 15f) })
            {
                viewer.AutotestSetStep(0);
                viewer.AutotestXRayView(yaw, pitch, 1f);
                yield return SettleFrames;
                Shot($"plumes-replay-xray-{view}");
                yield return 2;
            }
            viewer.AutotestToggleMaximised();
            viewer.SetActive(false);
            yield return 10;

            // ---- the Ship Design window's 3D view, with the Burn preview ----
            if (!starship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            var view3D = designer.AutotestOpen3D(design);
            yield return SettleFrames;
            var throttle = typeof(Model3DView).GetProperty("EngineThrottle");
            foreach (var (tag, value, yaw, pitch) in new[] { ("full-iso", 1f, 215f, 25f), ("full-astern", 1f, 160f, 10f), ("part-iso", 0.25f, 215f, 25f), ("idle-iso", 0f, 215f, 25f) })
            {
                if (throttle == null && value != 1f)
                    continue;
                throttle?.SetValue(view3D, value);
                view3D.Camera.SetView(yaw, pitch);
                yield return SettleFrames;
                Shot($"plumes-designer-3d-{(throttle == null ? "iso" : tag)}");
                yield return 2;
                Log($"Shot designer-3d-{tag}: Burn preview {(throttle == null ? "not in this build" : value.ToString("0.##"))}");
            }
            throttle?.SetValue(view3D, 0f);
            designer.SetActive(false);
            yield return 10;
        }

        IEnumerable<int> PlumesMissile()
        {
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {StrikeScenario} (plumes missile)");
            var activation = lifecycle.QuickstartScenario(StrikeScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
            var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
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
            for (int i = 0; i < 3000; i++)
            {
                var flying = ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().FirstOrDefault(m => m.LaunchedById == ship.Id);
                var m = flying?.OwningEntity;
                bool burning = m is { IsValid: true } && m.TryGetDataBlob<NewtonMoveDB>(out var mv) && mv.ManuverDeltaV.Length() > 0.5
                    && mv.ActionOnDateTime <= game.TimePulse.GameGlobalDateTime;
                if (burning)
                {
                    if (!m!.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                    Log(FormattableString.Invariant($"Missile burning at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}: phase {flying!.Phase}, thrust {newtonThrustAbilityDB.ThrustInNewtons:0} N"));
                    _state.Camera.PinToEntity(m.Id, m.Manager!.ManagerID, _state);
                    foreach (var zoom in new[] { 4e11f, 2.9e12f })
                    {
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 60;
                        Shot($"plumes-missile-burn-{zoom:0.#e0}");
                        yield return 2;
                    }
                    _state.Camera.Orbit(220, -60);
                    yield return 40;
                    Shot("plumes-missile-burn-orbited");
                    yield return 2;
                    _state.Camera.ResetOrbit();
                    yield break;
                }
                bool coasting = flying?.BurnAt is { } burnAt && burnAt > game.TimePulse.GameGlobalDateTime.AddSeconds(90);
                StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(coasting || flying == null ? 60 : 2));
                yield return 1;
            }
            Log("The missile never burned while followed");
        }
    }
}
