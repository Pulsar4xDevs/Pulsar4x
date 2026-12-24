using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: one 1 h step of the Sol Flashpoint fight, shot while it runs (<see cref="CombatStallScript"/>).</summary>
        public const string CombatStallFlag = "--dev-autotest-combat-stall";

        static bool CombatStallFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, CombatStallFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The combatstall job's shots. Starts the Sol Flashpoint scenario with the client's own threading (not single thread),
        /// sets the time step to 1 hour, presses Step once, and shoots the screen a few seconds in, half a minute in and after
        /// the step ends, logging the global date and the system's own clock each time.
        /// </summary>
        IEnumerable<int> CombatStallScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            const string scenario = "Pulsar4x.Scenario.ExpanseFlashpoint";
            Log($"Starting {scenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var client = _state.GameClient ?? throw new InvalidOperationException("no game client");
            var start = game.TimePulse.GameGlobalDateTime;

            client.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromHours(1)));
            yield return 10;
            Shot("combatstall-0-before-step");
            yield return 2;

            var wall = Stopwatch.StartNew();
            client.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.StepOnce));
            Log($"Step of 1 h pressed at {start:yyyy-MM-dd HH:mm:ss}");
            string Clocks() => FormattableString.Invariant(
                $"wall {wall.Elapsed.TotalSeconds:0.0} s: running {game.TimePulse.IsRunning}, global +{(game.TimePulse.GameGlobalDateTime - start).TotalSeconds:0} s, system +{(system.ManagerSubpulses.StarSysDateTime - start).TotalSeconds:0} s, client shows {client.Galaxy.Time.GameDateTime:HH:mm:ss}, processing {system.ManagerSubpulses.CurrentProcess}");

            int shot = 1;
            foreach (double at in new[] { 3.0, 15.0, 30.0 })
            {
                while (wall.Elapsed.TotalSeconds < at && game.TimePulse.IsRunning)
                    yield return 1;
                if (!game.TimePulse.IsRunning)
                    break;
                Log(Clocks());
                Shot(FormattableString.Invariant($"combatstall-{shot++}-during-{at:0}s"));
                yield return 2;
            }
            while (game.TimePulse.IsRunning && wall.Elapsed < TimeSpan.FromMinutes(8))
                yield return 1;
            Log("Step done: " + Clocks());
            yield return 30;
            Log("After: " + Clocks());
            Shot("combatstall-9-after-step");
            yield return 2;
        }
    }
}
