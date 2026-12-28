using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Input;
using SDL3;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the Navigator at the right edge, worked with the mouse (<see cref="NavigatorScript"/>).</summary>
        public const string NavigatorFlag = "--dev-autotest-navigator";

        static bool NavigatorFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, NavigatorFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The Navigator on the Early Tech quickstart: slid in and out by its button, its icons and its key; folded, searched and
        /// scrolled; with a card, the log and a designer beside it; and the tutorial finding its way to a row while it is slid in.
        /// </summary>
        IEnumerable<int> NavigatorScript()
        {
            // With --nav-1080p at that size, else as the window opens.
            if (Environment.GetCommandLineArgs().Contains("--nav-1080p"))
                _window.Size = new System.Drawing.Size(1920, 1080);
            else
                _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            _state.GameSettings.NavigatorCollapsed = false;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var io = ImGui.GetIO();
            var system = _state.GameClient?.Galaxy?.GetSystem(activation.SystemId) ?? throw new InvalidOperationException("no start system");
            int Body(string name) => system.Entities.First(e => e.GetView<NameView>()?.Name == name && e.Kind != BodyKind.Colony).Id;

            int wrong = 0;
            void Check(bool ok, string what)
            {
                if (!ok) wrong++;
                Log($"{(ok ? "ok" : "WRONG")}: {what}");
            }
            IEnumerable<int> Click(float x, float y, int button = 0)
            {
                io.AddMousePosEvent(x, y);
                yield return 2;
                io.AddMouseButtonEvent(button, true);
                yield return 2;
                io.AddMouseButtonEvent(button, false);
                yield return SettleFrames;
            }
            // The icons down the rail: 0 to 4 the filters, 5 the slide button.
            IEnumerable<int> ClickRail(int index)
                => Click(io.DisplaySize.X - 30f, StatusStrip.Bottom + 12f + 17f + index * 36f + (index == 5 ? 10f : 0f));
            // Where a row is, found as the tutorial finds it; null when it is not drawn.
            System.Numerics.Vector2? at = null;
            IEnumerable<int> Find(string id)
            {
                TutorialHighlight.SetTargets("nav-autotest", id);
                yield return 6;
                at = TutorialHighlight.TryGetLit(id, out _, out var centre) ? centre : null;
                TutorialHighlight.SetTargets(null, null);
                yield return 2;
            }

            float outWidth = Navigator.ShownWidth;
            Shot("nav-a-out");
            yield return 2;

            foreach (int w in ClickRail(5)) yield return w;
            float inWidth = Navigator.ShownWidth;
            Check(_state.GameSettings.NavigatorCollapsed && inWidth < 60f && outWidth > 300f, $"the slide button slides it in: {outWidth} to {inWidth} px");
            Shot("nav-b-in");
            yield return 2;
            foreach (int w in Find("selector-body:" + Body("Earth"))) yield return w;
            Check(at == null, "slid in, no rows are drawn");

            foreach (int w in ClickRail(2)) yield return w;
            Check(!_state.GameSettings.NavigatorCollapsed && Navigator.ShownWidth == outWidth, "the Colonies icon slides it out");
            Shot("nav-c-colonies");
            yield return 2;
            foreach (int w in ClickRail(2)) yield return w;
            Check(_state.GameSettings.NavigatorCollapsed, "the lit icon again puts it away");

            var keys = new SystemMapHotKeys();
            var n = new SDL.Event { Type = (uint)SDL.EventType.KeyUp };
            n.Key.Key = SDL.Keycode.N;
            keys.HandleEvent(n);
            yield return 4;
            float part = Navigator.ShownWidth;
            Shot("nav-d-sliding");
            yield return SettleFrames;
            Check(!_state.GameSettings.NavigatorCollapsed && Navigator.ShownWidth == outWidth, $"N slides it out (at {part} px on the way)");

            foreach (int w in ClickRail(4)) yield return w;
            Shot("nav-e-fleets");
            yield return 2;
            foreach (int w in ClickRail(0)) yield return w;

            // Fold Earth by its arrow, then open Jupiter; the fold button puts both back.
            int earth = Body("Earth"), jupiter = Body("Jupiter"), luna = Body("Luna");
            foreach (int w in Find("selector-body:" + earth)) yield return w;
            float arrows = io.DisplaySize.X - outWidth + 6f + 2f * 14f + 7f;
            foreach (int w in Click(arrows, at!.Value.Y)) yield return w;
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            Check(at == null, "Earth's arrow folds it");
            foreach (int w in Find("selector-body:" + jupiter)) yield return w;
            foreach (int w in Click(arrows, at!.Value.Y)) yield return w;
            io.AddMousePosEvent(io.DisplaySize.X - 200f, StatusStrip.Bottom + 200f);
            yield return SettleFrames;
            Shot("nav-f-folded");
            yield return 2;
            foreach (int w in Click(io.DisplaySize.X - outWidth + 10f + 252f - 12f, StatusStrip.Bottom + 4f + 21f)) yield return w;
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            Check(at != null, "the fold button puts the rows back");

            // Search, and clear it.
            foreach (int w in Click(io.DisplaySize.X - 200f, StatusStrip.Bottom + 4f + 54f)) yield return w;
            io.AddInputCharactersUTF8("ea");
            yield return SettleFrames;
            foreach (int w in Find("selector-body:" + Body("Mars"))) yield return w;
            Check(at == null, "a search leaves out what does not match");
            Shot("nav-g-search");
            yield return 2;
            io.AddInputCharactersUTF8("zzz");
            yield return SettleFrames;
            Shot("nav-h-search-nothing");
            yield return 2;
            foreach (int w in Click(io.DisplaySize.X - outWidth + 10f + 252f - 12f, StatusStrip.Bottom + 4f + 54f)) yield return w;
            foreach (int w in Find("selector-body:" + Body("Mars"))) yield return w;
            Check(at != null, "the cross clears the search");

            // Select a row: its card opens under the Navigator, slid out and in.
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            foreach (int w in Click(at!.Value.X, at!.Value.Y)) yield return w;
            yield return 40;
            Check(_state.LastClickedEntity?.Id == luna, "a click on a row selects it");
            Shot("nav-i-card");
            yield return 2;
            foreach (int w in ClickRail(5)) yield return w;
            Check(EntityCard.ScreenTop is { } cardTop && cardTop >= StatusStrip.Bottom + 4f + Navigator.RailHeight, "the card leaves the rail its room");
            Shot("nav-j-card-in");
            yield return 2;
            foreach (int w in ClickRail(5)) yield return w;

            // Selected elsewhere, a row under the list's foot scrolls into view.
            int eris = Body("Eris");
            Navigation.Focus(eris, activation.SystemId);
            yield return 60;
            Shot("nav-k-scrolled");
            yield return 2;
            foreach (int w in Find("selector-body:" + eris)) yield return w;
            Check(at is { } row && EntityCard.ScreenTop is { } erisCard && row.Y < erisCard && row.Y > StatusStrip.Bottom + 78f, "a selection made elsewhere is brought into view");
            foreach (int w in Click(at!.Value.X, at!.Value.Y, 1)) yield return w;
            Shot("nav-l-menu");
            yield return 2;
            // The first click elsewhere only closes the menu.
            foreach (int w in Click(io.DisplaySize.X - outWidth + 120f, StatusStrip.Bottom + 24f)) yield return w;

            // A designer and the log beside it.
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.Ship, null);
            yield return SettleFrames * 2;
            float narrow = DockLayout.RightEdge;
            Shot("nav-m-designer");
            yield return 2;
            foreach (int w in ClickRail(5)) yield return w;
            Check(DockLayout.RightEdge - narrow == outWidth - inWidth, $"slid in, a designer gets the room: {DockLayout.RightEdge - narrow} px more");
            Shot("nav-n-designer-in");
            yield return 2;
            DesignPanel.GetInstance().SetActive(false);
            GameLogWindow.GetInstance().SetActive(true);
            foreach (int w in ClickRail(5)) yield return w;
            Shot("nav-o-log");
            yield return 2;
            GameLogWindow.GetInstance().SetActive(false);

            // The tutorial's way to a row while it is slid in: the icon that brings the list up, then the row.
            foreach (int w in ClickRail(5)) yield return w;
            TutorialHighlight.SetTargets("nav-tutorial", $"selector-section:Celestial Bodies > selector-body:{earth}");
            yield return 6;
            bool lit = TutorialHighlight.TryGetLit("selector-section", out _, out var icon);
            Check(lit, "slid in, the tutorial outlines the icon that brings the list up");
            Shot("nav-p-tutorial");
            yield return 2;
            if (lit)
                foreach (int w in Click(icon.X, icon.Y)) yield return w;
            Check(TutorialHighlight.TryGetLit("selector-body", out _, out _), "after a click on it the row is outlined");
            TutorialHighlight.SetTargets(null, null);

            Navigator.GetInstance().SetActive(false);
            yield return 5;
            Check(Navigator.ShownWidth == 0f, "turned off in the settings it takes no room");
            Navigator.GetInstance().SetActive(true);
            Log(wrong == 0 ? "ALL OK" : $"{wrong} WRONG");
        }
    }
}
