using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Factions;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the ship-designer-layout-a-1219 job's shots (<see cref="DesignerLayoutAScript"/>).</summary>
        public const string DesignerLayoutAFlag = "--dev-autotest-designer-layout-a";

        static bool DesignerLayoutAFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DesignerLayoutAFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The Ship Design window, with the Early Tech Newton Tug, in its one layout (no "Screen: A B C" switch), and its size over:
        /// (b) a real app minimise and restore (SDL; when the window manager will not minimise it, the same 0x0 display size is
        /// forced through <see cref="ImGuiSDL3.AutotestMinimised"/>, and the log says so); (c) an ImGui collapse and expand by a
        /// double-click on the title bar; (d) the app window made 1024x640 and then big again. The designer's size is logged at each step.
        /// </summary>
        IEnumerable<int> DesignerLayoutAScript()
        {
            yield return 30;
            var big = new System.Drawing.Size(1600, 900);
            _window.Size = big;
            yield return 10;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {TugScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(TugScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            lifecycle.Game!.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            DesignerUiHooks.Recording = true;
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            yield return 5;
            var tug = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Newton Tug");
            if (tug != null)
                designer.AutotestSelect(tug);
            Log(tug != null ? "Newton Tug selected" : "the player has no Newton Tug: the first design is shown");
            yield return SettleFrames;

            var io = ImGui.GetIO();
            void Sizes(string step)
            {
                var f = designer.AutotestFrame;
                var kept = designer.AutotestSizeKeeper.Wanted;
                string keptText = kept is { } k ? FormattableString.Invariant($"{k.X:0}x{k.Y:0}") : "none";
                Log(FormattableString.Invariant(
                    $"SIZE {step}: app {_window.Width}x{_window.Height} minimised {_window.IsMinimized}, display {io.DisplaySize.X:0}x{io.DisplaySize.Y:0}, designer at {f.Pos.X:0},{f.Pos.Y:0} size {f.Size.X:0}x{f.Size.Y:0}{(f.Collapsed ? " (collapsed)" : "")}, kept {keptText}"));
            }

            // ---- (a) the window in its one layout ----
            DesignerUiHooks.Clear();
            yield return 3;
            foreach (var hook in new[] { "layout-A", "layout-B", "layout-C", "left-toggle", "show-designs" })
                Log($"control '{hook}': {(DesignerUiHooks.TryGet(hook, out _, out _) ? "DRAWN (should be gone)" : "not drawn (good)")}");
            foreach (var hook in new[] { "tab-parts", "tab-designs", "tab-design", "tab-stats", "tab-rules", "tab-check", "view-toggle", "auto-layout", "canvas" })
                Log($"control '{hook}': {(DesignerUiHooks.TryGet(hook, out _, out _) ? "drawn" : "MISSING")}");
            Sizes("a: opened");
            var opened = designer.AutotestFrame.Size;
            Shot("a-layout-1600x900");
            yield return 2;

            // ---- (b) app minimise and restore ----
            _window.Minimize();
            for (int i = 0; i < 60 && !_window.IsMinimized; i++)
                yield return 1;
            bool real = _window.IsMinimized;
            if (!real)
            {
                Log("the window manager did not minimise the window: forcing the minimised path (display size 0x0) instead");
                ImGuiSDL3.AutotestMinimised = true;
            }
            else
                Log("the app window is minimised (SDL)");
            yield return 30;
            Sizes("b: while minimised");
            if (real)
            {
                _window.Restore();
                for (int i = 0; i < 60 && _window.IsMinimized; i++)
                    yield return 1;
            }
            ImGuiSDL3.AutotestMinimised = false;
            yield return SettleFrames;
            Sizes("b: restored");
            Log(designer.AutotestFrame.Size == opened ? "restore kept the designer's size" : "RESTORE CHANGED THE DESIGNER'S SIZE");
            Shot(real ? "b-after-minimise-restore" : "b-after-simulated-minimise-restore");
            yield return 2;

            // ---- (c) ImGui collapse and expand (double-click on the title bar) ----
            IEnumerable<int> DoubleClickTitle()
            {
                // Clear of ImGui's double-click time since the last click, so these two are a double-click and not a third and fourth.
                var since = System.Diagnostics.Stopwatch.StartNew();
                while (since.Elapsed.TotalSeconds < io.MouseDoubleClickTime * 2)
                    yield return 1;
                var f = designer.AutotestFrame;
                var at = f.Pos + new Vector2(f.Size.X * 0.6f, ImGui.GetFrameHeight() / 2);
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                for (int k = 0; k < 2; k++)
                {
                    io.AddMouseButtonEvent(0, true);
                    yield return 1;
                    io.AddMouseButtonEvent(0, false);
                    yield return 1;
                }
                // Off the window, so no hover tint in the shot.
                io.AddMousePosEvent(_window.Width - 5, _window.Height - 5);
                yield return 5;
            }
            foreach (int w in DoubleClickTitle())
                yield return w;
            yield return 5;
            Sizes("c: collapsed");
            if (!designer.AutotestFrame.Collapsed)
                Log("the double-click did not collapse the window");
            Shot("c-collapsed");
            yield return 2;
            foreach (int w in DoubleClickTitle())
                yield return w;
            yield return SettleFrames;
            Sizes("c: expanded");
            Log(designer.AutotestFrame.Size == opened ? "collapse and expand kept the designer's size" : "COLLAPSE AND EXPAND CHANGED THE DESIGNER'S SIZE");
            Shot("c-expanded");
            yield return 2;

            // ---- (d) a smaller app window, then big again ----
            _window.Size = new System.Drawing.Size(1024, 640);
            yield return SettleFrames;
            Sizes("d: app 1024x640");
            Shot("d-app-1024x640");
            yield return 2;
            foreach (int w in Click3D())
                yield return w;
            Shot("d-app-1024x640-3d");
            yield return 2;
            foreach (int w in Click3D())
                yield return w;
            _window.Size = big;
            yield return SettleFrames;
            Sizes("d: app big again");
            Log(designer.AutotestFrame.Size == opened ? "the designer grew back to its size" : "the designer did not grow back to its size");
            Shot("d-app-big-again");
            yield return 2;

            // Minimise while small, then restore: the clamped size comes back, not a shrunk one.
            _window.Size = new System.Drawing.Size(1024, 640);
            yield return SettleFrames;
            _window.Minimize();
            for (int i = 0; i < 60 && !_window.IsMinimized; i++)
                yield return 1;
            if (!_window.IsMinimized)
                ImGuiSDL3.AutotestMinimised = true;
            yield return 30;
            Sizes("d: minimised at 1024x640");
            _window.Restore();
            ImGuiSDL3.AutotestMinimised = false;
            yield return SettleFrames;
            Sizes("d: restored at 1024x640");
            _window.Size = big;
            yield return SettleFrames;
            Sizes("e: big again, 3D");
            foreach (int w in Click3D())
                yield return w;
            Shot("e-layout-1600x900-3d");
            yield return 2;
            foreach (int w in Click3D())
                yield return w;

            // ---- (f) the bug, with the old sizing (constraints from the viewport every frame), for the report ----
            ShipDesignWindow.AutotestOldSizing = true;
            designer.AutotestPlaceNext = (ImGui.GetMainViewport().WorkPos + new Vector2(ShipDesignWindow.DesignerMargin, ShipDesignWindow.DesignerTop), opened);
            yield return SettleFrames;
            Sizes("f: old sizing, before");
            _window.Minimize();
            for (int i = 0; i < 60 && !_window.IsMinimized; i++)
                yield return 1;
            if (!_window.IsMinimized)
                ImGuiSDL3.AutotestMinimised = true;
            yield return 30;
            Sizes("f: old sizing, minimised");
            _window.Restore();
            ImGuiSDL3.AutotestMinimised = false;
            yield return SettleFrames;
            Sizes("f: old sizing, restored");
            Shot("f-old-sizing-after-minimise-restore");
            yield return 2;
            ShipDesignWindow.AutotestOldSizing = false;
            DesignerUiHooks.Recording = false;

            IEnumerable<int> Click3D()
            {
                if (!DesignerUiHooks.TryGet("view-toggle", out var a, out var b))
                {
                    Log("no 2D/3D button drawn");
                    yield break;
                }
                var at = (a + b) / 2;
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return 2;
                io.AddMousePosEvent(_window.Width - 5, _window.Height - 5);
                yield return SettleFrames;
            }
        }
    }
}
