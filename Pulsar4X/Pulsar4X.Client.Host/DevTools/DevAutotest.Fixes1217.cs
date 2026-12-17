using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the fixes-1217 shots (<see cref="Fixes1217Script"/>).</summary>
        public const string Fixes1217Flag = "--dev-autotest-fixes-1217";

        static bool Fixes1217From() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, Fixes1217Flag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The fixes-1217 shots in the Warp Tech quickstart, at the window's starting 1280 x 720: the Cargo Courier's warp ring in
        /// the Ship Design window's 3D view, the map zoomed all the way in on the Starship, and Alpha Centauri A and B on the map.
        /// </summary>
        IEnumerable<int> Fixes1217Script()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var info = faction.GetDataBlob<FactionInfoDB>();

            // ---- item 1: the warp ring in the Ship Design window's 3D view ----
            var courier = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Cargo Courier");
            if (courier == null)
                Log("No Cargo Courier design");
            else
            {
                var designer = ShipDesignWindow.GetInstance();
                designer.SetActive();
                var view = designer.AutotestOpen3D(courier);
                yield return SettleFrames;
                int beads = ShipSceneBuilder.BuildForDesign(courier, game.StartingGameData)!.Geometry3D!.Modules.Count(v => v.ZoneId == "warp-ring");
                Log($"Cargo Courier: {beads} warp-ring beads in its scene");
                view.Camera.SetView(215f, 25f);
                yield return SettleFrames;
                Shot("warp-ring-designer-iso");
                yield return 2;
                view.Camera.SetView(180f, 5f);
                yield return SettleFrames;
                Shot("warp-ring-designer-astern");
                yield return 2;
                designer.SetActive(false);
                yield return 10;
            }

            // ---- item 5: the map zoomed all the way in on the Starship ----
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var starship = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().FirstOrDefault(s => s.FactionOwnerID == faction.Id && NameOf(s).StartsWith("Starship", StringComparison.Ordinal));
            if (starship == null)
                Log("No Starship in the start system");
            else
            {
                foreach (var zoom in new[] { 4e11f, (float)Camera.MaxZoomLevel })
                {
                    _state.Camera.PinToEntity(starship.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return 150;
                    Shot($"map-starship-{zoom:0.#e0}");
                    yield return 2;
                    Log(FormattableString.Invariant($"Shot map-starship: pinned {NameOf(starship)}, zoom {_state.Camera.ZoomLevel:0.###e0}, tilt {_state.Camera.TiltDegrees:0.0} deg"));
                }
                _state.Camera.Unpin();
            }

            // ---- item 7: Alpha Centauri A and B ----
            var alpha = game.Systems.FirstOrDefault(s => s.ManagerID == "system-alpha-centauri");
            if (alpha == null)
                Log("No Alpha Centauri system");
            else
            {
                var stars = alpha.GetAllEntitiesWithDataBlob<StarInfoDB>().ToList();
                foreach (var star in stars)
                {
                    var p = star.GetDataBlob<PositionDB>().AbsolutePosition;
                    Log(FormattableString.Invariant($"{NameOf(star)}: at ({p.X / UniversalConstants.Units.MetersPerAu:0.00}, {p.Y / UniversalConstants.Units.MetersPerAu:0.00}) AU"));
                }
                info.KnownSystems.Add(alpha.ID);
                _state.SetActiveSystem(alpha.ID, refresh: true);
                yield return 60;
                var a = stars[0].GetDataBlob<PositionDB>().AbsolutePosition;
                foreach (var (zoom, tag) in new[] { (12f, "wide"), (200f, "a-close") })
                {
                    _state.Camera.CenterOnPosition(a.X, a.Y, a.Z);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return 60;
                    Shot($"alpha-centauri-{tag}");
                    yield return 2;
                }
            }
        }
    }
}
