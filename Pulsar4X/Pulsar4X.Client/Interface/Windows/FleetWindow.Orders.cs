using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Orders tab (docs/design/ui-fleet-window.md): the queue, always in view, and the work pane, which is either the list of
    /// every order (<see cref="OrderCatalogue"/>) or the editor of the one picked. The editors themselves are in FleetWindow.cs.
    /// </summary>
    public partial class FleetWindow
    {
        string _orderSearch = "";
        // "Fly by hand" is folded for a ship with a captain, who does the flying.
        bool _byHandOpen;
        // The target field whose tree is open although a target is chosen (the player pressed Change).
        string _openPicker = "";

        private void OrdersTab(IClientGalaxy galaxy)
        {
            ordersLayout.Follow(orderShip?.Id ?? selectedFleet?.Id);
            float gap = ImGui.GetStyle().ItemSpacing.X;
            var size = ImGui.GetContentRegionAvail();
            var panes = ordersLayout.Panes(size.X, size.Y, gap);

            // Stacked, the queue is as tall as its rows, up to its limit; beside the work pane it has the full height.
            var queueFlags = ImGuiChildFlags.AlwaysUseWindowPadding;
            if (!panes.SideBySide)
            {
                queueFlags |= ImGuiChildFlags.AutoResizeY;
                ImGui.SetNextWindowSizeConstraints(new Vector2(panes.QueueWidth, 0), new Vector2(panes.QueueWidth, panes.QueueMaxHeight));
            }
            if (ImGui.BeginChild("Orders-Queue", new Vector2(panes.QueueWidth, panes.SideBySide ? size.Y : 0), queueFlags))
                OrderQueue();
            ImGui.EndChild();
            OrdersUiHits.Item("queue");
            if (panes.SideBySide)
                ImGui.SameLine(0, gap);

            if (ImGui.BeginChild("Orders-Work", new Vector2(0, 0), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                OrderWork(galaxy);
            ImGui.EndChild();
        }

        // ---- For the dev autotest ---------------------------------------------------------------------------------------

        internal void AutotestOrdersTab() => _selectOrdersTab = true;

        internal void AutotestOpenMove() => OpenEditor(IssueOrderType.MoveTo, plot: true);

        internal void AutotestSearch(string text) => _orderSearch = text;

        /// <summary>The list's orders that open an editor and can be given now.</summary>
        internal List<string> AutotestOrders()
            => OrderCatalogue.For(Facts(_uiState.GameClient!.Galaxy)).Where(c => c.Refusal == null && c.Tool == OrderTool.None).Select(c => c.Id).ToList();

        /// <summary>The order whose editor is open, or null at the list.</summary>
        internal string? AutotestOpenOrder => ordersLayout.Editing
            ? OrderCatalogue.Find(OrderCatalogue.For(Facts(_uiState.GameClient!.Galaxy)), selectedIssueOrderType, ManualPlot, geoPlotList)?.Id : null;

        // ---- The queue -------------------------------------------------------------------------------------------------

        /// <summary>What the unit is doing and what comes next: its goal, then its orders in turn.</summary>
        private void OrderQueue()
        {
            if (selectedFleet == null && orderShip == null)
                return;
            int holderId = orderShip?.Id ?? selectedFleet!.Id;
            IReadOnlyList<OrderSnapshot> orders = orderShip != null ? orderShip.Orders : selectedFleet?.Orders ?? Array.Empty<OrderSnapshot>();
            GoalSnapshot? goal = orderShip != null ? orderShip.Goal : selectedFleet?.Goal;
            bool goals = orderShip == null || ShipHasCaptain(orderShip);

            Kit.Label(orders.Count == 0 ? "Queue" : $"Queue · {orders.Count}", Kit.Text, Kit.BodyPx + 1);
            if (orders.Count == 0 && !(goals && HasGoal(goal)))
            {
                ImGui.SameLine(0, 8);
                Kit.Small("empty", Kit.Faint);
            }
            if (orderShip is { Automated: false } ship && goals)
            {
                bool initiative = ship.CaptainsInitiative;
                const string label = "Captain's initiative";
                Kit.RightAlign(44 + Kit.Measure(label, Kit.BodyPx).X);
                if (Kit.Toggle("initiative-" + ship.Id, label, ref initiative))
                    SubmitFleetCommand(new SetCaptainsInitiativeCommand(ship.Id, initiative));
                Kit.Tip("When idle, the captain picks the ship's next job: haul, trade, passengers, survey nearby or refuel.\nAny order you give replaces it.");
            }

            if (goals && HasGoal(goal))
                GoalRow(goal!, holderId);
            if (orders.Count == 0)
                return;

            // Fixed columns for the two buttons, so a narrow queue cuts the text and never the buttons.
            if (!ImGui.BeginTable("SubjectOrders", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
                return;
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 20);
            ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Pause", ImGuiTableColumnFlags.WidthFixed, 24);
            ImGui.TableSetupColumn("Cancel", ImGuiTableColumnFlags.WidthFixed, 24);
            for (int i = 0; i < orders.Count; i++)
                OrderRow(orders[i], i, holderId);
            ImGui.EndTable();
        }

        private void GoalRow(GoalSnapshot goal, int holderId)
        {
            var colour = goal.Status is "Failing" ? Kit.Danger : goal.Status is "Holding" ? Kit.Warning : Kit.Accent;
            Kit.Dot(colour);
            ImGui.SameLine(0, 8);
            Kit.Label(OrderCatalogue.GoalTitle(goal.Name));
            ImGui.SameLine(0, 8);
            Kit.Small(goal.PlayerCancelled ? "cancelled, finishing" : goal.Status.ToLowerInvariant(), colour);
            if (GoalTip(goal) is { Length: > 0 } tip)
                Kit.Wrapped(tip, Kit.Muted, Kit.SmallPx);
            if (!CanCancelGoal(goal))
                return;
            if (Kit.Button("Cancel when convenient", Kit.Tone.Secondary, height: 26, px: Kit.SmallPx))
                SubmitFleetCommand(new CancelGoalCommand(holderId, CancelTiming.WhenConvenient));
            Kit.Tip("Finish the step it is on, then stop.");
            Kit.SameLineIfFits(Kit.Measure("Cancel now", Kit.SmallPx).X + 26);
            if (Kit.Button("Cancel now", Kit.Tone.Danger, height: 26, px: Kit.SmallPx))
                SubmitFleetCommand(new CancelGoalCommand(holderId, CancelTiming.Now));
        }

        private void OrderRow(OrderSnapshot order, int index, int holderId)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Kit.Small((index + 1).ToString(), order.IsWaiting ? Kit.Warning : order.IsRunning ? Kit.Accent : Kit.Faint);

            ImGui.TableNextColumn();
            // Progress is null while waiting for stock (and for any unknown order); the bar stays hidden.
            OrderRowProgress.DrawBehindLabel(order.Progress, OrderRowProgress.LabelLines(order));
            string caption = WaitOrderUi.OrderLabel(order);
            if (order.IsEditableManeuver && orderShip != null && orderShip.SystemId.Length > 0)
            {
                if (ImGui.Selectable(caption + "##edit-" + index))
                    _uiState.OpenManeuverPanelForOrder(orderShip.Id, orderShip.SystemId, order);
                Kit.Tip(caption + "\nClick to edit or delete this order");
            }
            else
            {
                ImGui.TextUnformatted(caption);
                string state = order.IsWaiting && !string.IsNullOrEmpty(order.StatusText)
                    ? order.StatusText
                    : order.IsRunning ? "Running" : order.IsFinished ? "Finished" : order.Details ?? "";
                Kit.Tip(state.Length > 0 && state != caption ? caption + "\n" + state : caption);
            }
            if (!string.IsNullOrEmpty(order.PhaseText))
                OrderRowProgress.PhaseLine(order.PhaseText, order.PhaseProgress);

            ImGui.TableNextColumn();
            if (order.OrderId.Length == 0)
                return;
            if (Kit.IconButton("##pause-" + order.OrderId, Kit.Glyph.Pause,
                    order.PauseOnAction ? "The game pauses when this order starts. Click to turn that off." : "Pause the game when this order starts",
                    order.PauseOnAction ? Kit.Accent : null, 20))
                SubmitFleetCommand(new SetOrderPauseCommand(holderId, order.OrderId, !order.PauseOnAction));
            ImGui.TableNextColumn();
            if (Kit.IconButton("##cancel-" + order.OrderId, Kit.Glyph.Cross, "Cancel this order", size: 20))
                SubmitFleetCommand(new CancelOrderCommand(holderId, order.OrderId));
        }

        // ---- The work pane: the list, or one order's editor --------------------------------------------------------------

        private void OrderWork(IClientGalaxy galaxy)
        {
            int? commanded = orderShip?.Id ?? selectedFleet?.Id;
            if (commanded == null)
                return;
            if (orderShip is { Automated: true })
            {
                Kit.Wrapped(CrewText.AutomatedNoOrders, Kit.Muted);
                return;
            }

            var choices = OrderCatalogue.For(Facts(galaxy));
            if (ordersLayout.Editing)
            {
                var choice = OrderCatalogue.Find(choices, selectedIssueOrderType, ManualPlot, geoPlotList);
                if (choice != null)
                {
                    OrderEditorHeading(choice, choices);
                    // Its own scroll place for each order.
                    if (BeginWorkBody("order-" + choice.Id))
                        OrderEditor(galaxy, choice, commanded.Value);
                    EndWorkBody();
                    return;
                }
                // The unit no longer offers it (it left the site it was surveying, or lost its captain).
                ordersLayout.Reset();
            }
            OrderList(choices);
        }

        private OrderFacts Facts(IClientGalaxy galaxy)
        {
            var entity = orderShip != null ? SubjectEntity(galaxy) : null;
            var tow = entity?.GetView<TowView>();
            return new OrderFacts
            {
                Fleet = orderShip == null,
                Goals = orderShip == null || ShipHasCaptain(orderShip),
                GeoSurvey = orderShip != null ? orderShip.CanGeoSurvey : selectedFleet?.CanGeoSurvey == true,
                GravSurvey = orderShip != null ? orderShip.CanGravSurvey : selectedFleet?.CanGravSurvey == true,
                Mine = orderShip != null ? orderShip.CanMineAsteroids : selectedFleet?.CanMineAsteroids == true,
                Bootstrap = BootstrapShip || BootstrapFleet,
                Warp = entity?.HasView<WarpAbilityView>() == true,
                Thrust = entity?.HasView<ThrustView>() == true,
                Fuel = orderShip != null && HasFuel(galaxy),
                CanTow = tow is { RatingKg: > 0 },
                Towing = tow is { TowingEntityId: not null },
                GeoSite = orderShip != null && CurrentGeoSurveySite(galaxy) is { } geo ? NameOf(geo) : null,
                GravSite = orderShip != null && CurrentGravSurveySite(galaxy) is { } grav ? NameOf(grav) : null,
                Refusal = CrewRules.OrderRefusal(orderShip),
                JumpRefusal = orderShip != null ? JumpDriveGate.Refusal(orderShip)
                    : selectedFleet != null ? JumpDriveGate.Refusal(selectedFleet) : JumpDriveGate.Refusal(false, fleet: true),
                JumpNote = orderShip != null ? JumpDriveGate.Note(orderShip) : selectedFleet != null ? JumpDriveGate.Note(selectedFleet) : null,
            };
        }

        /// <summary>Every order this unit can be given, under what it is for; a search narrows it to one plain list.</summary>
        private void OrderList(List<OrderChoice> choices)
        {
            bool goals = orderShip == null || ShipHasCaptain(orderShip);
            Kit.Label("All orders", Kit.Text, Kit.BodyPx + 1);
            float searchW = MathF.Min(220, ImGui.GetContentRegionAvail().X * 0.5f);
            Kit.RightAlign(searchW);
            ImGui.SetNextItemWidth(searchW);
            ImGui.InputTextWithHint("##order-search", "Find an order", ref _orderSearch, 40);
            if (goals)
                Kit.SmallFit(SpanLine(), ImGui.GetContentRegionAvail().X, Kit.Faint);
            else
                Kit.Wrapped("No captain. You plot this ship's actions, and it does not replan when one fails.", Kit.Warning, Kit.SmallPx);

            if (BeginWorkBody("order-list"))
                OrderListBody(choices, goals);
            EndWorkBody();
        }

        /// <summary>Set when a pick folds a long tree away: what is left starts at its top, not where the tree was scrolled to.</summary>
        private bool _workToTop;

        /// <summary>The part of the work pane that scrolls. The heading above it (Back, the name, the search) stays in view.</summary>
        private bool BeginWorkBody(string id)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            bool open = ImGui.BeginChild(id);
            ImGui.PopStyleColor();
            if (_workToTop)
                ImGui.SetScrollY(0);
            _workToTop = false;
            return open;
        }

        private static void EndWorkBody()
        {
            ImGui.EndChild();
            OrdersUiHits.Item("work");
        }

        private void OrderListBody(List<OrderChoice> choices, bool goals)
        {
            string search = _orderSearch.Trim();
            if (search.Length > 0)
            {
                var found = OrderCatalogue.Search(choices, search);
                if (found.Count == 0)
                    Kit.Small("No order matches.", Kit.Faint);
                OrderTiles(found);
                return;
            }
            foreach (var group in Enum.GetValues<OrderGroup>())
            {
                var rows = choices.Where(c => c.Group == group).ToList();
                if (rows.Count == 0)
                    continue;
                if (group == OrderGroup.ByHand && goals)
                {
                    ImGui.Dummy(new Vector2(0, 2));
                    if (Kit.Button((_byHandOpen ? "Hide: " : "") + OrderCatalogue.Title(group) + $" ({rows.Count})###by-hand", Kit.Tone.Ghost,
                            _byHandOpen ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, height: 26, px: Kit.SmallPx + 1))
                        _byHandOpen = !_byHandOpen;
                    OrdersUiHits.Item("by-hand");
                    Kit.Tip("Plotted moves and burns. They are queued as given; the captain does not replan them.");
                    if (_byHandOpen)
                        OrderTiles(rows);
                    continue;
                }
                Kit.Eyebrow(OrderCatalogue.Title(group));
                OrderTiles(rows);
            }
        }

        const float OrderTileHeight = 48f;
        const float OrderTileMinWidth = 190f;

        private void OrderTiles(List<OrderChoice> choices)
        {
            const float gap = 6f;
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + gap) / (OrderTileMinWidth + gap)));
            var size = new Vector2((avail - (columns - 1) * gap) / columns, OrderTileHeight);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
            for (int i = 0; i < choices.Count; i++)
            {
                if (i % columns != 0)
                    ImGui.SameLine(0, gap);
                var choice = choices[i];
                bool open = choice.Refusal == null;
                bool clicked = Kit.BeginTile("order-" + choice.Id, size, out var min, out bool hovered, fill: open ? null : Kit.Sunken);
                Kit.Tip(choice.Refusal ?? choice.Note ?? "");
                if (choice.TutorialId != null && TutorialHighlight.On)
                    TutorialHighlight.Item(choice.TutorialId);
                OrdersUiHits.Item("order-" + choice.Id);
                Kit.DrawGlyph(ImGui.GetWindowDrawList(), choice.Glyph, min + new Vector2(22, size.Y * 0.5f), 15, Kit.U32(open ? Kit.Accent : Kit.Faint));
                Kit.TextFit(min + new Vector2(42, 7), choice.Name, size.X - 52, !open ? Kit.Faint : Kit.Text);
                Kit.TextFit(min + new Vector2(42, 26), choice.Refusal ?? choice.Does, size.X - 52, hovered && open ? Kit.Muted : Kit.Faint, Kit.SmallPx);
                Kit.EndTile(min, size);
                if (clicked && open)
                    Pick(choice);
            }
            ImGui.PopStyleVar();
        }

        /// <summary>Opens the order's editor, or its tool beside the map.</summary>
        private void Pick(OrderChoice choice)
        {
            switch (choice.Tool)
            {
                case OrderTool.WarpPicker:
                case OrderTool.BurnPlanner:
                    if (orderShip != null)
                        OpenPlotter(orderShip, warp: choice.Tool == OrderTool.WarpPicker);
                    return;
                case OrderTool.BurnNow:
                    if (orderShip != null)
                        OpenBurnNow(orderShip);
                    return;
            }
            geoPlotList = choice.PickBody;
            // A reach order keeps the reach already chosen; the others are this ship's.
            Choose(choice.Type, choice.Plot, TakesReach(choice.Type) ? selectedBand : OrderBand.Ship);
        }

        void Choose(IssueOrderType type, bool plot, OrderBand band = OrderBand.Ship)
        {
            ordersLayout.BeginEditing();
            _orderSearch = "";
            _openPicker = "";
            // Every trip starts by asking where to.
            if (type == IssueOrderType.MoveTo)
                tripTargetId = -1;
            selectedIssueOrderType = type;
            plotting = plot;
            if (!plot)
                selectedBand = band;
        }

        /// <summary>The editor's heading: back to the list, the order's name and, for an order that has one, its reach.</summary>
        private void OrderEditorHeading(OrderChoice choice, List<OrderChoice> choices)
        {
            if (Kit.Button("All orders##orders-back", Kit.Tone.Secondary, Kit.Glyph.ChevronLeft, height: 28, px: Kit.SmallPx + 1))
                ordersLayout.Reset();
            OrdersUiHits.Item("back");
            // A tutorial step that wants another order points here: the way to it is back.
            if (TutorialHighlight.On)
            {
                foreach (var other in choices)
                {
                    if (other.TutorialId is { } id && other.Id != choice.Id && TutorialHighlight.Targets(id))
                        TutorialHighlight.Item(id);
                }
            }
            ImGui.SameLine(0, 12);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
            Kit.Title(choice.Name);

            if (!choice.Plot && TakesReach(choice.Type))
                ReachChoice();
            if (choice.Plot && ShipHasCaptain(orderShip!))
                Kit.Wrapped("Queued as given; the captain does not replan it.", Kit.Faint, Kit.SmallPx);
            Kit.Rule(4);
        }

        /// <summary>This ship, this well or this system, for the open order. A reach the command span does not cover is greyed, with why.</summary>
        private void ReachChoice()
        {
            ImGui.Dummy(new Vector2(0, 2));
            OptionLabel("Reach");
            var bands = Enum.GetValues<OrderBand>();
            var refusals = bands.Select(b => BandOpen(b) ? null : BandFix(b)).ToArray();
            int index = (int)selectedBand;
            if (Kit.Segmented("order-reach", ref index, bands.Select(BandTitle).ToArray(), refusals: refusals))
                selectedBand = (OrderBand)index;
            if (selectedIssueOrderType is not (IssueOrderType.GeoSurvey or IssueOrderType.GravSurvey))
                Kit.Small(FreightSentence(selectedBand), Kit.Faint);
        }

        // ---- Pieces the editors share --------------------------------------------------------------------------------------

        /// <summary>
        /// A target field. With nothing chosen, or after Change, it returns true and the caller draws the tree under it;
        /// otherwise it is one line, the target and a Change button, so what follows is not pushed off the pane. A field that is
        /// not <paramref name="ready"/> waits for the one above it, so two trees are never open at the start.
        /// </summary>
        private bool TargetField(string label, string key, EntitySnapshot? picked, bool ready = true)
        {
            bool open = picked == null || _openPicker == key;
            Kit.Small(label, Kit.Muted);
            ImGui.SameLine(0, 10);
            if (!ready)
            {
                Kit.Small("after the one above", Kit.Faint);
                return false;
            }
            if (picked == null)
            {
                Kit.Small("choose below", Kit.Faint);
                return true;
            }
            Kit.Label(DisplayName(picked), Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 12);
            if (Kit.Link((open ? "Keep" : "Change") + "###change-" + key, Kit.Accent, Kit.SmallPx + 1))
                _openPicker = open ? "" : key;
            OrdersUiHits.Item("change-" + key);
            return open;
        }

        /// <summary>Wraps what a tree does with a click, so the choice folds the field again.</summary>
        private Action<int> Picking(Action<int> pick) => id =>
        {
            _openPicker = "";
            _workToTop = true;
            pick(id);
        };

        /// <summary>A row across the pane with a note on its right: a target, or a load on offer. Returns true when clicked.</summary>
        private static bool ListRow(string id, string text, string note, bool selected = false, string? refusal = null, Vector4? colour = null)
        {
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(MathF.Max(60, ImGui.GetContentRegionAvail().X), ImGui.GetFrameHeight());
            bool clicked = ImGui.InvisibleButton(id, size) && refusal == null;
            bool hover = ImGui.IsItemHovered() && refusal == null;
            var dl = ImGui.GetWindowDrawList();
            if (selected || hover)
                dl.AddRectFilled(p, p + size, Kit.U32(selected ? Kit.Alpha(Kit.Accent, 0.20f) : Kit.SurfaceHover), 6f);
            float noteW = note.Length == 0 ? 0 : Kit.Measure(note, Kit.SmallPx).X + 14;
            float y = (size.Y - Kit.Measure("A", Kit.BodyPx).Y) * 0.5f;
            Kit.TextFit(p + new Vector2(6, y), text, size.X - noteW - 14, refusal != null ? Kit.Faint : colour ?? Kit.Text);
            if (note.Length > 0)
                Kit.TextAt(p + new Vector2(size.X - noteW + 6, y + 1), note, Kit.Muted, Kit.SmallPx);
            Kit.Tip(refusal ?? "");
            return clicked;
        }

        /// <summary>The button that gives the order, the one blue button of an editor. Greyed with <paramref name="refusal"/>.</summary>
        private static bool SendButton(string label, string? refusal = null)
        {
            bool sent = Kit.Button(label, Kit.Tone.Primary, Kit.Glyph.Check, enabled: refusal == null);
            OrdersUiHits.Item("send");
            Kit.Tip(refusal ?? "");
            return sent;
        }
    }

    /// <summary>Dev autotest: where the Orders tab's parts were drawn, so a script can click them. Off in play.</summary>
    internal static class OrdersUiHits
    {
        public static bool Recording;
        static readonly Dictionary<string, (Vector2 Min, Vector2 Max, int Frame)> Hits = new();

        /// <summary>Call just after drawing the part.</summary>
        public static void Item(string id)
        {
            if (Recording)
                Hits[id] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetFrameCount());
        }

        /// <summary>The part as drawn this frame or the last; false when it is not on screen.</summary>
        public static bool TryGet(string id, out Vector2 min, out Vector2 max)
        {
            bool found = Hits.TryGetValue(id, out var hit) && hit.Frame >= ImGui.GetFrameCount() - 1;
            (min, max) = (hit.Min, hit.Max);
            return found;
        }
    }
}
