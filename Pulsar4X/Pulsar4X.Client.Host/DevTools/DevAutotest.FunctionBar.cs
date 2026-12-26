using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: shots of the function bar down the left edge (<see cref="FunctionBarScript"/>).</summary>
        public const string FunctionBarFlag = "--dev-autotest-function-bar";

        static bool FunctionBarFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, FunctionBarFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The function bar on the Early Tech quickstart: slid out, slid out with Production open (lit) and a row hovered,
        /// part way through sliding in, slid in, slid in with a row hovered. The bar's setting is put back after.
        /// </summary>
        IEnumerable<int> FunctionBarScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            bool wasCollapsed = _state.GameSettings.FunctionBarCollapsed;
            _state.GameSettings.FunctionBarCollapsed = false;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            yield return SettleFrames;
            Shot("fb-a-out");
            yield return 2;

            var io = ImGuiNET.ImGui.GetIO();
            FunctionBar.GetInstance().Press(FunctionBar.Function.Production, false);
            io.AddMousePosEvent(60, 230);
            yield return SettleFrames;
            Shot("fb-b-out-production-lit-hover");
            yield return 2;

            io.AddMousePosEvent(900, 600);
            _state.GameSettings.FunctionBarCollapsed = true;
            yield return 4;
            Shot("fb-c-sliding-in");
            yield return SettleFrames;
            Shot("fb-d-in");
            yield return 2;

            io.AddMousePosEvent(20, 230);
            yield return SettleFrames;
            Shot("fb-e-in-hover");
            yield return 2;

            // The kit title bar on the docked Production window, wide, and on a floating window.
            io.AddMousePosEvent(900, 600);
            _state.GameSettings.FunctionBarCollapsed = false;
            yield return SettleFrames;
            Shot("tb-a-docked");
            yield return 2;
            DockLayout.Wide = true;
            yield return SettleFrames;
            Shot("tb-b-docked-wide");
            yield return 2;
            DockLayout.Wide = false;
            FunctionBar.GetInstance().Press(FunctionBar.Function.Production, false);
            SystemWindow.GetInstance().SetActive(true);
            yield return SettleFrames;
            Shot("tb-c-floating");
            yield return 2;
            // Dragged by its title bar, the floating window moves.
            io.AddMousePosEvent(600, 76);
            yield return 2;
            io.AddMouseButtonEvent(0, true);
            yield return 2;
            for (int i = 1; i <= 10; i++)
            {
                io.AddMousePosEvent(600 + 30 * i, 76 + 30 * i);
                yield return 1;
            }
            io.AddMouseButtonEvent(0, false);
            yield return SettleFrames;
            Shot("tb-d-floating-dragged");
            yield return 2;

            // Opened from elsewhere (the status strip calls SetActive), the function's row still lights.
            SystemWindow.GetInstance().SetActive(false);
            LedgerWindow.GetInstance().SetActive(true);
            yield return SettleFrames;
            Shot("fb-f-finance-from-strip");
            yield return 2;
            ResearchWindow.GetInstance().SetActive(true);
            yield return SettleFrames;
            Shot("fb-g-research-from-strip");
            yield return 2;

            _state.GameSettings.FunctionBarCollapsed = wasCollapsed;
        }
    }
}
