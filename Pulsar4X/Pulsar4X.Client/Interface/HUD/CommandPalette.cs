using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Ctrl+K: type part of a name, pick with the arrows and Enter (or a click). Finds the functions, the map tools and windows,
    /// every known system, and every body, colony and ship in them.
    /// </summary>
    public class CommandPalette : UniquePulsarGuiWindow<CommandPalette>
    {
        sealed record Entry(string Label, string Kind, Action Go);

        const int MaxShown = 30;

        string _query = "";
        int _index;
        bool _focus;
        int _openedFrame;

        private CommandPalette()
        {
            _flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize;
        }

        internal static CommandPalette GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<CommandPalette>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new CommandPalette());
        }

        internal void Open()
        {
            _query = "";
            _index = 0;
            _focus = true;
            _openedFrame = ImGui.GetFrameCount();
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            var work = ImGui.GetMainViewport();
            float width = Math.Min(640f, work.WorkSize.X * 0.6f);
            ImGui.SetNextWindowPos(new Vector2(work.WorkPos.X + (work.WorkSize.X - width) * 0.5f, Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + 40f));
            ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, work.WorkSize.Y * 0.6f));
            if (_focus)
                ImGui.SetNextWindowFocus();
            using (var w = Window.Scope("###command-palette", _flags))
            {
                if (!w.Visible) return;

                if (_focus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _focus = false;
                }
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##palette-query", "Go to a function, window, system, planet, colony or ship", ref _query, 96))
                    _index = 0;

                var results = Results(galaxy, _query.Trim());
                if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) _index = Math.Min(_index + 1, Math.Max(0, results.Count - 1));
                if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) _index = Math.Max(_index - 1, 0);
                bool enter = ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter);
                // Esc, or a click elsewhere once it has had a frame to take focus, closes it.
                bool lostFocus = ImGui.GetFrameCount() > _openedFrame + 2 && !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (ImGui.IsKeyPressed(ImGuiKey.Escape) || lostFocus)
                {
                    SetActive(false);
                    return;
                }

                for (int i = 0; i < results.Count; i++)
                {
                    var entry = results[i];
                    bool picked = ImGui.Selectable($"{entry.Label}##palette-{i}", i == _index);
                    if (i == _index)
                        ImGui.SetItemDefaultFocus();
                    ImGui.SameLine(width - 140f);
                    PlainText.Disabled(entry.Kind);
                    if (picked || (enter && i == _index))
                    {
                        SetActive(false);
                        entry.Go();
                        return;
                    }
                }
                if (results.Count == 0 && _query.Trim().Length > 0)
                    ImGui.TextDisabled("Nothing matches.");
            }
        }

        private static List<Entry> Results(IClientGalaxy galaxy, string query)
        {
            var all = new List<Entry>();
            int key = 0;
            foreach (var (function, label, _) in FunctionBar.Functions())
                all.Add(new Entry(label, "Function, key " + FunctionBar.Keys[key++], () => FunctionBar.GetInstance().Activate(function)));

            all.Add(new Entry("Game log", "Window, key ` or F3", () => GameLogWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Navigator: slide in or out", "Window, key N", Navigator.ToggleSlide));
            all.Add(new Entry("Officer Comms", "Window", () => OfficerCommsWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Game menu: save, load, settings, quit", "Window", () => MainMenuItems.GetInstance().SetActive(true)));
            all.Add(new Entry("System Viewer", "Map tool", () => SystemWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Galaxy Browser", "Map tool", () => GalaxyWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Factions", "Map tool", () => FactionStanceWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Raise an army", "Ground Forces", () => GroundForcesWindow.GetInstance().Open(GroundForcesWindow.View.Raise)));
            all.Add(new Entry("Ground groups and formations", "Ground Forces", () => GroundForcesWindow.GetInstance().Open(GroundForcesWindow.View.Formations)));
            all.Add(new Entry("Ground unit designer", "Design", () => DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, null)));
            all.Add(new Entry("Ground parts designer", "Design", () => DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundKit, null)));
            all.Add(new Entry("Ground group designer", "Design", () => DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundGroup, null)));
            all.Add(new Entry("Ground battle playback", "Window", () => GroundBattleWindow.GetInstance().SetActive(true)));
            all.Add(new Entry("Measure distance", "Map tool", () => DistanceRuler.GetInstance().SetActive(true)));
            foreach (var tool in _uiState.DevTools)
                if (tool.Placement == DevToolPlacement.Toolbar)
                    all.Add(new Entry(tool.Label, "Designer", () => { if (!tool.IsActive()) tool.Toggle(); }));

            if (query.Length > 0)
            {
                foreach (var ship in galaxy.ComponentDesigns?.ShipDesigns ?? Array.Empty<ShipDesignSummary>())
                {
                    string id = ship.Id;
                    all.Add(new Entry(ship.Name, "Ship design", () => DesignPanel.GetInstance().OpenDesigner("ship-design", id)));
                }
                foreach (var missile in galaxy.ComponentDesigns?.MissileDesigns ?? Array.Empty<MissileDesignSummary>())
                {
                    string id = missile.Id;
                    all.Add(new Entry(missile.Name, "Missile design", () => DesignPanel.GetInstance().OpenDesigner("missile-design", id)));
                }

                foreach (var summary in galaxy.KnownSystems)
                {
                    string systemId = summary.SystemId;
                    all.Add(new Entry(summary.Name, "System", () => _uiState.SetActiveSystem(systemId)));
                    var system = galaxy.GetSystem(systemId);
                    if (system == null) continue;
                    foreach (var e in system.Entities)
                    {
                        if (e.Kind == BodyKind.Unknown) continue;
                        string name = e.GetView<NameView>()?.Name ?? "";
                        if (name.Length == 0 || !name.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                        var entity = e;
                        string kind = e.Kind switch
                        {
                            BodyKind.Colony => e.Relation == OwnerRelation.Owned ? "Your colony" : "Colony",
                            BodyKind.Ship => e.Relation == OwnerRelation.Owned ? "Your ship" : "Ship",
                            BodyKind.DwarfPlanet => "Dwarf planet",
                            _ => e.Kind.ToString(),
                        };
                        all.Add(new Entry($"{name}  ({summary.Name})", kind, () => Navigation.Select(entity, systemId)));
                    }
                }
            }

            if (query.Length == 0)
                return all.Take(MaxShown).ToList();

            // Names that start with the query first, then words that start with it, then the rest that contain it.
            return all
                .Select(e => (Entry: e, Rank: Rank(e.Label, query)))
                .Where(x => x.Rank >= 0)
                .OrderBy(x => x.Rank)
                .ThenBy(x => x.Entry.Label.Length)
                .Take(MaxShown)
                .Select(x => x.Entry)
                .ToList();
        }

        private static int Rank(string label, string query)
        {
            if (label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 0;
            if (label.Contains(" " + query, StringComparison.CurrentCultureIgnoreCase)) return 1;
            if (label.Contains(query, StringComparison.CurrentCultureIgnoreCase)) return 2;
            return -1;
        }
    }
}
