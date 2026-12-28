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
        internal enum Function { Production, Mining, Stock, Power, People, Market, Finance, Launch, Fleets, Defence, Ground, Research, Design }

        /// <summary>What a button is about. The bar draws a line between one group and the next.</summary>
        internal enum Group { Colonies, Money, Forces, Knowledge }

        static readonly (Group Group, Function Function, Kit.Glyph Glyph, string Label, string Tip, string? TutorialId)[] _buttons =
        {
            (Group.Colonies, Function.Production, Kit.Glyph.Factory, "Production", "Every production line, job and construction queue, with the job form beside them", null),
            (Group.Colonies, Function.Mining, Kit.Glyph.Pick, "Mining & Survey", "Every body you mine or know deposits on, and how far each is surveyed", null),
            (Group.Colonies, Function.Stock, Kit.Glyph.Box, "Stock & Logistics", "What every colony and ship holds, with stock rules, installing and transfers", null),
            (Group.Colonies, Function.Power, Kit.Glyph.Bolt, "Power", "Generation against demand for every colony and ship, short ones first", null),
            (Group.Colonies, Function.People, Kit.Glyph.Person, "People", "Posts and who holds them, the roster, workforce and welfare, crew and training", null),

            (Group.Money, Function.Market, Kit.Glyph.Chart, "Market", "Every market office you can see: listings, prices, chart, intel, buy and ship", null),
            (Group.Money, Function.Finance, Kit.Glyph.Coins, "Finance", "Balance, transactions and assets valuation", null),

            (Group.Forces, Function.Launch, Kit.Glyph.Launch, LaunchPanel.Title, "Launch pads and what is on them, finished hulls waiting to leave the yards, and the Spaceport's launch fuel", null),
            (Group.Forces, Function.Fleets, Kit.Glyph.Rocket, "Fleets & Orders", "Fleets, ships and their orders; opens on the selected ship", "toolbar:fleet"),
            (Group.Forces, Function.Defence, Kit.Glyph.Shield, "Defence", "Every fire control: its target, whether it is firing, its weapons", null),
            (Group.Forces, Function.Ground, Kit.Glyph.Army, GroundForcesWindow.Title, "Armies and ground battles, raising an army, and its groups and formations", null),

            (Group.Knowledge, Function.Research, Kit.Glyph.Flask, "Research", "Labs, scientists and the tech queue", null),
            (Group.Knowledge, Function.Design, Kit.Glyph.Ruler, "Design", "Every design of ships, their kit, facilities, ground units and their kit; a tile opens its designer", null),
        };

        // Row geometry. Slid in, a row is just its icon column; slid out it also holds the label and the key.
        const float RowHeight = 34f;
        const float IconColumn = 40f;
        const float IconPx = 17f;
        const float SlideSeconds = 0.14f;
        float _expandedWidth;

        /// <summary>How far the bar is slid out: 0 icons only, 1 icons and labels. Eased toward the setting each frame.</summary>
        float _slide = -1f;

        /// <summary>The key for each function, in bar order: 1 to 9, 0, -, = then [ (<see cref="Pulsar4X.Input.SystemMapHotKeys"/>).</summary>
        internal static readonly string[] Keys = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "[" };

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
            if (_uiState.WindowManager.TryGetUniqueWindow<FunctionBar>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new FunctionBar());
        }

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded)
            {
                DockLayout.BarRight = 0;
                return;
            }

            KeepOneInPanel();

            bool collapsed = _uiState.GameSettings.FunctionBarCollapsed;
            float target = collapsed ? 0f : 1f;
            if (_slide < 0f)
                _slide = target;
            float step = ImGui.GetIO().DeltaTime / SlideSeconds;
            _slide = _slide < target ? MathF.Min(target, _slide + step) : MathF.Max(target, _slide - step);
            float ease = _slide * _slide * (3f - 2f * _slide);
            if (_expandedWidth <= 0f)
                _expandedWidth = ExpandedWidth();
            float rowWidth = IconColumn + (_expandedWidth - IconColumn) * ease;

            var work = ImGui.GetMainViewport();
            // A card like the docked windows: the same gap from the screen's edge and the strip, so its top lines up with theirs.
            ImGui.SetNextWindowPos(new Vector2(work.WorkPos.X + DockLayout.Gap, Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + DockLayout.Gap));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 8));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 2));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            using (var w = Window.Scope("###function-bar", _flags | ImGuiWindowFlags.NoBackground))
            {
                ImGui.PopStyleVar(3);
                if (!w.Visible) return;

                // The panel, rounded all round like the windows.
                var dl = ImGui.GetWindowDrawList();
                var min = ImGui.GetWindowPos();
                var max = min + ImGui.GetWindowSize();
                dl.AddRectFilled(min, max, Kit.U32(Kit.Alpha(Kit.Surface, 0.97f)), Kit.WindowRounding);
                dl.AddRect(min, max, Kit.U32(Kit.Line), Kit.WindowRounding, ImDrawFlags.None, 1f);

                for (int index = 0; index < _buttons.Length; index++)
                {
                    var (group, function, glyph, label, tip, tutorialId) = _buttons[index];
                    if (index > 0 && group != _buttons[index - 1].Group)
                        Divider(rowWidth);
                    // Lit by what is open, not by what this bar opened: the status strip, its alerts and other windows open
                    // these too. The panel holds one window at a time (KeepOneInPanel), so at most one row lights.
                    bool lit = IsOpen(function);
                    bool clicked = Row($"##fn-{function}", glyph, label, Keys[index], lit, rowWidth, ease);
                    if (tutorialId != null)
                        TutorialHighlight.Item(tutorialId);
                    TutorialHighlight.Item("function:" + function);
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip((ease < 0.5f ? label + "\n" : "")
                            + (lit ? tip + "\nClick again to close." : tip + "\nShift-click to open it wide, over the map.")
                            + $"\nKey: {Keys[index]} (Shift+{Keys[index]} wide)");

                    if (clicked)
                        Press(function, ImGui.GetIO().KeyShift);
                }

                Divider(rowWidth);

                bool wide = DockLayout.Wide;
                if (Row("##fn-wide", Kit.Glyph.Expand, wide ? "Narrow panel" : "Wide panel", null, wide, rowWidth, ease))
                    DockLayout.Wide = !wide;
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(wide
                        ? "Back to the panel beside the map (Esc)"
                        : "Stretch the open panel over the map, for long tables");

                if (Row("##fn-slide", collapsed ? Kit.Glyph.ChevronRight : Kit.Glyph.ChevronLeft, "Collapse", null, false, rowWidth, ease))
                    _uiState.GameSettings.FunctionBarCollapsed = !collapsed;
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(collapsed ? "Slide the bar out, with its labels" : "Slide the bar in to its icons");

                DockLayout.BarRight = ImGui.GetWindowPos().X + ImGui.GetWindowWidth();
            }
        }

        /// <summary>
        /// One row of the bar: its icon, and as the bar slides out its label and key. Lit, it is tinted with an accent edge.
        /// Returns true when clicked.
        /// </summary>
        private bool Row(string id, Kit.Glyph glyph, string label, string? key, bool lit, float width, float ease)
        {
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(width, RowHeight);
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hover = ImGui.IsItemHovered();
            bool held = ImGui.IsItemActive();

            var dl = ImGui.GetWindowDrawList();
            if (lit)
            {
                dl.AddRectFilled(p, p + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.24f : 0.16f)), 8f);
                dl.AddRectFilled(p + new Vector2(0, 8), p + new Vector2(3, RowHeight - 8), Kit.U32(Kit.Accent), 1.5f);
            }
            else if (hover)
                dl.AddRectFilled(p, p + size, Kit.U32(held ? Kit.Line : Kit.SurfaceHover), 8f);

            var ink = lit ? Kit.Accent : hover ? Kit.Text : Kit.Muted;
            Kit.DrawGlyph(dl, glyph, p + new Vector2(IconColumn * 0.5f, RowHeight * 0.5f), IconPx, Kit.U32(ink));

            if (ease > 0.02f)
            {
                // Clipped to the row, so the label slides out from under the icon column rather than spilling over the map.
                dl.PushClipRect(p, p + size, true);
                var text = lit || hover ? Kit.Text : Vector4.Lerp(Kit.Muted, Kit.Text, 0.45f);
                var textSize = Kit.Measure(label, Kit.BodyPx);
                dl.AddText(Styles.MediumFont, Kit.BodyPx, new Vector2(p.X + IconColumn, p.Y + (RowHeight - textSize.Y) * 0.5f),
                    Kit.U32(Kit.Alpha(text, ease)), label);
                if (key != null)
                {
                    var keySize = Kit.Measure(key, Kit.SmallPx);
                    // At its slid-out place, so while sliding it passes under the clip rather than over the label.
                    var boxMax = new Vector2(p.X + _expandedWidth - 8, p.Y + RowHeight * 0.5f + 9);
                    var boxMin = new Vector2(boxMax.X - MathF.Max(18, keySize.X + 10), boxMax.Y - 18);
                    dl.AddRect(boxMin, boxMax, Kit.U32(Kit.Alpha(Kit.Line, ease)), 4f, ImDrawFlags.None, 1f);
                    dl.AddText(Styles.MediumFont, Kit.SmallPx, (boxMin + boxMax - keySize) * 0.5f, Kit.U32(Kit.Alpha(Kit.Faint, ease)), key);
                }
                dl.PopClipRect();
            }
            return clicked;
        }

        /// <summary>A hairline between two groups of functions, and between the functions and the bar's own controls.</summary>
        private static void Divider(float width)
        {
            ImGui.Dummy(new Vector2(width, 6));
            var p = ImGui.GetCursorScreenPos() - new Vector2(0, 5);
            ImGui.GetWindowDrawList().AddLine(p + new Vector2(8, 0), p + new Vector2(width - 8, 0), Kit.U32(Kit.Line), 1f);
            ImGui.Dummy(new Vector2(width, 2));
        }

        /// <summary>Slid out, the bar is as wide as its longest label with the icon column and a key box.</summary>
        private static float ExpandedWidth()
        {
            float widest = Kit.Measure("Narrow panel", Kit.BodyPx).X;
            foreach (var button in _buttons)
                widest = MathF.Max(widest, Kit.Measure(button.Label, Kit.BodyPx).X);
            return MathF.Ceiling(IconColumn + widest + 14 + 18 + 10);
        }

        private static (string Key, Func<bool> IsOpen, Action Close)[] DockedWindows()
        {
            var list = new List<(string, Func<bool>, Action)>
            {
                ("production", () => ProductionPanel.GetInstance().GetActive(), () => ProductionPanel.GetInstance().SetActive(false)),
                ("launch", () => LaunchPanel.GetInstance().GetActive(), () => LaunchPanel.GetInstance().SetActive(false)),
                ("mining", () => MiningPanel.GetInstance().GetActive(), () => MiningPanel.GetInstance().SetActive(false)),
                ("power", () => PowerPanel.GetInstance().GetActive(), () => PowerPanel.GetInstance().SetActive(false)),
                ("defence", () => DefencePanel.GetInstance().GetActive(), () => DefencePanel.GetInstance().SetActive(false)),
                ("stock", () => StockPanel.GetInstance().GetActive(), () => StockPanel.GetInstance().SetActive(false)),
                ("market", () => MarketPanel.GetInstance().GetActive(), () => MarketPanel.GetInstance().SetActive(false)),
                ("people-panel", () => PeoplePanel.GetInstance().GetActive(), () => PeoplePanel.GetInstance().SetActive(false)),
                ("fleets", () => FleetWindow.GetInstance().GetActive(), () => FleetWindow.GetInstance().SetActive(false)),
                ("research", () => ResearchWindow.GetInstance().GetActive(), () => ResearchWindow.GetInstance().SetActive(false)),
                ("design", () => DesignPanel.GetInstance().GetActive(), () => DesignPanel.GetInstance().SetActive(false)),
                ("finance", () => LedgerWindow.GetInstance().GetActive(), () => LedgerWindow.GetInstance().SetActive(false)),
                ("ground", () => GroundForcesWindow.GetInstance().GetActive(), () => GroundForcesWindow.GetInstance().SetActive(false)),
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

        /// <summary>A click on a function's button, or its key: opens it (wide when asked), or closes it when it is already open.</summary>
        internal void Press(Function function, bool wide)
        {
            if (wide)
                DockLayout.Wide = true;
            if (IsOpen(function) && !wide)
                Close(function);
            else
                Open(function);
        }

        /// <summary>Open a function as its button would (its button lights because its window is open).</summary>
        internal void Activate(Function function) => Open(function);

        /// <summary>The functions in bar order with their labels, for the command palette.</summary>
        internal static IEnumerable<(Function Function, string Label, string Tip)> Functions()
        {
            foreach (var (_, function, _, label, tip, _) in _buttons)
                yield return (function, label, tip);
        }

        /// <summary>The group of each button, in bar order.</summary>
        internal static IEnumerable<Group> Groups()
        {
            foreach (var button in _buttons)
                yield return button.Group;
        }

        private static void Open(Function function)
        {
            switch (function)
            {
                case Function.Production:
                    var colony = Navigation.SelectedColony();
                    ProductionPanel.GetInstance().Open(colony?.ColonyId, colony?.SystemId);
                    break;
                case Function.Launch: LaunchPanel.GetInstance().Open(Navigation.SelectedColony()?.ColonyId); break;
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
                case Function.Design: DesignPanel.GetInstance().SetActive(true); break;
                case Function.Finance: LedgerWindow.GetInstance().SetActive(true); break;
                case Function.Ground: GroundForcesWindow.GetInstance().SetActive(true); break;
            }
        }



        private static bool IsOpen(Function function) => function switch
        {
            Function.Production => ProductionPanel.GetInstance().GetActive(),
            Function.Launch => LaunchPanel.GetInstance().GetActive(),
            Function.Stock => StockPanel.GetInstance().GetActive(),
            Function.Market => MarketPanel.GetInstance().GetActive(),
            Function.Mining => MiningPanel.GetInstance().GetActive(),
            Function.Power => PowerPanel.GetInstance().GetActive(),
            Function.Defence => DefencePanel.GetInstance().GetActive(),
            Function.People => PeoplePanel.GetInstance().GetActive(),
            Function.Fleets => FleetWindow.GetInstance().GetActive(),
            Function.Research => ResearchWindow.GetInstance().GetActive(),
            Function.Finance => LedgerWindow.GetInstance().GetActive(),
            Function.Ground => GroundForcesWindow.GetInstance().GetActive(),
            Function.Design => DesignPanel.GetInstance().GetActive() || DesignerOpen(),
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
                case Function.Launch: LaunchPanel.GetInstance().SetActive(false); break;
                case Function.Stock: StockPanel.GetInstance().SetActive(false); break;
                case Function.Market: MarketPanel.GetInstance().SetActive(false); break;
                case Function.Mining: MiningPanel.GetInstance().SetActive(false); break;
                case Function.Power: PowerPanel.GetInstance().SetActive(false); break;
                case Function.Defence: DefencePanel.GetInstance().SetActive(false); break;
                case Function.People: PeoplePanel.GetInstance().SetActive(false); break;
                case Function.Fleets: FleetWindow.GetInstance().SetActive(false); break;
                case Function.Research: ResearchWindow.GetInstance().SetActive(false); break;
                case Function.Finance: LedgerWindow.GetInstance().SetActive(false); break;
                case Function.Ground: GroundForcesWindow.GetInstance().SetActive(false); break;
                case Function.Design:
                    DesignPanel.GetInstance().SetActive(false);
                    foreach (var tool in _uiState.DevTools)
                        if (tool.Placement == DevToolPlacement.Toolbar && tool.IsActive())
                            tool.Toggle();
                    break;
            }
        }
    }
}
