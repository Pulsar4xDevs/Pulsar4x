using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Api;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Messaging;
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
        /// The fixes-1217 shots, at the window's starting 1280 x 720. In the Early Tech quickstart: the Production tab with a
        /// new job's design picked (where the "Queue the job" button sits) and the map zoomed in on Starship I. In the Warp
        /// Tech quickstart: the Cargo Courier's warp ring in the Ship Design window's 3D view and on the map, and Alpha
        /// Centauri A and B on the map.
        /// </summary>
        IEnumerable<int> Fixes1217Script()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            foreach (int wait in Fixes1217EarlyTech())
                yield return wait;
            foreach (int wait in Fixes1217WarpTech())
                yield return wait;
        }

        IEnumerable<int> Fixes1217EarlyTech()
        {
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting Pulsar4x.Scenario.EarlyTech; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            // The comms window sets the tutorial targets every frame; without it the script's own targets stay.
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");

            // ---- item 2: the Production tab's Queue button at 1280 x 720 ----
            var home = _state.GameClient?.Galaxy.GetSystem(activation.SystemId)?.Entities
                .FirstOrDefault(e => e.Kind == BodyKind.Colony && e.Relation == OwnerRelation.Owned && e.GetView<IndustryView>() != null);
            var production = ProductionPanel.GetInstance();
            production.Open(home?.Id, activation.SystemId);
            yield return 20;
            var industry = home?.GetView<IndustryView>();
            var line = industry?.ProductionLines.FirstOrDefault(l => l.Constructibles.Any(d => d.DesignId == TutorialDirector.TutorialFacilityId));
            if (line == null)
                Log("No production line makes " + TutorialDirector.TutorialFacilityId);
            else
            {
                string design = TutorialDirector.TutorialFacilityId;
                TutorialHighlight.SetTargets("fixes-1217", $"production-new-job:{line.Id} > production-design:{design} > production-queue:{design}");
                foreach (var prefix in new[] { "production-new-job", "production-design:" })
                    foreach (int wait in Fixes1217Click(prefix))
                        yield return wait;
                yield return 20;
                bool lit = TutorialHighlight.TryGetLit("production-queue", out _, out var at);
                Log(FormattableString.Invariant($"Queue button: {(lit ? $"centre at {at.X:0},{at.Y:0}" : "not drawn")}, window {_window.Width} x {_window.Height}, {(lit && at.Y < _window.Height ? "on screen" : "off screen")}"));
                Shot("production-queue-1280x720");
                yield return 2;
                TutorialHighlight.SetTargets(null, null);
            }
            production.SetActive(false);
            yield return 10;

            // ---- item 5: the map zoomed all the way in on Starship I ----
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var starship = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().FirstOrDefault(s => s.FactionOwnerID == faction.Id && NameOf(s).StartsWith("Starship", StringComparison.Ordinal));
            if (starship == null)
                Log("No Starship in the start system");
            else
                foreach (int wait in Fixes1217MapShots(starship, activation.SystemId, "map-starship", new[] { 4e11f, (float)Camera.MaxZoomLevel }))
                    yield return wait;
        }

        IEnumerable<int> Fixes1217Click(string prefix)
        {
            for (int tries = 0; tries < 60 && !TutorialHighlight.TryGetLit(prefix, out _, out _); tries++)
                yield return 1;
            if (!TutorialHighlight.TryGetLit(prefix, out var id, out var at))
            {
                Log($"nothing lit for '{prefix}' (lit: {string.Join(", ", TutorialHighlight.LitIds)})");
                yield break;
            }
            Log($"click {id} at {at.X:0},{at.Y:0}");
            var io = ImGuiNET.ImGui.GetIO();
            io.AddMousePosEvent(at.X, at.Y);
            yield return 2;
            io.AddMouseButtonEvent(0, true);
            yield return 2;
            io.AddMouseButtonEvent(0, false);
            yield return 15;
        }

        IEnumerable<int> Fixes1217MapShots(Entity ship, string systemId, string tag, float[] zooms)
        {
            foreach (var zoom in zooms)
            {
                _state.Camera.PinToEntity(ship.Id, systemId, _state);
                _state.Camera.SetZoomLevel(zoom);
                yield return 150;
                Shot($"{tag}-{zoom:0.#e0}");
                yield return 2;
                Log(FormattableString.Invariant($"Shot {tag}: pinned {NameOf(ship)}, zoom {_state.Camera.ZoomLevel:0.###e0}, tilt {_state.Camera.TiltDegrees:0.0} deg"));
            }
            _state.Camera.Unpin();
        }

        IEnumerable<int> Fixes1217WarpTech()
        {
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

            // ---- item 1: the warp ring in the Ship Design window's 3D view, and on the map ----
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
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var warpShip = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().FirstOrDefault(s => s.FactionOwnerID == faction.Id && (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.Name == "Cargo Courier");
            if (warpShip == null)
                Log("No Cargo Courier ship in the start system");
            else
                foreach (int wait in Fixes1217MapShots(warpShip, activation.SystemId, "map-courier", new[] { 4e11f, 1.5e12f }))
                    yield return wait;

            // ---- item 7: Alpha Centauri A and B ----
            var alpha = game.Systems.FirstOrDefault(s => s.ManagerID == "system-alpha-centauri");
            if (alpha == null)
                Log("No Alpha Centauri system");
            else
            {
                var stars = alpha.GetAllEntitiesWithDataBlob<StarInfoDB>().ToList();
                foreach (var star in stars)
                {
                    if (!star.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    var p = positionDB.AbsolutePosition;
                    Log(FormattableString.Invariant($"{NameOf(star)}: at ({p.X / UniversalConstants.Units.MetersPerAu:0.00}, {p.Y / UniversalConstants.Units.MetersPerAu:0.00}) AU"));
                }
                // Revealed as a jump does (JumpPointReveal): known, the stars shown, and the system pushed to the client.
                info.KnownSystems.Add(alpha.ID);
                foreach (var star in stars)
                    alpha.ShowNeutralEntityToFaction(faction.Id, star.Id);
                game.Messages.Publish(Message.Create(MessageTypes.StarSystemRevealed, stars[0].Id, alpha.ManagerID, faction.Id));
                yield return 30;
                _state.SetActiveSystem(alpha.ID, refresh: true);
                yield return 60;
                if (!stars[0].TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
                var a = positionDB2.AbsolutePosition;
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
