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
        /// Earth's radius from Earth's centre, the camera pins to the ship at several close zooms (3D hull, tilted) and shoots.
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
            }
            int shots = 0, over = 0;
            var start = game.TimePulse.GameGlobalDateTime;
            for (int step = 0; step <= 400 && shots < 14; step++)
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
                    foreach (var zoom in new[] { 3e7f, 4.5e7f, 6e7f, 8e7f, 2e9f, 1e10f, 4e10f, 4e11f })
                    {
                        _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 150;
                        string name = $"earthship-{shots}-{zoom:0e0}";
                        Shot("map3d-" + name);
                        yield return 2;
                        Log(FormattableString.Invariant($"Shot {name}: Polaris {mapDist / earthR:0.00} R from Earth's centre on the map, tilt {_state.Camera.TiltDegrees:0.0} deg"));
                    }
                }
                StepTo(game, start + TimeSpan.FromMinutes(1 * (step + 1)));
                yield return 5;
            }
        }
    }
}
