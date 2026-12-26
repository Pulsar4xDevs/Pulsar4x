using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Names;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="TargetBodyFlag"/>: the comp-designer-target-body-1219 job's shots (<see cref="TargetBodyScript"/>): the
        /// Component Designer's "Preview at" world on a solar panel, a solar farm, the Cargo Shuttlebay, the Spaceport, the Prefab
        /// Spaceport and the Prefab RoboMiner at Earth, Luna and Mars; the dropdown open with colonies only and with "All bodies".
        /// </summary>
        public const string TargetBodyFlag = "--dev-autotest-target-body";

        static bool TargetBodyFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, TargetBodyFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> TargetBodyScript()
        {
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            int player = lifecycle.Faction?.Id ?? -1;
            var sol = game.Systems.First(s => s.ID == activation.SystemId);
            Entity Body(string name) => sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
                .First(b => b.TryGetDataBlob<NameDB>(out var n) && n.DefaultName == name);
            var display = ComponentDesignDisplay.GetInstance();
            ComponentDesignWindow.GetInstance().SetActive();
            ComponentDetailPreview.AutotestShow3D = false;
            yield return SettleFrames;

            var shots = new (string Template, string Tag, string[] Bodies)[]
            {
                ("solarArray", "solar-panel", new[] { "Earth", "Luna", "Mars" }),
                ("solar-farm", "solar-farm", new[] { "Earth", "Luna", "Mars" }),
                ("cargo-Shuttlebay", "shuttlebay", new[] { "Earth", "Luna", "Mars" }),
                ("spaceport", "spaceport", new[] { "Earth", "Luna" }),
                ("planetary-spaceport-crate", "prefab-spaceport", new[] { "Earth", "Luna" }),
                ("automine", "prefab-robominer", new[] { "Earth", "Luna" }),
            };
            foreach (var (template, tag, bodies) in shots)
            {
                if (!ComponentDesignWindow.SelectTemplate(template))
                {
                    Log($"No template {template} in the Component Designer");
                    continue;
                }
                foreach (var name in bodies)
                {
                    var body = Body(name);
                    display.AutotestPreviewBody = body;
                    yield return SettleFrames;
                    var designer = display.AutotestDesigner;
                    if (designer != null)
                        Log($"{template} at {name}: " + string.Join(" | ", TargetBodyPreview.Rows(designer, body, player)
                            .Select(r => $"{r.Label} = {r.Value} [{r.Verdict}]")));
                    Shot($"tb-{tag}-{name.ToLowerInvariant()}");
                    yield return 2;
                }
            }

            // Cargo drop pods 1219: Light shuttles (class 1), with the row on cargo packed in drop pods. Long-range shuttles need
            // Composite Materials, which this start lacks.
            if (ComponentDesignWindow.SelectTemplate("cargo-Shuttlebay") && display.AutotestDesigner is { } bay
                && bay.TryGetProperty("Shuttle Class", out var shuttleClass))
            {
                foreach (var (cls, tag, bodies) in new[] { (1, "light", new[] { "Earth", "Luna" }) })
                {
                    shuttleClass.SetValueFromInput(cls);
                    Log($"Shuttle Class set to {cls}: now {shuttleClass.Value}");
                    foreach (var name in bodies)
                    {
                        var body = Body(name);
                        display.AutotestPreviewBody = body;
                        yield return SettleFrames;
                        Log($"cargo-Shuttlebay ({tag}) at {name}: " + string.Join(" | ", TargetBodyPreview.Rows(bay, body, player)
                            .Select(r => $"{r.Label} = {r.Value} [{r.Verdict}]")));
                        Shot($"tb-shuttlebay-{tag}-{name.ToLowerInvariant()}");
                        yield return 2;
                    }
                }
            }

            // A part with nothing that depends on the world: no selector.
            if (ComponentDesignWindow.SelectTemplate("naval-academy"))
            {
                yield return SettleFrames;
                Shot("tb-no-selector-naval-academy");
                yield return 2;
            }

            // The dropdown open: colonies only, then with All bodies ticked.
            ComponentDesignWindow.SelectTemplate("cargo-Shuttlebay");
            display.AutotestPreviewBody = Body("Earth");
            yield return SettleFrames;
            var io = ImGuiNET.ImGui.GetIO();
            IEnumerable<int> Click(System.Numerics.Vector2 at)
            {
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return 10;
            }
            foreach (int wait in Click(ComponentDesignDisplay.AutotestPreviewComboAt))
                yield return wait;
            Shot("tb-dropdown-colonies-only");
            yield return 2;
            foreach (int wait in Click(ComponentDesignDisplay.AutotestPreviewComboAt)) // closes it
                yield return wait;
            display.AutotestPreviewAllBodies = true;
            yield return SettleFrames;
            Shot("tb-all-bodies-ticked");
            yield return 2;
            foreach (int wait in Click(ComponentDesignDisplay.AutotestPreviewComboAt))
                yield return wait;
            Shot("tb-dropdown-all-bodies");
            yield return 2;
            if (lifecycle.Faction != null && lifecycle.Faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info))
                Log("All bodies: " + string.Join(", ", TargetBodyPreview.Options(info, player, sol, true).Select(o => o.Label.Trim())));
            foreach (int wait in Click(ComponentDesignDisplay.AutotestPreviewComboAt))
                yield return wait;
            ComponentDesignWindow.GetInstance().SetActive(false);
        }
    }
}
