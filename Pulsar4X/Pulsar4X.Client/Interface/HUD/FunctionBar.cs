using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The bar down the left edge: one button per game function. Each opens the window that holds that function today,
    /// on the selected colony or ship when there is one. Clicking the lit button again closes it.
    /// </summary>
    public class FunctionBar : UniquePulsarGuiWindow<FunctionBar>
    {
        internal enum Function { Production, Mining, Stock, Market, People, Power, Defence, Fleets, Research, Design, Finance }

        static readonly (Function Function, string Label, string Tip, string? TutorialId)[] _buttons =
        {
            (Function.Production, "Production", "Every production line, job and construction queue, with the job form beside them", null),
            (Function.Mining, "Mining & Survey", "Every body you mine or know deposits on, and how far each is surveyed", null),
            (Function.Stock, "Stock & Logistics", "What every colony and ship holds, with stock rules, installing and transfers", null),
            (Function.Market, "Market", "Every market office you can see: listings, prices, chart, intel, buy and ship", null),
            (Function.People, "People", "Posts and who holds them, the roster, workforce and welfare, crew and training", null),
            (Function.Power, "Power", "Generation against demand for every colony and ship, short ones first", null),
            (Function.Defence, "Defence", "Every fire control: its target, whether it is firing, its weapons", null),
            (Function.Fleets, "Fleets & Orders", "Fleets, ships and their orders; opens on the selected ship", "toolbar:fleet"),
            (Function.Research, "Research", "Labs, scientists and the tech queue", null),
            (Function.Design, "Design", "Ship, component and missile designers", null),
            (Function.Finance, "Finance", "Balance, transactions and assets valuation", null),
        };

        const float ButtonWidth = 118f;

        Function? _active;

        // The docked windows that were open last frame; one that has just opened pushes the others out of the panel.
        readonly HashSet<string> _openLastFrame = new();

        private FunctionBar()
        {
            _flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.AlwaysAutoResize;
        }

        internal static FunctionBar GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<FunctionBar>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new FunctionBar());
        }

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded)
            {
                DockLayout.BarRight = 0;
                return;
            }

            KeepOneInPanel();

            var work = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(new Vector2(work.WorkPos.X, Math.Max(work.WorkPos.Y, StatusStrip.Bottom)));
            using (var w = Window.Scope("###function-bar", _flags))
            {
                if (!w.Visible) return;

                var style = ImGui.GetStyle();
                foreach (var (function, label, tip, tutorialId) in _buttons)
                {
                    bool lit = _active == function && IsOpen(function);
                    if (lit)
                        ImGui.PushStyleColor(ImGuiCol.Button, style.Colors[(int)ImGuiCol.ButtonActive]);
                    bool clicked = ImGui.Button($"{label}##fn", new Vector2(ButtonWidth, 0));
                    if (lit)
                        ImGui.PopStyleColor();
                    if (tutorialId != null)
                        TutorialHighlight.Item(tutorialId);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(lit ? tip + "\nClick again to close." : tip + "\nShift-click to open it wide, over the map.");

                    if (clicked)
                    {
                        if (ImGui.GetIO().KeyShift)
                            DockLayout.Wide = true;
                        if (lit && !ImGui.GetIO().KeyShift)
                        {
                            Close(function);
                            _active = null;
                        }
                        else if (function == Function.Design)
                        {
                            ImGui.OpenPopup("##fn-design");
                        }
                        else
                        {
                            Open(function);
                            _active = function;
                        }
                    }

                    if (function == Function.Design)
                        DisplayDesignMenu();
                }

                ImGui.Spacing();
                bool wide = DockLayout.Wide;
                if (wide)
                    ImGui.PushStyleColor(ImGuiCol.Button, style.Colors[(int)ImGuiCol.ButtonActive]);
                if (ImGui.Button(wide ? "Narrow##fn-wide" : "Wide##fn-wide", new Vector2(ButtonWidth, 0)))
                    DockLayout.Wide = !wide;
                if (wide)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(wide
                        ? "Back to the panel beside the map (Esc)"
                        : "Stretch the open panel over the map, for long tables");

                DockLayout.BarRight = ImGui.GetWindowPos().X + ImGui.GetWindowWidth();
            }
        }

        private static (string Key, Func<bool> IsOpen, Action Close)[] DockedWindows()
        {
            var list = new List<(string, Func<bool>, Action)>
            {
                ("production", () => ProductionPanel.GetInstance().GetActive(), () => ProductionPanel.GetInstance().SetActive(false)),
                ("mining", () => MiningPanel.GetInstance().GetActive(), () => MiningPanel.GetInstance().SetActive(false)),
                ("power", () => PowerPanel.GetInstance().GetActive(), () => PowerPanel.GetInstance().SetActive(false)),
                ("defence", () => DefencePanel.GetInstance().GetActive(), () => DefencePanel.GetInstance().SetActive(false)),
                ("stock", () => StockPanel.GetInstance().GetActive(), () => StockPanel.GetInstance().SetActive(false)),
                ("market", () => MarketPanel.GetInstance().GetActive(), () => MarketPanel.GetInstance().SetActive(false)),
                ("colony", () => ColonyManagementWindow.GetInstance().GetActive(), () => ColonyManagementWindow.GetInstance().SetActive(false)),
                ("people-panel", () => PeoplePanel.GetInstance().GetActive(), () => PeoplePanel.GetInstance().SetActive(false)),
                ("people", () => CommanderWindow.GetInstance().GetActive(), () => CommanderWindow.GetInstance().SetActive(false)),
                ("fleets", () => FleetWindow.GetInstance().GetActive(), () => FleetWindow.GetInstance().SetActive(false)),
                ("research", () => ResearchWindow.GetInstance().GetActive(), () => ResearchWindow.GetInstance().SetActive(false)),
                ("finance", () => LedgerWindow.GetInstance().GetActive(), () => LedgerWindow.GetInstance().SetActive(false)),
            };
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Placement == DevToolPlacement.Toolbar)
                    list.Add(("design:" + tool.Key, tool.IsActive, () => { if (tool.IsActive()) tool.Toggle(); }));
            }
            return list.ToArray();
        }

        /// <summary>The function panel holds one window: the one opened last closes the others.</summary>
        private void KeepOneInPanel()
        {
            var windows = DockedWindows();
            string? newcomer = null;
            foreach (var (key, isOpen, _) in windows)
            {
                if (isOpen() && !_openLastFrame.Contains(key))
                    newcomer = key;
            }
            if (newcomer != null)
            {
                foreach (var (key, isOpen, close) in windows)
                {
                    if (key != newcomer && isOpen())
                        close();
                }
            }

            _openLastFrame.Clear();
            foreach (var (key, isOpen, _) in windows)
            {
                if (isOpen())
                    _openLastFrame.Add(key);
            }
            if (_openLastFrame.Count == 0)
                DockLayout.Wide = false;
        }

        /// <summary>Open a function as its button would (Design opens the ship designer), and light its button.</summary>
        internal void Activate(Function function)
        {
            if (function == Function.Design)
            {
                foreach (var tool in _uiState.DevTools)
                {
                    if (tool.Placement == DevToolPlacement.Toolbar && tool.Key == "ship-design" && !tool.IsActive())
                        tool.Toggle();
                }
            }
            else
            {
                Open(function);
            }
            _active = function;
        }

        /// <summary>The functions in bar order with their labels, for the command palette.</summary>
        internal static IEnumerable<(Function Function, string Label, string Tip)> Functions()
        {
            foreach (var (function, label, tip, _) in _buttons)
                yield return (function, label, tip);
        }

        private void DisplayDesignMenu()
        {
            if (!ImGui.BeginPopup("##fn-design")) return;
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Placement != DevToolPlacement.Toolbar) continue;
                if (ImGui.MenuItem(tool.Label, null, tool.IsActive()))
                {
                    tool.Toggle();
                    _active = Function.Design;
                }
            }
            ImGui.EndPopup();
        }

        private static void Open(Function function)
        {
            switch (function)
            {
                case Function.Production:
                    var colony = Navigation.SelectedColony();
                    ProductionPanel.GetInstance().Open(colony?.ColonyId, colony?.SystemId);
                    break;
                case Function.Mining: MiningPanel.GetInstance().Open(_uiState.LastClickedEntity?.Id); break;
                case Function.Stock: StockPanel.GetInstance().Open(Navigation.SelectedColony()?.ColonyId ?? Navigation.SelectedOwnShip()); break;
                case Function.Market: MarketPanel.GetInstance().Open(Navigation.SelectedColony()?.ColonyId); break;
                case Function.Power: PowerPanel.GetInstance().Open(Navigation.SelectedColony()?.ColonyId ?? Navigation.SelectedOwnShip()); break;
                case Function.People: PeoplePanel.GetInstance().Open(); break;
                case Function.Defence: DefencePanel.GetInstance().Open(Navigation.SelectedOwnShip() ?? Navigation.SelectedColony()?.ColonyId); break;
                case Function.Fleets:
                    if (Navigation.SelectedOwnShip() is { } ship)
                        FleetWindow.GetInstance().ShowOrders(ship);
                    else
                        FleetWindow.GetInstance().SetActive(true);
                    break;
                case Function.Research: ResearchWindow.GetInstance().SetActive(true); break;
                case Function.Finance: LedgerWindow.GetInstance().SetActive(true); break;
            }
        }



        private static bool IsOpen(Function function) => function switch
        {
            Function.Production => ProductionPanel.GetInstance().GetActive(),
            Function.Stock => StockPanel.GetInstance().GetActive(),
            Function.Market => MarketPanel.GetInstance().GetActive(),
            Function.Mining => MiningPanel.GetInstance().GetActive(),
            Function.Power => PowerPanel.GetInstance().GetActive(),
            Function.Defence => DefencePanel.GetInstance().GetActive(),
            Function.People => PeoplePanel.GetInstance().GetActive(),
            Function.Fleets => FleetWindow.GetInstance().GetActive(),
            Function.Research => ResearchWindow.GetInstance().GetActive(),
            Function.Finance => LedgerWindow.GetInstance().GetActive(),
            Function.Design => DesignerOpen(),
            _ => false,
        };

        private static bool DesignerOpen()
        {
            foreach (var tool in _uiState.DevTools)
                if (tool.Placement == DevToolPlacement.Toolbar && tool.IsActive())
                    return true;
            return false;
        }

        private static void Close(Function function)
        {
            switch (function)
            {
                case Function.Production: ProductionPanel.GetInstance().SetActive(false); break;
                case Function.Stock: StockPanel.GetInstance().SetActive(false); break;
                case Function.Market: MarketPanel.GetInstance().SetActive(false); break;
                case Function.Mining: MiningPanel.GetInstance().SetActive(false); break;
                case Function.Power: PowerPanel.GetInstance().SetActive(false); break;
                case Function.Defence: DefencePanel.GetInstance().SetActive(false); break;
                case Function.People: PeoplePanel.GetInstance().SetActive(false); break;
                case Function.Fleets: FleetWindow.GetInstance().SetActive(false); break;
                case Function.Research: ResearchWindow.GetInstance().SetActive(false); break;
                case Function.Finance: LedgerWindow.GetInstance().SetActive(false); break;
                case Function.Design:
                    foreach (var tool in _uiState.DevTools)
                        if (tool.Placement == DevToolPlacement.Toolbar && tool.IsActive())
                            tool.Toggle();
                    break;
            }
        }
    }
}
