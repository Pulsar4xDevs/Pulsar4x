using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With this flag: the sensor designer's graph for the passive sensor and the thermal scanner, with a star (K6).</summary>
        public const string SensorStarCurveFlag = "--dev-autotest-sensor-star-curve";

        static bool SensorStarCurveFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, SensorStarCurveFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> SensorStarCurveScript()
        {
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false;
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            var sol = game.Systems.First(s => s.ID == activation.SystemId);
            var earth = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
                .First(b => b.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var n) && n.DefaultName == "Earth");
            var display = ComponentDesignDisplay.GetInstance();
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            foreach (var template in new[] { "passive-sensor", "active-sensor" })
            {
                if (!ComponentDesignWindow.SelectTemplate(template))
                {
                    Log($"No template {template} in the Component Designer");
                    continue;
                }
                display.AutotestPreviewBody = earth;
                yield return SettleFrames;
                Shot("sensor-graph-" + template);
                yield return 3;
            }
            Finish("sensor star curve shots done");
        }
    }
}
