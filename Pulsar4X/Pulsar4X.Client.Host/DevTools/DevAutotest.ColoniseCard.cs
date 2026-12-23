using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Messaging;
using Pulsar4X.Names;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the colonise-button-card-1219 job's shots (<see cref="ColoniseCardScript"/>).</summary>
        public const string ColoniseCardFlag = "--dev-autotest-colonise-card";

        static bool ColoniseCardFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, ColoniseCardFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Colonize button on the entity card. In the Warp Tech quickstart (Mars already holds the player's Mars HQ),
        /// Luna and Mercury are given recon (GeoSurveyLevels.GrantRecon) so they can take a colony. Shots: Luna's card with the
        /// Colonize button under the survey tree; the same card after the button's action (ColonizeAction.Submit), with the new
        /// colony and no button; Mars (the player's colony, no button); an unsurveyed body's card; Jupiter's card (not
        /// colonisable); the System window with its own Colonize button on Mercury.
        /// </summary>
        IEnumerable<int> ColoniseCardScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var sol = game.Systems.Single(s => s.ID == activation.SystemId);
            var bodies = sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>();
            Entity BodyNamed(string name) => bodies.First(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

            foreach (var body in bodies.Where(b => b.HasDataBlob<GeoSurveyableDB>()).Take(40))
                Log($"{NameOf(body)}: survey level {GeoSurveyLevels.GetLevel(body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB) ? geoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB)), faction.Id)}, colonizable {body.HasDataBlob<ColonizeableDB>()}");

            var mars = BodyNamed("Mars");
            var luna = BodyNamed("Luna");
            var mercury = BodyNamed("Mercury");
            var jupiter = BodyNamed("Jupiter");
            // GrantRecon writes the record directly; a real survey also tells the client (GeoSurveyOrder.PublishChanged).
            void Recon(Entity body)
            {
                GeoSurveyLevels.GrantRecon(body, faction.Id);
                game.Messages.Publish(Message.Create(MessageTypes.EntityChanged, entityId: body.Id,
                    systemId: body.Manager!.ManagerID, factionId: faction.Id));
            }
            // An unsurveyed body that is colonisable, so only the survey gate hides the button.
            var unsurveyed = bodies.FirstOrDefault(b => b.HasDataBlob<ColonizeableDB>() && b.TryGetDataBlob<GeoSurveyableDB>(out var g)
                    && GeoSurveyLevels.GetLevel(g, faction.Id) == 0 && NameOf(b) is "Neptune" or "Uranus" or "Venus")
                ?? bodies.First(b => b.TryGetDataBlob<GeoSurveyableDB>(out var g) && GeoSurveyLevels.GetLevel(g, faction.Id) == 0);
            Log($"Unsurveyed body for the shot: {NameOf(unsurveyed)}");

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            Recon(luna);
            Recon(mercury);
            // A minute of game time, so the client's snapshots carry the new survey levels.
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;

            // ---- (a) Luna, surveyed and free: the Colonize button under the survey tree ----
            bool LunaColony() => luna.Manager!.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
                .Any(c => c.FactionOwnerID == faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == luna);
            Log($"Luna colony before: {LunaColony()}");
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(luna.Id, activation.SystemId));
            yield return 60; // let the card finish sliding in
            var lunaView = _state.GameClient?.Galaxy.GetSystem(activation.SystemId)?.GetEntity(luna.Id);
            Log($"Client sees Luna at survey level {lunaView?.GetView<GeoSurveyView>()?.Level}; card offers Colonize: {ColonizeAction.CanColonize(lunaView, false)}");
            Shot("cc-a-luna-colonize-button");
            yield return 2;

            // ---- (b) the button's action, then the card shows the colony and no button ----
            ColonizeAction.Submit(_state.GameClient, luna.Id);
            yield return 10;
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;
            Log($"Luna colony after: {LunaColony()}");
            Shot("cc-b-luna-after-colonize");
            yield return 2;

            // ---- Mars already holds the player's colony: no button ----
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(mars.Id, activation.SystemId));
            yield return SettleFrames;
            Shot("cc-b2-mars-own-colony");
            yield return 2;

            // ---- (c) an unsurveyed body: no button ----
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(unsurveyed.Id, activation.SystemId));
            yield return SettleFrames;
            Shot("cc-c-unsurveyed-" + FileSafe(NameOf(unsurveyed)));
            yield return 2;

            // ---- (d) Jupiter, not colonisable: no button ----
            Recon(jupiter);
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(jupiter.Id, activation.SystemId));
            yield return SettleFrames;
            Shot("cc-d-jupiter-not-colonizable");
            yield return 2;

            // ---- (e) the System window keeps its own Colonize button (Mercury) ----
            var systemWindow = SystemWindow.GetInstance();
            systemWindow.SetActive(true);
            yield return SettleFrames;
            Shot("cc-e-system-window");
            yield return 2;

        }
    }
}
