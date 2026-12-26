using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Windows;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: shots of the Industry Map's views (<see cref="IndustryMapScript"/>).</summary>
        public const string IndustryMapFlag = "--dev-autotest-industry-map";

        static bool IndustryMapFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, IndustryMapFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>The Industry Map on the Early Tech quickstart: every view, then a box on the flow map clicked with the mouse.</summary>
        IEnumerable<int> IndustryMapScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            var map = IndustryMapWindow.GetInstance();
            map.SetActive(true);
            foreach (var view in Enum.GetValues<IndustryMapWindow.View>())
            {
                map.Open(view);
                yield return SettleFrames;
                Shot("industry-" + view);
                yield return 2;
            }

            map.Open(IndustryMapWindow.View.Flow);
            yield return SettleFrames;
            var at = map.CentreOf(IndustryMapGraph.EndId("Ship supports"));
            var io = ImGuiNET.ImGui.GetIO();
            io.AddMousePosEvent(at.X, at.Y);
            yield return 4;
            io.AddMouseButtonEvent(0, true);
            yield return 4;
            io.AddMouseButtonEvent(0, false);
            yield return SettleFrames;
            Shot("industry-clicked");
            yield return 2;
        }
    }
}
