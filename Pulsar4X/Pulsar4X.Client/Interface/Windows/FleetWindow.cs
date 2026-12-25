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
    public partial class FleetWindow : UniquePulsarGuiWindow<FleetWindow>
    {
        // Styles.TableFlags carries SizingStretchProp; a table that wants another sizing policy masks it out first.
        const ImGuiTableFlags SizingPolicies = ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.SizingFixedSame
            | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.SizingStretchSame;

        private enum IssueOrderType
        {
            MoveTo,
            GeoSurvey,
            GravSurvey,
            MineAsteroids,
            Jump,
            RefuelAt,
            Trade,
            Haul,
            HaulContract,
            Passengers,
            MoveGoods,
            Bootstrap,
            LoadGoods,
            UnloadGoods,
            PlotWarpTo,
            PlotCircularise,
            PlotChangeAltitude,
            PlotMatchOrbit,
            PlotTow,
            Wait,
        }

        private enum OrderBand
        {
            Ship,
            Well,
            System,
        }

        private IssueOrderType selectedIssueOrderType = IssueOrderType.MoveTo;
        private OrderBand selectedBand = OrderBand.Ship;
        // The selected row is a manual plot. A goal row clears it. The agent does not replan these.
        private bool plotting;
        // An empty chair's "Geo survey ..." (pick a body; the trip there is plotted too), not "Geo survey <here>".
        private bool geoPlotList;
        private int goodsSourceId = -1;
        private int goodsDestId = -1;
        // Drop-pod ship orders 1219: Move goods' "Pack in drop pods" box. Picking a destination only drop pods reach ticks it; picking
        // one that takes unpacked cargo unticks it again, unless the player ticked it by hand.
        private bool goodsPack;
        private bool goodsPackByHand;
        private int goodsPackDestId = -1;
        private int bootSourceId = -1;
        private int bootDestId = -1;
        private readonly Dictionary<string, int> bootCounts = new();
        // The fleet Bootstrap order's prioritized crate list. Seeded from the mod's default list when a fleet is picked.
        private BootstrapOrderList? bootList;
        private int bootListFleetId = int.MinValue;
        private string bootAddPick = "";
        private string bootFitKey = "";
        private BootstrapSiteBuildList bootSites = new();
        private string bootSitePick = "";
        private bool bootHideObsolete = true;
        private int loadColonyId = -1;
        private bool loadPack;
        private int unloadColonyId = -1;
        private WaitIssueKind waitKind = WaitIssueKind.UntilDate;
        private int waitYear;
        private int waitMonth = 1;
        private int waitDay = 1;
        private int waitHour;
        private bool waitDateSeeded;
        private double waitDurationAmount = WaitOrderUi.DefaultDurationAmount;
        private int waitDurationUnit = (int)WaitOrderUi.DefaultDurationUnit;
        private int waitColonyId = -1;
        private int waitItemId = -1;
        private int waitUnits = 1;
        private int goodsSeedSource = int.MinValue;
        private int loadSeedSource = int.MinValue;
        private int unloadSeedShip = int.MinValue;
        private readonly Dictionary<int, int> goodsAmounts = new();
        private readonly Dictionary<int, int> loadAmounts = new();
        private readonly Dictionary<int, int> unloadAmounts = new();
        // Move goods cargo picker 1220: each picker's search, category and in-stock filter.
        private readonly CargoPickFilter goodsFilter = new();
        private readonly CargoPickFilter loadFilter = new();
        private readonly CargoPickFilter unloadFilter = new();
        // Move goods trip cost: the hull's previews to the source and to the destination, priced once per ship and pair
        // (and again on "Re-price"), never every frame.
        private (int Ship, int Source, int Dest) goodsTripKey = (-1, -1, -1);
        private TripPreview? goodsTripToSource;
        private TripPreview? goodsTripToDest;
        private double plotAltitudeM;
        private int tripTargetId = -1;
        private readonly Dictionary<string, string> targetSearch = new();
        private string? moveReject;
        private MoveOrderOptions moveOptions = new();
        private readonly MovePreviewSession moveSession = new();
        private readonly PorkchopPanel movePork = new() { SelectBestWhenReady = false };
        private int movePorkShip = int.MinValue;
        private int movePorkBody = int.MinValue;
        private int movePorkDay = int.MinValue;
        private int moveSeenDay = int.MinValue;
        private bool moveWasFeasible;
        private string moveDayNote = "";
        // Last preview, so the timing radios know whether Auto picked warp before this frame's plan returns.
        private string moveShownMode = "";
        private bool moveCanPick = true;
        private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoJumpLinks =
            new Dictionary<string, IReadOnlyList<string>>();

        private int? selectedFleetId = null;
        // The ship whose orders the right-hand pane is editing. Null means the selected fleet.
        private int? orderShipId = null;
        // A visible ship this faction does not own, shown read-only. Never in galaxy.Fleets.
        private int? inspectShipId = null;
        private string? inspectSystemId = null;
        private EntitySnapshot? inspectShip = null;
        // Re-selects the first root fleet after connect/faction change, mirroring the old default selection.
        private bool autoSelectFirstFleet = true;
        private int dragFleetId = -1;
        private readonly List<int> dragShipIds = new();
        private Dictionary<int, bool> selectedShips = new ();
        private Dictionary<int, bool> selectedUnattachedShips = new ();
        // The tutorial step that has already put its ship in the pane, so the player can pick another one after.
        private string? tutorialShipStep;
        // A ship row the list scrolls to once, when the tutorial selects that ship.
        private int? scrollToShipId;
        private bool _selectSummaryTab;

        /// <summary>The id of the fleet this window is managing, or null when none is selected.</summary>
        public int? SelectedFleetId => selectedFleetId;

        // The snapshot of the selected fleet, re-resolved each frame from the galaxy model (fleet
        // pushes replace the whole tree, so cached FleetSnapshot references go stale).
        private FleetSnapshot? selectedFleet = null;
        private ShipSnapshot? orderShip = null;
        // The ship whose captain chair the assign modal is editing.
        private int? captainChooserShipId = null;
        // The ship or station whose Flag Officer seat the assign modal is editing.
        private int? flagChooserHolderId = null;
        // The last refused submit from this window (cause and fix from the engine's CommandGate), for the unit it targeted.
        private readonly CommandRefusalNotice submitNotice = new();
        private ColonyConstructionDisplay? _shipConstruction;
        private readonly SurfaceLinkDisplay _surfaceLink = new();
        private readonly ShipFireControlDisplay _fireControl = new();
        // Orders tab: while an order is being edited, the queue column folds into a drawer.
        private readonly OrdersLayoutUi ordersLayout = new();
        // Set by ShowFireControl: the Fire Control tab is selected on the next frame.
        private bool _selectFireControlTab;
        private bool _selectOrdersTab;
        private bool _selectConstructionTab;
        // Log tab scrolls to the latest line when it opens or the book grows.
        private int _logShownId = -1;
        private int _logShownCount = -1;

        // ----- Standing Orders editor -----
        // The editor works on a local copy of the fleet's StandingOrders snapshot; Save replaces
        // the fleet's whole list with one SetStandingOrdersCommand.

        private sealed class StandingOrderEdit
        {
            public byte[] NameBuffer = new byte[32];
            public List<StandingOrderConditionEdit> Conditions = new();
            public List<string> Actions = new();
        }

        private sealed class StandingOrderConditionEdit
        {
            public string ConditionType = "";
            public StandingOrderComparison Comparison;
            public float Threshold;
            /// <summary>How this condition combines with the next one.</summary>
            public StandingOrderLogic Logic = StandingOrderLogic.And;
        }

        // Display registry for the contract's StandingOrderTypes ids.
        private static readonly (string Id, string Label)[] StandingOrderActionTypes =
        {
            (StandingOrderTypes.MoveToNearestColony, "Move to Nearest Colony"),
            (StandingOrderTypes.MoveToNearestGeoSurvey, "Move to Nearest Geo Survey"),
            (StandingOrderTypes.MoveToNearestAnomaly, "Move to Nearest Anomaly"),
            (StandingOrderTypes.Refuel, "Refuel"),
            (StandingOrderTypes.Resupply, "Resupply"),
        };

        private static readonly (string Id, string Label, string Description, float Min, float Max)[] StandingOrderConditionTypes =
        {
            (StandingOrderTypes.FuelCondition, "Fuel (Fleet Avg)", "percent", 0, 100),
        };

        private static readonly string[] orderComparisons = { "<", "<=", "=", ">", ">=" };

        private List<StandingOrderEdit>? editedOrders;
        private IReadOnlyList<StandingOrder>? editedOrdersSource;
        private bool standingOrdersDirty;
        private int selectedOrderIndex = -1;
        private int orderActionsIndex = 0;
        private int orderConditionsIndex = 0;

        private FleetWindow()
        {
            _uiState.OnFactionChanged += FactionChanged;
        }
        internal static FleetWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<FleetWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new FleetWindow());
        }

        private void FactionChanged(GlobalUIState uiState)
        {
            SelectFleet(null);
            autoSelectFirstFleet = true;
        }

        public void SelectFleet(int? fleetId)
        {
            selectedFleetId = fleetId;
            selectedShips = new ();
            orderShipId = null;
            autoSelectFirstFleet = false;
            editedOrders = null;
            editedOrdersSource = null;
            standingOrdersDirty = false;
            selectedOrderIndex = -1;
            captainChooserShipId = null;
            inspectShipId = null;
            inspectSystemId = null;
            inspectShip = null;
            ordersLayout.Reset();
        }

        private static FleetSnapshot? FindFleet(IReadOnlyList<FleetSnapshot> fleets, int fleetId)
        {
            foreach(var fleet in fleets)
            {
                if(fleet.Id == fleetId) return fleet;
                if(FindFleet(fleet.SubFleets, fleetId) is { } nested) return nested;
            }
            return null;
        }

        /// <summary>
        /// The pane follows this ship. The fleet row is no longer the selection, so an unassigned
        /// ship is not shown beside a fleet that is also selected.
        /// </summary>
        internal void OrderShip(int shipId)
        {
            orderShipId = shipId;
            _selectFireControlTab = false;
            selectedFleetId = null;
            autoSelectFirstFleet = false;
            captainChooserShipId = null;
            plotAltitudeM = 0;
            inspectShipId = null;
            inspectSystemId = null;
            inspectShip = null;
            ordersLayout.Reset();
            SetActive(true);
        }

        /// <summary>Opens the window on the ship with its Orders tab selected.</summary>
        internal void ShowOrders(int shipId)
        {
            OrderShip(shipId);
            _selectOrdersTab = true;
        }

        /// <summary>Opens the window on the ship (or, with no ship, the fleet) with its Summary tab selected.</summary>
        internal void ShowSummary(int? shipId, int? fleetId = null)
        {
            if (shipId is { } id)
                OrderShip(id);
            else
            {
                SelectFleet(fleetId);
                SetActive(true);
            }
            _selectSummaryTab = true;
        }

        /// <summary>Opens the window on the ship with its Fire Control tab selected.</summary>
        internal void ShowFireControl(int shipId)
        {
            OrderShip(shipId);
            _selectFireControlTab = true;
        }

        /// <summary>Opens the window on the ship with its Construction tab (the Construction Bay) selected.</summary>
        internal void ShowConstruction(int shipId)
        {
            OrderShip(shipId);
            _selectConstructionTab = true;
        }

        /// <summary>Opens the window on a visible ship this faction does not own, read-only. An owned id goes to OrderShip.</summary>
        internal void InspectShip(int shipId, string systemId)
        {
            var entity = _uiState.GameClient?.Galaxy?.GetSystem(systemId)?.GetEntity(shipId);
            if (entity != null && entity.Relation == OwnerRelation.Owned)
            {
                OrderShip(shipId);
                return;
            }

            inspectShipId = shipId;
            inspectSystemId = systemId;
            orderShipId = null;
            selectedFleetId = null;
            autoSelectFirstFleet = false;
            captainChooserShipId = null;
            SetActive(true);
        }

        private static ShipSnapshot? FindShip(IClientGalaxy galaxy, int shipId)
        {
            foreach (var ship in galaxy.UnattachedShips)
            {
                if (ship.Id == shipId)
                    return ship;
            }
            return FindShip(galaxy.Fleets, shipId);
        }

        private static ShipSnapshot? FindShip(IReadOnlyList<FleetSnapshot> fleets, int shipId)
        {
            foreach (var fleet in fleets)
            {
                foreach (var ship in fleet.Ships)
                {
                    if (ship.Id == shipId)
                        return ship;
                }
                if (FindShip(fleet.SubFleets, shipId) is { } nested)
                    return nested;
            }
            return null;
        }

        static bool ShipHasCaptain(ShipSnapshot ship) => ship.CommanderId != null;

        static string CaptainLabel(ShipSnapshot ship)
        {
            if (!ShipHasCaptain(ship))
                return "None";
            return string.IsNullOrEmpty(ship.CommanderName) ? "Unknown" : ship.CommanderName!;
        }

        static string CaptainTooltip(ShipSnapshot ship)
        {
            string? refusal = CrewRules.AssignCaptainRefusal(ship);
            if (refusal != null)
                return refusal;
            return ShipHasCaptain(ship)
                ? "Replace this captain, or choose None and plot the ship's actions yourself."
                : "No captain. Choose an officer, or leave None and plot this ship's actions yourself.";
        }

        static bool HasGoal(GoalSnapshot? goal) => goal != null && goal.Name.Length > 0;

        static bool CanCancelGoal(GoalSnapshot? goal)
        {
            if (goal == null || goal.PlayerCancelled || goal.Name.Length == 0)
                return false;
            return goal.Status is "Planning" or "Active" or "Holding" or "Failing";
        }

        internal override void Display()
        {
            if(!IsActive)
            {
                ordersLayout.Reset();
                return;
            }

            var galaxy = _uiState.GameClient?.Galaxy;
            if(galaxy == null) return;

            // The survey, captain and refuel steps are about one ship (its message's focus): the window selects it and scrolls
            // to it, once a step.
            var comms = galaxy.Comms;
            if (comms.TutorialStepTrigger is TutorialTrigger.SurveyOrdered or TutorialTrigger.CaptainSeated or TutorialTrigger.RefuelOrdered
                && comms.TutorialStepId != tutorialShipStep
                && comms.Messages.FirstOrDefault(m => m.TutorialStepId == comms.TutorialStepId)?.FocusEntityId is int tutorialShip
                && FindShip(galaxy, tutorialShip) != null)
            {
                tutorialShipStep = comms.TutorialStepId;
                if (orderShipId != tutorialShip)
                    OrderShip(tutorialShip);
                scrollToShipId = tutorialShip;
            }

            orderShip = orderShipId is { } shipId ? FindShip(galaxy, shipId) : null;
            if (orderShipId != null && orderShip == null)
                orderShipId = null;

            if (inspectShipId is int foreignId)
            {
                var found = ForeignEntities.ResolveForeignShip(
                    foreignId,
                    inspectSystemId,
                    galaxy.KnownSystems.Select(s => (s.SystemId, (IEnumerable<EntitySnapshot>?)galaxy.GetSystem(s.SystemId)?.Entities)));
                if (found is { } hit)
                {
                    inspectShip = hit.Ship;
                    inspectSystemId = hit.SystemId;
                }
                else
                {
                    inspectShipId = null;
                    inspectSystemId = null;
                    inspectShip = null;
                }
            }
            else
                inspectShip = null;

            if(autoSelectFirstFleet && orderShip == null && inspectShip == null && galaxy.Fleets.Count > 0)
            {
                SelectFleet(galaxy.Fleets[0].Id);
            }

            // Resolve the selection against the current push; a disbanded fleet drops the selection.
            selectedFleet = selectedFleetId is { } id ? FindFleet(galaxy.Fleets, id) : null;

            ImGui.SetNextWindowSize(new Vector2(1000, 600), ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope("Fleets and Ships", ref IsActive, _flags))
            {
                ImGui.PopStyleColor();
                if (w.Visible)
                {
                    Kit.PushBody();
                    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                    ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                    Header(galaxy);
                    Headlines(galaxy);

                    // Side by side when there is room, else the fleet list on top of the selection.
                    var avail = ImGui.GetContentRegionAvail();
                    bool sideBySide = avail.X >= SideBySideWidth;
                    float listHeight = (FleetRowCount(galaxy) + 2) * ListRowHeight + 70f;
                    var listSize = sideBySide
                        ? new Vector2(MathF.Min(520f, avail.X * 0.34f), avail.Y)
                        : new Vector2(avail.X, Math.Clamp(listHeight, avail.Y * 0.2f, avail.Y * 0.4f));
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
                    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8));
                    if (ImGui.BeginChild("FleetListPane", listSize, ImGuiChildFlags.AlwaysUseWindowPadding))
                        DisplayFleetList(galaxy);
                    ImGui.EndChild();
                    ImGui.PopStyleVar(2);
                    ImGui.PopStyleColor();

                    if (sideBySide)
                        ImGui.SameLine(0, 10);
                    Kit.PushInherited();
                    if (inspectShip != null)
                        DisplayInspectedShip(galaxy, inspectShip, inspectSystemId!);
                    else if(selectedFleet != null || orderShip != null)
                        DisplayTabs(galaxy);
                    else
                        Kit.Empty("fleet-none", Kit.Glyph.Rocket, "Choose a fleet or a ship",
                            "Its orders, crew, power, sensors and log show here. Drag ships between fleets in the list.");

                    DisplayCaptainChooser(galaxy);
                    DisplayFlagOfficerChooser(galaxy);
                    OfficerSeatsDisplay.DrawChooser(galaxy, _uiState);
                    Kit.PopInherited();
                    ImGui.PopStyleVar(2);
                    Kit.PopFont();
                }
            }
        }

        private void DisplayTabs(IClientGalaxy galaxy)
        {
            if(selectedFleet == null && orderShip == null) return;

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            bool tabsOpen = ImGui.BeginChild("FleetTabs");
            ImGui.PopStyleColor();
            if(tabsOpen)
            {
                SubjectHero(galaxy);
                // The tabs' panes are kit panels.
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
                ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10));
                // The result of the last submit for this unit (or its flagship / Flag Bridge holder): the gate's cause and fix.
                if (orderShip != null)
                    submitNotice.Draw(orderShip.Id);
                else if (selectedFleet != null && !submitNotice.Draw(selectedFleet.Id)
                         && !(selectedFleet.FlagshipId is int flagshipNoticeId && submitNotice.Draw(flagshipNoticeId))
                         && selectedFleet.Command.FlagHolderId is int holderNoticeId)
                    submitNotice.Draw(holderNoticeId);
                ImGui.BeginTabBar("FleetTabBar", ImGuiTabBarFlags.None);

                bool summaryOpen = TabItem.Begin("Summary", _selectSummaryTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
                _selectSummaryTab = false;
                if (summaryOpen)
                {
                    if (orderShip != null)
                        ShipSummary(galaxy);
                    else if (selectedFleet != null)
                        FleetSummary(galaxy);
                    ImGui.EndTabItem();
                }

                bool ordersOpen = TabItem.Begin("Orders", _selectOrdersTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
                _selectOrdersTab = false;
                TutorialHighlight.Item("fleet-tab:Orders");
                if (ordersOpen)
                {
                    ordersLayout.Follow(orderShip?.Id ?? selectedFleet?.Id);
                    var size = ImGui.GetContentRegionAvail();
                    var columns = ordersLayout.Columns(size.X, ImGui.GetFrameHeight() * 1.6f, ImGui.GetStyle().ItemSpacing.X);
                    if (ImGui.BeginChild("Orders-Queue", new Vector2(columns.Queue, size.Y), ImGuiChildFlags.AlwaysUseWindowPadding))
                    {
                        if (columns.Mode == OrdersDrawerMode.Collapsed)
                            DisplayOrdersDrawerStrip();
                        else
                        {
                            if (columns.Mode == OrdersDrawerMode.Peek)
                                DisplayOrdersDrawerBar();
                            DisplayOrders();
                        }
                    }
                    ImGui.EndChild();
                    ImGui.SameLine();
                    if (ImGui.BeginChild("IssueOrders-List", new Vector2(columns.Choices, size.Y), ImGuiChildFlags.AlwaysUseWindowPadding))
                        DisplayOrderChoices(galaxy);
                    ImGui.EndChild();
                    ImGui.SameLine();
                    IssueOrdersDisplay(galaxy, new Vector2(columns.Editor, size.Y));
                    ImGui.EndTabItem();
                }
                else
                {
                    ordersLayout.Reset();
                }

                if (orderShip != null
                    && SubjectEntity(galaxy)?.GetView<ConstructionView>() is { IsShip: true } construction
                    && TabItem.Begin("Construction", _selectConstructionTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                {
                    _selectConstructionTab = false;
                    _shipConstruction ??= new ColonyConstructionDisplay();
                    _shipConstruction.Display(orderShip.Id, construction, _uiState);
                    ImGui.EndTabItem();
                }

                // Owner-only, and only a station has one.
                if (orderShip != null
                    && SubjectEntity(galaxy) is { } linkSubject
                    && linkSubject.GetView<SurfaceLinkView>() is { } surfaceLink
                    && ImGui.BeginTabItem("Surface Link"))
                {
                    _surfaceLink.Display(linkSubject, surfaceLink, galaxy.GetSystem(SubjectSystemId() ?? ""), _uiState);
                    ImGui.EndTabItem();
                }

                // Owner-only: the projector fills the crew fields for the ship's owner. Next to Power.
                if (orderShip != null
                    && SubjectEntity(galaxy)?.GetView<ShipView>() is { } crewView
                    && ImGui.BeginTabItem("Crew"))
                {
                    DisplayCrewTab(crewView, CrewActions.OrbitedColony(SubjectEntity(galaxy),
                        galaxy.GetSystem(SubjectSystemId() ?? "")?.Entities));
                    ImGui.EndTabItem();
                }

                // Owner-only: the projector sends ShipPowerView only to the ship's owner.
                if (orderShip != null
                    && SubjectEntity(galaxy) is { } powerSubject
                    && powerSubject.GetView<ShipPowerView>() is { } shipPower
                    && ImGui.BeginTabItem("Power"))
                {
                    ShipPowerDisplay.Display(shipPower, powerSubject.GetView<EnergyView>(), Styles.NeutralColor,
                        powerSubject.Id, command => _uiState.GameClient?.SubmitCommandAsync(command));
                    ImGui.EndTabItem();
                }

                // Owner-only: the projector sends FireControlView only to the ship's owner.
                if (orderShip != null
                    && SubjectEntity(galaxy) is { } fireSubject
                    && fireSubject.GetView<FireControlView>() is { } fireControl)
                {
                    var flags = _selectFireControlTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    _selectFireControlTab = false;
                    if (TabItem.Begin("Fire Control", flags))
                    {
                        _fireControl.Display(galaxy.GetSystem(SubjectSystemId() ?? ""), fireSubject, fireControl,
                            command => _uiState.GameClient?.SubmitCommandAsync(command));
                        ImGui.EndTabItem();
                    }
                }

                // Owner-only: emission control and active-sensor pointing, for a ship or a whole fleet.
                if (SubjectEntity(galaxy) is { } sensorSubject
                    && sensorSubject.GetView<EmconView>() is { } emcon
                    && TabItem.Begin("Sensors", ImGuiTabItemFlags.None))
                {
                    var contacts = new List<(int, string)>();
                    if (galaxy.GetSystem(SubjectSystemId() ?? "") is { } sensorSystem)
                        foreach (var e in sensorSystem.Entities)
                            if (e.Relation != OwnerRelation.Owned && e.GetView<ContactView>() is { IsGhost: false, SharedBy: null } c)
                                contacts.Add((e.Id, c.Label));
                    SensorEmconDisplay.Display(emcon, sensorSubject.Id, command => _uiState.GameClient?.SubmitCommandAsync(command), contacts);
                    ImGui.EndTabItem();
                }

                if (orderShip == null)
                    DisplayStandingOrdersTab();

                if (ImGui.BeginTabItem("Log"))
                {
                    ShipLogDisplay.Draw(LogSubject(galaxy), _uiState.GameSettings.ShipLogFilter, ref _logShownId, ref _logShownCount);
                    ImGui.EndTabItem();
                }
                else
                {
                    _logShownId = -1;
                }

                ImGui.EndTabBar();
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor();
            }
            ImGui.EndChild();
        }

        /// <summary>
        /// The Summary's crew line: "Crew 9/17 aboard" (or "17 needed, 12 berths" until crew aboard is
        /// tracked) plus the Under-crewed badge. The hover points at the Crew tab.
        /// </summary>
        private static void CrewIndicator(ShipView? shipView)
        {
            if (shipView == null)
                return;
            ImGui.BeginGroup();
            ImGui.TextColored(Styles.DescriptiveColor, "Crew");
            ImGui.SameLine();
            ImGui.TextUnformatted(CrewBars.Indicator(shipView));
            bool under = CrewRules.IsUnderCrewed(shipView);
            if (under)
            {
                // Same line when it fits; this column is narrow, so otherwise the badge goes just below.
                float badgeW = ImGui.CalcTextSize("Under-crewed").X + 10f;
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < badgeW)
                    ImGui.NewLine();
                CrewBars.Badge("Under-crewed", CrewBars.ShortColour);
            }
            if (shipView.NoCaptain)
            {
                float badgeW = ImGui.CalcTextSize("No captain").X + 10f;
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < badgeW)
                    ImGui.NewLine();
                CrewBars.Badge("No captain", CrewBars.ShortColour);
            }
            ImGui.EndGroup();
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
                if (under && shipView.CrewNote.Length > 0)
                    ImGui.TextUnformatted(shipView.CrewNote);
                if (shipView.NoCaptain)
                    ImGui.TextUnformatted("This ship has a bridge but no captain.");
                ImGui.TextUnformatted("See the Crew tab for bunks, officers, crew fraction, engine crew and top-up.");
                ImGui.PopTextWrapPos();
                ImGui.EndTooltip();
            }
        }

        /// <summary>
        /// The Crew tab in the Power tab look. Left: the summary line, the Under-crewed badge, the Needed /
        /// Berths / Aboard / Drives rows, the engine's note and the top-up buttons. Right: where the crew and
        /// the berths come from, one row per part. Aboard and the fractions are hidden until the engine tracks
        /// crew aboard (ShipView.CrewTracked, crew plan phase 3).
        /// </summary>
        private void DisplayCrewTab(ShipView shipView, EntitySnapshot? colony)
        {
            var size = ImGui.GetContentRegionAvail();
            var left = new Vector2(size.X * 0.35f, size.Y);
            if (ImGui.BeginChild("ShipCrewSummary", left, ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                if (shipView.Automated)
                {
                    ImGui.TextUnformatted(CrewRules.AutomatedState);
                }
                else
                {
                    ImGui.TextUnformatted(shipView.CrewTracked
                        ? CrewRules.CrewLine(shipView.CrewAboard, shipView.CrewRequired, shipView.CrewBerths)
                        : CrewBars.RequiredVsBerths(shipView.CrewRequired, shipView.CrewBerths));
                    ImGui.TextUnformatted(shipView.CrewTracked
                        ? CrewRules.OfficersLine(shipView.OfficersAboard, shipView.OfficerSlots)
                        : "Officer slots " + shipView.OfficerSlots.ToString("N0"));
                    if (shipView.CrewTracked)
                        PlainText.Disabled(CrewRules.PeopleAboardLine(shipView.PeopleAboard));
                }
                if (!shipView.CrewTracked && !shipView.Automated && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Crew aboard and the crew fraction show once ships carry crew (crew plan phase 3).");
                if (CrewRules.IsUnderCrewed(shipView))
                    CrewBars.Badge("Under-crewed", CrewBars.ShortColour,
                        string.IsNullOrEmpty(shipView.CrewNote) ? "Fewer crew aboard than the ship needs." : shipView.CrewNote);
                if (shipView.NoCaptain)
                    CrewBars.Badge("No captain", CrewBars.ShortColour, "This ship has a bridge but no captain.");

                CrewBars.CompactRows("##shipCrewRows", CrewBars.ShipRows(shipView));

                if (shipView.CrewTracked && shipView.CrewNote.Length > 0)
                    CrewBars.Warning(shipView.CrewNote);

                ImGui.Spacing();
                float half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * 0.5f;
                string colonyName = colony?.GetView<NameView>()?.Name ?? "the colony";
                long pool = colony?.GetView<ColonyView>()?.CrewPool ?? 0;
                int shipId = orderShip?.Id ?? -1;
                if (CrewBars.GatedButton("Top up###crewTopUp", CrewActions.TopUpRefusal(shipView, colony),
                        "Take up to " + CrewActions.Room(shipView).ToString("N0") + " crew aboard from " + colonyName
                        + "'s pool (" + pool.ToString("N0") + " waiting).", new Vector2(half, 0))
                    && colony != null && shipId >= 0)
                    _uiState.GameClient?.SubmitCommandAsync(new TopUpCrewCommand(shipId, colony.Id));
                ImGui.SameLine();
                if (CrewBars.GatedButton("To pool###crewToPool", CrewActions.ToPoolRefusal(shipView, colony),
                        "Send all " + shipView.CrewAboard.ToString("N0") + " crew down to " + colonyName + "'s pool.", new Vector2(half, 0))
                    && colony != null && shipId >= 0)
                    _uiState.GameClient?.SubmitCommandAsync(new CrewToPoolCommand(shipId, colony.Id));
            }
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("ShipCrewParts", new Vector2(0, size.Y), ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                DisplayHelpers.Header("Crew by part");
                if (shipView.CrewByComponent.Count == 0)
                    ImGui.TextDisabled("No part needs crew.");
                PowerBars.Rows("##crewByPart", CrewBars.CrewByComponentRows(shipView), 30f);
                ImGui.Spacing();
                DisplayHelpers.Header("Bunks by part");
                if (shipView.BerthsByComponent.Count == 0)
                    ImGui.TextDisabled("No crew quarters.");
                PowerBars.Rows("##berthsByPart", CrewBars.BerthsByComponentRows(shipView), 30f);
                ImGui.Spacing();
                DisplayHelpers.Header("Officer slots by part");
                if (shipView.OfficerSlotsByComponent.Count == 0)
                    PlainText.Disabled(shipView.Automated ? "Automated: no officer slots." : "No officer slots.");
                PowerBars.Rows("##slotsByPart", CrewBars.OfficerSlotsByComponentRows(shipView), 30f);
            }
            ImGui.EndChild();
        }

        private void DisplayOrderChoices(IClientGalaxy galaxy)
        {
            if (orderShip != null && orderShip.Automated)
            {
                DisplayHelpers.Header("Orders");
                PlainText.Wrapped(CrewText.AutomatedNoOrders);
            }
            else if (orderShip != null && !ShipHasCaptain(orderShip))
            {
                DisplayHelpers.Header("Actions");
                ImGui.TextWrapped("No captain. You plot this ship's actions. The queue does not replan.");
                DisplayManualActions(galaxy);
                return;
            }

            bool geo = orderShip != null ? orderShip.CanGeoSurvey : selectedFleet?.CanGeoSurvey == true;
            bool grav = orderShip != null ? orderShip.CanGravSurvey : selectedFleet?.CanGravSurvey == true;
            bool mine = orderShip != null ? orderShip.CanMineAsteroids : selectedFleet?.CanMineAsteroids == true;
            bool manual = orderShip != null && plotting;

            // One list of orders. The ones that can reach past this ship (surveys, trade, haul, passengers, move goods, bootstrap) take
            // their reach from the Reach choice under the list.
            DisplayHelpers.Header("Give order");
            GoalRow("Move to ...", IssueOrderType.MoveTo, manual);
            GoalRow("Wait...", IssueOrderType.Wait, manual);
            GoalRow("Refuel at ...", IssueOrderType.RefuelAt, manual);
            // Greyed, not hidden, when no ship can jump, so the tooltip says why. Charging is a note, not a refusal.
            string? jumpRefusal = (orderShip != null ? JumpDriveGate.Refusal(orderShip)
                : selectedFleet != null ? JumpDriveGate.Refusal(selectedFleet)
                : JumpDriveGate.Refusal(false, fleet: true)) ?? CrewRules.OrderRefusal(orderShip);
            string? jumpNote = orderShip != null ? JumpDriveGate.Note(orderShip) : selectedFleet != null ? JumpDriveGate.Note(selectedFleet) : null;
            bool jumpSelected = !manual && selectedIssueOrderType == IssueOrderType.Jump;
            if (CrewBars.GatedSelectable("Jump...###" + IssueOrderType.Jump, jumpSelected, jumpRefusal))
                Choose(IssueOrderType.Jump, plot: false, OrderBand.Ship);
            if (jumpRefusal == null && jumpNote != null && ImGui.IsItemHovered())
                PlainText.Tooltip(jumpNote);
            if (mine && CrewBars.GatedSelectable("Mine asteroids###mine-ship", selectedIssueOrderType == IssueOrderType.MineAsteroids && !manual, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.MineAsteroids, plot: false, OrderBand.Ship);
            if (geo)
                GoalRow("Geo Survey ...", IssueOrderType.GeoSurvey, manual);
            if (grav)
                GoalRow("Grav Survey ...", IssueOrderType.GravSurvey, manual);
            GoalRow("Trade ...", IssueOrderType.Trade, manual);
            GoalRow("Haul ...", IssueOrderType.Haul, manual);
            GoalRow("Passengers ...", IssueOrderType.Passengers, manual);
            GoalRow("Move goods ...", IssueOrderType.MoveGoods, manual);
            if (BootstrapShip)
                GoalRow("Bootstrap colony ...", IssueOrderType.Bootstrap, manual);
            else if (BootstrapFleet)
                GoalRow("Bootstrap ...", IssueOrderType.Bootstrap, manual);

            if (!manual && TakesReach(selectedIssueOrderType))
                DisplayReach();

            if (orderShip != null && !orderShip.Automated)
            {
                bool initiative = orderShip.CaptainsInitiative;
                if (ImGui.Checkbox("Captain's initiative###initiative-" + orderShip.Id, ref initiative))
                    SubmitFleetCommand(new SetCaptainsInitiativeCommand(orderShip.Id, initiative));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("When idle, the captain picks the ship's next job: haul, trade, passengers, survey nearby or refuel.\nAny order you give replaces it.");
            }

            if (orderShip != null)
            {
                ImGui.SeparatorText("Plotted moves");
                ImGui.TextDisabled("Queued as given; the captain does not replan them.");
                DisplayManualActions(galaxy);
            }
        }

        static bool TakesReach(IssueOrderType type) => type is IssueOrderType.GeoSurvey or IssueOrderType.GravSurvey
            or IssueOrderType.Trade or IssueOrderType.Haul or IssueOrderType.Passengers or IssueOrderType.MoveGoods or IssueOrderType.Bootstrap;

        /// <summary>This ship, this well or this system, for the chosen order. A reach the command span does not cover is greyed, with why.</summary>
        void DisplayReach()
        {
            ImGui.SeparatorText("Reach");
            foreach (var band in new[] { OrderBand.Ship, OrderBand.Well, OrderBand.System })
            {
                string? refusal = band != OrderBand.Ship ? CrewRules.OrderRefusal(orderShip) : null;
                bool disabled = !BandOpen(band) || refusal != null;
                if (disabled)
                    ImGui.BeginDisabled();
                if (ImGui.RadioButton(BandTitle(band) + "##reach", selectedBand == band))
                    selectedBand = band;
                if (disabled)
                {
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(refusal ?? BandFix(band));
                }
            }
            ImGui.PushTextWrapPos(0);
            PlainText.Disabled(FreightSentence(selectedBand));
            ImGui.PopTextWrapPos();
        }

        static string BandTitle(OrderBand band) => band switch
        {
            OrderBand.Well => "This well",
            OrderBand.System => "This system",
            _ => "This ship",
        };

        void GoalRow(string label, IssueOrderType type, bool manual)
        {
            bool selected = !manual && selectedIssueOrderType == type;
            // A reach order keeps the reach already chosen; the others are this ship's.
            var band = TakesReach(type) ? selectedBand : OrderBand.Ship;
            if (CrewBars.GatedSelectable(label + "###" + type, selected, CrewRules.OrderRefusal(orderShip)))
                Choose(type, plot: false, band);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("fleet-order:" + type + "-" + OrderBand.Ship);
        }

        void Choose(IssueOrderType type, bool plot, OrderBand band = OrderBand.Ship)
        {
            ordersLayout.BeginEditing();
            selectedIssueOrderType = type;
            plotting = plot;
            if (!plot)
                selectedBand = band;
        }

        // Bootstrap colony is one ship's order: a captained hull with a Construction Bay.
        bool BootstrapShip => orderShip != null && ShipHasCaptain(orderShip) && orderShip.HasConstructionBay;

        // Bootstrap is the fleet's order: it hands packages to its captained ships, sub-fleets included. A ship needs no
        // Construction Bay, because the destination colony can mount the crates.
        bool BootstrapFleet => orderShip == null && selectedFleet != null
            && (CapableShips(selectedFleet) > 0 || AllShipsAutomated(selectedFleet));

        static int CapableShips(FleetSnapshot fleet)
            => fleet.Ships.Count(ShipHasCaptain)
                + fleet.SubFleets.Sum(CapableShips);

        static bool AllShipsAutomated(FleetSnapshot fleet)
        {
            bool any = false;
            bool all = true;
            Walk(fleet);
            return any && all;

            void Walk(FleetSnapshot f)
            {
                foreach (var ship in f.Ships)
                {
                    any = true;
                    if (!ship.Automated)
                        all = false;
                }
                foreach (var sub in f.SubFleets)
                    Walk(sub);
            }
        }

        bool ManualPlot => orderShip != null && (!ShipHasCaptain(orderShip) || plotting);

        void DisplayManualActions(IClientGalaxy galaxy)
        {
            var entity = SubjectEntity(galaxy);
            bool warp = entity?.HasView<WarpAbilityView>() == true;
            bool thrust = entity?.HasView<ThrustView>() == true;
            bool plotMove = ManualPlot && selectedIssueOrderType == IssueOrderType.MoveTo;
            bool plotGeo = ManualPlot && selectedIssueOrderType == IssueOrderType.GeoSurvey;
            bool plotGrav = ManualPlot && selectedIssueOrderType == IssueOrderType.GravSurvey;
            bool plotJump = ManualPlot && selectedIssueOrderType == IssueOrderType.Jump;
            bool plotGoods = ManualPlot && selectedIssueOrderType == IssueOrderType.MoveGoods;
            bool plotRefuel = ManualPlot && selectedIssueOrderType == IssueOrderType.RefuelAt;
            if (CrewBars.GatedSelectable("Go to ...", plotMove, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.MoveTo, plot: true);
            if (warp && CrewBars.GatedSelectable("Warp to ...", selectedIssueOrderType == IssueOrderType.PlotWarpTo, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.PlotWarpTo, plot: true);
            if (thrust && CrewBars.GatedSelectable("Circularise", selectedIssueOrderType == IssueOrderType.PlotCircularise, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.PlotCircularise, plot: true);
            if (thrust && CrewBars.GatedSelectable("Change altitude ...", selectedIssueOrderType == IssueOrderType.PlotChangeAltitude, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.PlotChangeAltitude, plot: true);
            if (thrust && CrewBars.GatedSelectable("Match orbit ...", selectedIssueOrderType == IssueOrderType.PlotMatchOrbit, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.PlotMatchOrbit, plot: true);
            var tow = entity?.GetView<TowView>();
            if (tow is { RatingKg: > 0 } or { TowingEntityId: not null }
                && CrewBars.GatedSelectable(tow!.TowingEntityId != null ? "Release tow ..." : "Tow ...", selectedIssueOrderType == IssueOrderType.PlotTow, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.PlotTow, plot: true);
            var geoSite = CurrentGeoSurveySite(galaxy);
            if (geoSite != null && CrewBars.GatedSelectable("Geo survey " + NameOf(geoSite), plotGeo && !geoPlotList, CrewRules.OrderRefusal(orderShip)))
            {
                Choose(IssueOrderType.GeoSurvey, plot: true);
                geoPlotList = false;
            }
            // An empty chair can also pick any body from a list: the engine plots the trip there and the survey.
            if (orderShip is { CanGeoSurvey: true } && !ShipHasCaptain(orderShip))
            {
                if (CrewBars.GatedSelectable("Geo survey ...", plotGeo && geoPlotList, CrewRules.OrderRefusal(orderShip)))
                {
                    Choose(IssueOrderType.GeoSurvey, plot: true);
                    geoPlotList = true;
                }
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("fleet-plot:GeoSurvey");
            }
            var gravSite = CurrentGravSurveySite(galaxy);
            if (gravSite != null && CrewBars.GatedSelectable("Grav survey " + NameOf(gravSite), plotGrav, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.GravSurvey, plot: true);
            // Jump on a captained ship is the Goals row. The same command, so it is not listed again here.
            var ship = orderShip;
            if (ship != null && !ShipHasCaptain(ship))
            {
                string? jumpRefusal = JumpDriveGate.Refusal(ship) ?? CrewRules.OrderRefusal(orderShip);
                if (CrewBars.GatedSelectable("Jump...", plotJump, jumpRefusal))
                    Choose(IssueOrderType.Jump, plot: true);
                // Charging leaves Jump enabled; the note says the order will wait.
                string? jumpNote = JumpDriveGate.Note(ship);
                if (jumpRefusal == null && jumpNote != null && ImGui.IsItemHovered())
                    PlainText.Tooltip(jumpNote);
            }
            if (CrewBars.GatedSelectable("Move goods (plot) ...", plotGoods, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.MoveGoods, plot: true);
            if (CrewBars.GatedSelectable("Load at colony in range", selectedIssueOrderType == IssueOrderType.LoadGoods, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.LoadGoods, plot: true);
            if (CrewBars.GatedSelectable("Unload at colony in range", selectedIssueOrderType == IssueOrderType.UnloadGoods, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.UnloadGoods, plot: true);
            if (HasFuel(galaxy) && CrewBars.GatedSelectable("Refuel", plotRefuel, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.RefuelAt, plot: true);
            if (CrewBars.GatedSelectable("Wait...", selectedIssueOrderType == IssueOrderType.Wait, CrewRules.OrderRefusal(orderShip)))
                Choose(IssueOrderType.Wait, plot: true);
            if (orderShip != null && warp && CrewBars.GatedSelectable("Warp to a new orbit (pick on the map)...", false, CrewRules.OrderRefusal(orderShip)))
                OpenPlotter(orderShip, warp: true);
            if (orderShip != null && thrust && CrewBars.GatedSelectable("Burn planner...", false, CrewRules.OrderRefusal(orderShip)))
                OpenPlotter(orderShip, warp: false);
            if (orderShip != null && thrust && CrewBars.GatedSelectable("Burn now...", false, CrewRules.OrderRefusal(orderShip)))
                OpenBurnNow(orderShip);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Prograde and radial burn from the ship's present orbit, beside the map");
        }

        private EntitySnapshot? LogSubject(IClientGalaxy galaxy)
        {
            int? id = orderShip?.Id ?? selectedFleet?.Id;
            string? systemId = SubjectSystemId();
            if (id == null || string.IsNullOrEmpty(systemId))
                return null;
            return galaxy.GetSystem(systemId)?.GetEntity(id.Value);
        }

        private EntitySnapshot? SubjectEntity(IClientGalaxy galaxy)
        {
            string? systemId = SubjectSystemId();
            if (string.IsNullOrEmpty(systemId)) return null;
            int? id = orderShip?.Id ?? selectedFleet?.Id;
            // The fleet entity is not what warp and nav plot. A ship subject resolves the hull.
            if (orderShip == null) return null;
            return galaxy.GetSystem(systemId)?.GetEntity(id!.Value);
        }

        const double GravSurveyRangeM = 100_000;

        EntitySnapshot? CurrentGeoSurveySite(IClientGalaxy galaxy)
        {
            if (orderShip is not { CanGeoSurvey: true }) return null;
            var entity = SubjectEntity(galaxy);
            var system = galaxy.GetSystem(SubjectSystemId() ?? "");
            if (entity == null || system == null) return null;
            var parent = entity.GetSoiParent(system);
            return GeoSurveyUi.NeedsShipSurvey(parent?.GetView<GeoSurveyView>()) ? parent : null;
        }

        EntitySnapshot? CurrentGravSurveySite(IClientGalaxy galaxy)
        {
            if (orderShip is not { CanGravSurvey: true }) return null;
            var entity = SubjectEntity(galaxy);
            var system = galaxy.GetSystem(SubjectSystemId() ?? "");
            if (entity == null || system == null) return null;
            var parent = entity.GetSoiParent(system);
            if (parent?.GetView<GravSurveyView>() is { IsSurveyComplete: false })
                return parent;
            var shipPos = entity.GetView<PositionView>();
            if (shipPos == null) return null;
            EntitySnapshot? best = null;
            double bestD = GravSurveyRangeM;
            foreach (var candidate in system.Entities)
            {
                if (candidate.GetView<GravSurveyView>() is not { IsSurveyComplete: false })
                    continue;
                var pos = candidate.GetView<PositionView>();
                if (pos == null) continue;
                double d = DistanceM(shipPos.AbsolutePosition, pos.AbsolutePosition);
                if (d < bestD)
                {
                    bestD = d;
                    best = candidate;
                }
            }
            return best;
        }

        static double DistanceM(Vec3 a, Vec3 b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        void DisplayPlotSurveyHere(IClientGalaxy galaxy, int shipId, bool geo)
        {
            var site = geo ? CurrentGeoSurveySite(galaxy) : CurrentGravSurveySite(galaxy);
            if (site == null)
            {
                PlainText.Wrapped(geo
                    ? "Not in orbit of an unsurveyed body."
                    : "Not at an unsurveyed gravitational anomaly.");
                return;
            }
            string name = NameOf(site);
            PlainText.Wrapped("Survey " + name + " from here. The queue does not replan.");
            if (ImGui.Button(geo ? "Queue geo survey" : "Queue grav survey"))
            {
                if (geo)
                    SubmitFleetCommand(new GeoSurveyCommand(shipId, site.Id));
                else
                    SubmitFleetCommand(new GravSurveyCommand(shipId, site.Id));
            }
        }

        private string? SubjectSystemId()
        {
            if (orderShip != null)
                return string.IsNullOrEmpty(orderShip.SystemId) ? _uiState.SelectedStarSystemId : orderShip.SystemId;
            return selectedFleet?.SystemId;
        }

        private void OpenPlotter(ShipSnapshot ship, bool warp)
        {
            string systemId = string.IsNullOrEmpty(ship.SystemId) ? _uiState.SelectedStarSystemId : ship.SystemId;
            var snapshot = _uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(ship.Id);
            if (snapshot == null || string.IsNullOrEmpty(systemId)) return;
            var state = new EntityState(snapshot, systemId);
            if (warp)
            {
                var window = WarpOrderWindow.GetInstance(state);
                window.SetActive(true);
                _uiState.ActiveWindow = window;
            }
            else
            {
                var window = NavWindow.GetInstance(state);
                window.SetActive(true);
                _uiState.ActiveWindow = window;
            }
        }

        private void OpenBurnNow(ShipSnapshot ship)
        {
            string systemId = string.IsNullOrEmpty(ship.SystemId) ? _uiState.SelectedStarSystemId : ship.SystemId;
            var snapshot = _uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(ship.Id);
            if (snapshot == null || string.IsNullOrEmpty(systemId)) return;
            ChangeCurrentOrbitWindow.GetInstance(new EntityState(snapshot, systemId)).SetActive(true);
        }

        private void IssueOrdersDisplay(IClientGalaxy galaxy, Vector2 size)
        {
            if(ImGui.BeginChild("IssueOrders", size, ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                int? commanded = orderShip?.Id ?? selectedFleet?.Id;
                var systemId = SubjectSystemId();
                var system = string.IsNullOrEmpty(systemId) ? null : galaxy.GetSystem(systemId);
                if(commanded == null || system == null || _uiState.GameClient == null)
                {
                    ImGui.EndChild();
                    return;
                }

                if (ordersLayout.Editing)
                {
                    if (ImGui.Button("< Back##orders-editing"))
                        ordersLayout.Reset();
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Stop editing and show the orders list again. Queued orders are kept.");
                }

                DisplayCommandLine();

                bool plot = ManualPlot;
                if (orderShip != null)
                {
                    bool atGeo = CurrentGeoSurveySite(galaxy) != null;
                    bool atGrav = CurrentGravSurveySite(galaxy) != null;
                    bool shipGeo = orderShip.CanGeoSurvey && selectedIssueOrderType == IssueOrderType.GeoSurvey
                        && (!plot || atGeo || geoPlotList);
                    bool shipGrav = orderShip.CanGravSurvey && selectedIssueOrderType == IssueOrderType.GravSurvey
                        && (!plot || atGrav);
                    bool shipMine = orderShip.CanMineAsteroids
                        && selectedIssueOrderType == IssueOrderType.MineAsteroids
                        && !plot;
                    bool shipPlot = plot && (selectedIssueOrderType == IssueOrderType.PlotWarpTo
                        || selectedIssueOrderType == IssueOrderType.PlotCircularise
                        || selectedIssueOrderType == IssueOrderType.PlotChangeAltitude
                        || selectedIssueOrderType == IssueOrderType.PlotMatchOrbit
                        || selectedIssueOrderType == IssueOrderType.PlotTow);
                    bool shipGoods = selectedIssueOrderType == IssueOrderType.MoveGoods
                        || (plot && (selectedIssueOrderType == IssueOrderType.LoadGoods
                            || selectedIssueOrderType == IssueOrderType.UnloadGoods));
                    bool shipRefuel = selectedIssueOrderType == IssueOrderType.RefuelAt;
                    bool shipBootstrap = selectedIssueOrderType == IssueOrderType.Bootstrap
                        && !plot && BootstrapShip;
                    bool shipRun = !plot && (selectedIssueOrderType == IssueOrderType.Trade
                        || selectedIssueOrderType == IssueOrderType.Haul
                        || selectedIssueOrderType == IssueOrderType.Passengers);
                    bool shipJump = JumpDriveGate.Refusal(orderShip) == null && selectedIssueOrderType == IssueOrderType.Jump;
                    bool shipWait = selectedIssueOrderType == IssueOrderType.Wait;
                    bool shipGoal = selectedIssueOrderType == IssueOrderType.MoveTo
                        || shipJump
                        || shipGeo || shipGrav || shipMine || shipPlot || shipGoods
                        || shipRefuel || shipRun || shipBootstrap || shipWait;
                    if (!shipGoal)
                    {
                        plotting = false;
                        plot = false;
                        selectedIssueOrderType = IssueOrderType.MoveTo;
                    }
                }
                else if (plotting
                    || (selectedIssueOrderType == IssueOrderType.Bootstrap && !BootstrapFleet)
                    || (selectedIssueOrderType == IssueOrderType.Jump && selectedFleet?.AnyShipCanJump != true)
                    || selectedIssueOrderType == IssueOrderType.LoadGoods
                    || selectedIssueOrderType == IssueOrderType.UnloadGoods
                    || selectedIssueOrderType == IssueOrderType.PlotWarpTo
                    || selectedIssueOrderType == IssueOrderType.PlotCircularise
                    || selectedIssueOrderType == IssueOrderType.PlotChangeAltitude
                    || selectedIssueOrderType == IssueOrderType.PlotMatchOrbit
                    || selectedIssueOrderType == IssueOrderType.PlotTow)
                {
                    plotting = false;
                    plot = false;
                    selectedIssueOrderType = IssueOrderType.MoveTo;
                }

                // Mirror the old EntityFilter.Friendly | EntityFilter.Neutral read: hostiles aren't targets. A detected doom body is,
                // though the projector reports it Hostile (it has no owner faction), so the player can fly to it.
                var candidates = system.Entities.Where(e => (e.Relation != OwnerRelation.Hostile || e.HasView<DoomBodyView>())
                    && e.GetView<ContactView>() is not { IsGhost: true });

                if (!plot && !BandOpen(selectedBand))
                {
                    PlainText.Wrapped(SpanLine());
                    ImGui.EndChild();
                    return;
                }

                bool bandWell = selectedBand != OrderBand.Ship;
                bool bandSystem = selectedBand == OrderBand.System;
                string bandSpan = BandSpanLabel(selectedBand);

                switch(selectedIssueOrderType)
                {
                    case IssueOrderType.MoveTo:
                    {
                        int? previewShip = orderShip?.Id ?? selectedFleet?.FlagshipId;
                        if (plot)
                            ImGui.TextWrapped("Queues a one-shot plot. The ship will not rethink it.");
                        DisplayTargetTree(candidates,
                            e => e.HasView<BodyView>() && e.HasView<PositionView>(),
                            "movement-button",
                            _ => { },
                            starTargetsSystem: false,
                            select: SelectTrip,
                            selectOnClick: true,
                            hint: e => MoveHint(previewShip, e, system),
                            selectedId: tripTargetId >= 0 ? tripTargetId : null);
                        DisplayTrip(galaxy, previewShip, commanded.Value, plot, system);
                        break;
                    }
                    case IssueOrderType.PlotWarpTo:
                        ImGui.TextWrapped("Warp to the body and circularise. Same drop-in as a captain's Move to.");
                        DisplayTargetTree(candidates,
                            e => e.HasView<BodyView>() && e.HasView<PositionView>(),
                            "warp-to-button",
                            id => SubmitFleetCommand(new WarpToBodyCommand(commanded.Value, id)),
                            starTargetsSystem: false);
                        break;
                    case IssueOrderType.PlotCircularise:
                        ImGui.TextWrapped("Circularise around the current parent at the current radius.");
                        if (ImGui.Button("Queue circularise"))
                            SubmitFleetCommand(new CirculariseCommand(commanded.Value));
                        break;
                    case IssueOrderType.PlotChangeAltitude:
                        DisplayChangeAltitude(galaxy, commanded.Value);
                        break;
                    case IssueOrderType.PlotMatchOrbit:
                        ImGui.TextWrapped("Rendezvous onto this body's orbit around the shared parent.");
                        DisplayTargetTree(candidates,
                            e => e.HasView<BodyView>() && e.HasView<PositionView>(),
                            "match-orbit-button",
                            id => SubmitFleetCommand(new MatchOrbitCommand(commanded.Value, id)),
                            starTargetsSystem: false);
                        break;
                    case IssueOrderType.PlotTow:
                        if (system.GetEntity(commanded.Value)?.GetView<TowView>() is { TowingEntityId: not null } tow)
                        {
                            PlainText.Wrapped(TowUi.Status(tow)! + ". " + TowUi.ReleaseTip);
                            if (ImGui.Button("Release now"))
                                SubmitFleetCommand(new ReleaseTowCommand(commanded.Value));
                            ImGui.SameLine();
                            if (ImGui.Button("Release after queued moves"))
                                SubmitFleetCommand(new ReleaseTowCommand(commanded.Value) { AfterOrders = true });
                            break;
                        }
                        ImGui.TextWrapped("Goes alongside one of our ships or stations, or a wreck, and takes it in tow. Moves queued after this carry both.");
                        DisplayTargetTree(candidates,
                            e => e.Id != commanded.Value && TowUi.IsTowable(e),
                            "tow-button",
                            id => SubmitFleetCommand(new TowShipCommand(commanded.Value, id)),
                            starTargetsSystem: false);
                        break;
                    case IssueOrderType.GeoSurvey:
                        if (plot && !geoPlotList)
                            DisplayPlotSurveyHere(galaxy, commanded.Value, geo: true);
                        else
                        {
                            if (plot)
                                ImGui.TextWrapped("Plots the trip to the body and the survey there. The queue does not replan.");
                            if (GeoSurveyUi.TierNote(candidates.Select(e => e.GetView<GeoSurveyView>())) is { } tierNote)
                            {
                                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                                PlainText.Wrapped(tierNote);
                                ImGui.PopStyleColor();
                            }
                            DisplayTargetTree(candidates,
                                e => GeoSurveyUi.NeedsShipSurvey(e.GetView<GeoSurveyView>()),
                                "geosurvey-button",
                                id => SubmitFleetCommand(new GeoSurveyCommand(commanded.Value, id)),
                                starTargetsSystem: bandWell,
                                keepParentWhenChildrenRemain: bandWell,
                                markDone: e => GeoSurveyUi.DoneAtShipCap(e.GetView<GeoSurveyView>()),
                                spanLabel: bandSpan);
                        }
                        break;
                    case IssueOrderType.GravSurvey:
                        if (plot)
                            DisplayPlotSurveyHere(galaxy, commanded.Value, geo: false);
                        else
                            DisplayTargetTree(candidates,
                                e => e.GetView<GravSurveyView>() is { IsSurveyComplete: false },
                                "gravsurvey-button",
                                id => SubmitFleetCommand(new GravSurveyCommand(commanded.Value, id)),
                                starTargetsSystem: bandWell,
                                keepParentWhenChildrenRemain: bandWell,
                                markDone: e => e.GetView<GravSurveyView>()?.IsSurveyComplete == true,
                                spanLabel: bandSpan);
                        break;
                    case IssueOrderType.MineAsteroids:
                        ImGui.TextWrapped("Mine surveyed asteroids in this system. The ship fills its hold, then unloads at the nearest colony that can take the ore.");
                        if (ImGui.Button("Mine asteroids"))
                            SubmitFleetCommand(new MineAsteroidsCommand(commanded.Value));
                        break;
                    case IssueOrderType.Jump:
                        if (orderShip != null)
                        {
                            foreach (var row in JumpDriveSnapshotStats.ForShip(orderShip))
                            {
                                if (row.Short)
                                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
                                ImGui.TextUnformatted(row.Label + ": " + row.Value);
                                if (row.Short)
                                    ImGui.PopStyleColor();
                                if (ImGui.IsItemHovered())
                                    PlainText.Tooltip(row.Tooltip);
                            }
                        }
                        string? chargingNote = orderShip != null ? JumpDriveGate.Note(orderShip)
                            : selectedFleet != null ? JumpDriveGate.Note(selectedFleet) : null;
                        if (chargingNote != null)
                            PlainText.Wrapped(chargingNote);
                        // The server only projects a JumpPointView once this faction has discovered it.
                        DisplayTargetTree(candidates,
                            e => e.HasView<JumpPointView>(),
                            "jump-gate-button",
                            id => SubmitFleetCommand(new JumpCommand(commanded.Value, id)),
                            starTargetsSystem: false);
                        break;
                    case IssueOrderType.RefuelAt:
                        if (plot)
                        {
                            DisplayRefuelHere(galaxy, candidates, commanded.Value);
                            break;
                        }
                        DisplayTargetTree(candidates,
                            e => e.Kind == BodyKind.Colony && e.HasView<CargoStorageView>(),
                            "refuelAt-button",
                            id => SubmitFleetCommand(new RefuelAtCommand(commanded.Value, id)),
                            starTargetsSystem: false);
                        break;
                    case IssueOrderType.Trade:
                        if (orderShip != null)
                            DisplayFreightPairs(galaxy, candidates, trade: true);
                        else if (selectedFleet != null)
                            DisplayFleetTrade(galaxy, candidates);
                        break;
                    case IssueOrderType.Haul:
                    case IssueOrderType.HaulContract:
                        DisplayFreightPairs(galaxy, candidates, trade: false);
                        break;
                    case IssueOrderType.Passengers:
                        DisplayPassengers(galaxy, candidates);
                        break;
                    case IssueOrderType.MoveGoods:
                        DisplayMoveGoods(galaxy, candidates, commanded.Value, plot ? null : selectedBand);
                        break;
                    case IssueOrderType.Bootstrap:
                        if (BootstrapShip)
                            DisplayBootstrap(galaxy, candidates, orderShip!, selectedBand);
                        else if (BootstrapFleet)
                            DisplayBootstrapFleet(galaxy, candidates, selectedFleet!, selectedBand);
                        break;
                    case IssueOrderType.LoadGoods:
                        DisplayLoadGoods(galaxy, candidates, commanded.Value);
                        break;
                    case IssueOrderType.UnloadGoods:
                        DisplayUnloadGoods(galaxy, candidates, commanded.Value);
                        break;
                    case IssueOrderType.Wait:
                        DisplayWait(galaxy, candidates);
                        break;
                }
            }
            ImGui.EndChild();
        }

        private const string FlagOfficerTip = "The Flag Officer runs fleet goals. Any navy rank may sit; below rank 6 the reach stops at Well, below rank 8 at System.";

        /// <summary>The fleet's Flag Officer seat, right-aligned from <paramref name="top"/>. Ship captains are seated on their own ships.</summary>
        private void DisplayFlagOfficerSeat(IClientGalaxy galaxy, CommandView command, float top)
        {
            // The command view has no portrait or rank title, so those come from the roster.
            var officer = command.FlagOfficerId is int officerId ? galaxy.Commanders.FirstOrDefault(c => c.Id == officerId) : null;
            bool empty = command.FlagOfficerId == null;
            string label = "Flag Officer";
            string text;
            string tip;
            if (command.FlagHolderId == null)
            {
                text = "No Flag Bridge";
                tip = "This fleet has no seat for a Flag Officer. Fit a Command Room with a rated Flag Deck on its flagship or on its headquarters ship or station.";
            }
            else
            {
                string name = command.FlagOfficerName ?? "Unknown";
                text = empty ? "Seat a Flag Officer" : string.IsNullOrEmpty(officer?.RankName) ? name : officer.RankName + " " + name;
                tip = FlagOfficerTip;
                if (!empty)
                    tip = name + " (rank " + (officer?.Rank ?? command.FlagOfficerRank) + ") sits on " + (command.FlagHolderName ?? "#" + command.FlagHolderId) + ".\n" + tip;
                if (!command.FlagWorking)
                {
                    label = "Flag Officer · bridge disabled";
                    tip = "The Flag Bridge is disabled: its Flag Officer cannot run the fleet until it works again.\n" + tip;
                }
            }

            ImGui.SameLine();
            Kit.RightAlign(MathF.Max(SeatWidth(text), 44 + 10 + Kit.Measure(label, Kit.SmallPx).X));
            ImGui.SetCursorPosY(top);
            var portrait = officer != null ? PortraitIdentity.Of(officer) : default;
            if (!portrait.IsEmpty)
                PortraitRenderer.For(_uiState).Draw(portrait, 44f);
            else
                Kit.Avatar(command.FlagOfficerName ?? "", command.FlagHolderId == null ? Kit.Faint : Kit.Warning, 44, empty);
            ImGui.SameLine(0, 10);
            ImGui.BeginGroup();
            Kit.Small(label, command.FlagHolderId != null && !command.FlagWorking ? Kit.Warning : Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 2);
            if (Kit.Button(text + "###flag-seat", empty && command.FlagWorking ? Kit.Tone.Primary : Kit.Tone.Secondary, Kit.Glyph.Person,
                    height: 26, enabled: command.FlagHolderId != null, px: Kit.SmallPx + 1))
                flagChooserHolderId = command.FlagHolderId;
            Kit.Tip(tip);
            ImGui.EndGroup();
        }

        private void DisplayCaptainButton(int shipId, string label, string tooltip, ShipSnapshot ship)
        {
            var portrait = PortraitIdentity.Commander(ship);
            bool empty = label is "None" or "-";
            if (portrait.IsEmpty || empty)
                Kit.Avatar("", Kit.Warning, 44, empty: true);
            else
                PortraitRenderer.For(_uiState).Draw(portrait, 44f);
            ImGui.SameLine(0, 10);
            ImGui.BeginGroup();
            Kit.Small("Captain", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 2);
            string? refusal = CrewRules.AssignCaptainRefusal(ship);
            string text = empty ? "Seat a captain" : label;
            if (Kit.Button(text + "###captain-" + shipId, empty ? Kit.Tone.Primary : Kit.Tone.Secondary, Kit.Glyph.Person,
                    height: 26, enabled: refusal == null, px: Kit.SmallPx + 1))
                captainChooserShipId = shipId;
            Kit.Tip(refusal ?? tooltip);
            TutorialHighlight.Item("captain-seat", shipId);
            ImGui.EndGroup();
        }

        private void DisplayCaptainChooser(IClientGalaxy galaxy)
        {
            if (captainChooserShipId is not int shipId)
                return;

            var ship = FindShip(galaxy, shipId);
            if (ship == null || CrewRules.AssignCaptainRefusal(ship) != null)
            {
                captainChooserShipId = null;
                return;
            }

            var navy = galaxy.Commanders
                .Where(commander => commander.Kind == CommanderKind.Navy)
                .OrderBy(commander => commander.Name, StringComparer.Ordinal)
                .ToList();
            int current = ship.CommanderId ?? -1;
            string post = string.IsNullOrEmpty(ship.Name) ? "Captain" : "Captain of " + ship.Name;
            PersonAssignmentWindow.GetInstance().Present(
                "Assign Captain",
                post,
                () => navy,
                current,
                selected => SubmitFleetCommand(new AssignCaptainCommand(shipId, selected)),
                () => SubmitFleetCommand(new AssignCaptainCommand(shipId, -1)),
                () => captainChooserShipId = null,
                OfficerRow);
        }

        private static string OfficerRow(CommanderSnapshot person)
        {
            string rank = string.IsNullOrEmpty(person.RankName) ? "" : person.RankName + " ";
            string post = string.IsNullOrEmpty(person.AssignmentName) ? "" : ", " + person.AssignmentName;
            return rank + person.Name + post;
        }

        private string SubjectSpanLabel()
        {
            if(orderShip != null && !string.IsNullOrEmpty(orderShip.CommandSpan))
                return orderShip.CommandSpan;
            if(selectedFleet != null && !string.IsNullOrEmpty(selectedFleet.CommandSpan))
                return selectedFleet.CommandSpan;
            return CommandSpanLabels.Body;
        }

        // The span line plus what to change to open this band, when the ship can name it.
        private string BandFix(OrderBand band)
        {
            string fix = orderShip == null ? "" : band == OrderBand.System ? orderShip.ReachFixSystem : band == OrderBand.Well ? orderShip.ReachFixWell : "";
            return string.IsNullOrEmpty(fix) ? SpanLine() : SpanLine() + "\n" + fix;
        }

        private string SpanLine()
        {
            if(orderShip != null && !string.IsNullOrEmpty(orderShip.SpanLine))
                return orderShip.SpanLine;
            if(selectedFleet != null && !string.IsNullOrEmpty(selectedFleet.SpanLine))
                return selectedFleet.SpanLine;
            return "Body. This bridge covers this ship. No officer is seated.";
        }

        static int SpanRank(string label)
        {
            if(label == CommandSpanLabels.Well)
                return 1;
            if(label == CommandSpanLabels.System || label == CommandSpanLabels.Neighbor)
                return 2;
            return 0;
        }

        bool BandOpen(OrderBand band) => SpanRank(SubjectSpanLabel()) >= (int)band;

        static string BandSpanLabel(OrderBand band) => band switch
        {
            OrderBand.Well => CommandSpanLabels.Well,
            OrderBand.System => CommandSpanLabels.System,
            _ => CommandSpanLabels.Body,
        };

        static string FreightSentence(OrderBand band) => band switch
        {
            OrderBand.Well => "Haul any two colonies in this star system.",
            OrderBand.System => "One end may sit in a system one jump away.",
            _ => "Haul two bodies in this well.",
        };

        private IReadOnlyList<string> LogisticsIds()
        {
            if(orderShip?.LogisticsSystemIds is { Count: > 1 } shipIds)
                return shipIds;
            if(selectedFleet?.LogisticsSystemIds is { Count: > 1 } fleetIds)
                return fleetIds;
            return Array.Empty<string>();
        }

        private IEnumerable<EntitySnapshot> LogisticsCandidates(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> here)
        {
            var ids = LogisticsIds();
            if(ids.Count <= 1)
                return here;

            var list = new List<EntitySnapshot>();
            var seen = new HashSet<int>();
            foreach(var id in ids)
            {
                var system = galaxy.GetSystem(id);
                if(system == null)
                    continue;
                foreach(var entity in system.Entities)
                {
                    if(entity.Relation == OwnerRelation.Hostile || !seen.Add(entity.Id))
                        continue;
                    list.Add(entity);
                }
            }
            return list.Count > 0 ? list : here;
        }

        private void DisplayCommandLine()
        {
            Kit.Small(SpanLine(), Kit.Muted);
            ImGui.Separator();
        }

        private static string NameOf(EntitySnapshot entity) => entity.GetView<NameView>()?.Name ?? "";

        private static int? ParentIdOf(EntitySnapshot body) => MoveTargetHints.ParentId(body);

        /// <summary>
        /// One row in the order tree. Bands are not entities: they only fold asteroids that orbit a star.
        /// </summary>
        internal sealed class OrderTreeNode
        {
            public EntitySnapshot? Entity;
            public int Id;
            public int StarId;
            public bool IsBand;
            public string Label = "";
            /// <summary>Orbital slot in km for a band. Entity rows compute their slot when sorted.</summary>
            public double SortKey;
        }

        private void DisplayChangeAltitude(IClientGalaxy galaxy, int shipId)
        {
            ImGui.TextWrapped("Hohmann to a circular orbit around the current parent. Circularise first if the leftover is eccentric.");
            var entity = SubjectEntity(galaxy);
            var system = galaxy.GetSystem(SubjectSystemId() ?? "");
            var parent = entity != null && system != null ? entity.GetSoiParent(system) : null;
            if (plotAltitudeM <= 0 && parent != null)
                plotAltitudeM = parent.LowOrbitRadiusM();
            float km = (float)(plotAltitudeM / 1000.0);
            if (ImGui.InputFloat("Orbit radius (km)", ref km))
                plotAltitudeM = km * 1000.0;
            if (parent != null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Low orbit"))
                    plotAltitudeM = parent.LowOrbitRadiusM();
            }
            if (ImGui.Button("Queue change altitude") && plotAltitudeM > 0)
                SubmitFleetCommand(new ChangeAltitudeCommand(shipId, plotAltitudeM));
        }

        /// <summary>
        /// Star at the root, then targets nested by orbit. Siblings are ordered by distance from
        /// their sun. Asteroids that orbit a star fold into one branch per gap between that star's
        /// planets. The star is a button only for orders that use it as a whole-system anchor,
        /// and only when the flagship bridge covers the system. Parentless targets (grav rings,
        /// jump points) hang under the nearest star. When <paramref name="keepParentWhenChildrenRemain"/>
        /// is set, a finished body stays in the tree while anything under it is still a target,
        /// and stays a button when the flagship bridge covers that well or the whole system.
        /// </summary>
        private void DisplayTargetTree(
            IEnumerable<EntitySnapshot> candidates,
            Func<EntitySnapshot, bool> isTarget,
            string buttonPrefix,
            Action<int> submit,
            bool starTargetsSystem,
            bool keepParentWhenChildrenRemain = false,
            Func<EntitySnapshot, bool>? markDone = null,
            int? selectedId = null,
            string? spanLabel = null,
            Func<EntitySnapshot, string?>? blocked = null,
            Action<int>? select = null,
            bool selectOnClick = false,
            Func<EntitySnapshot, string?>? hint = null)
        {
            string span = spanLabel ?? SubjectSpanLabel();
            var byId = new Dictionary<int, EntitySnapshot>();
            foreach(var entity in candidates)
                byId[entity.Id] = entity;

            targetSearch.TryGetValue(buttonPrefix, out var typed);
            typed ??= "";
            ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X));
            if (ImGui.InputTextWithHint("##target-search-" + buttonPrefix, "Search targets", ref typed, 64))
                targetSearch[buttonPrefix] = typed;
            string search = typed.Trim();

            var included = new Dictionary<int, EntitySnapshot>();
            foreach(var entity in byId.Values)
            {
                bool hit = search.Length == 0 || NameOf(entity).Contains(search, StringComparison.CurrentCultureIgnoreCase);
                if((entity.Kind == BodyKind.Star && search.Length == 0) || (isTarget(entity) && hit))
                    IncludeWithAncestors(entity, byId, included);
            }

            var stars = new List<EntitySnapshot>();
            foreach(var entity in included.Values)
            {
                if(entity.Kind == BodyKind.Star)
                    stars.Add(entity);
            }

            var entityChildren = new Dictionary<int, List<EntitySnapshot>>();
            var parentOf = new Dictionary<int, int>();
            var rootEntities = new List<EntitySnapshot>();
            foreach(var entity in included.Values)
            {
                int? parentId = ParentIdOf(entity);
                if(parentId is int pid && pid != entity.Id && included.ContainsKey(pid))
                {
                    AddTreeChild(entityChildren, parentOf, pid, entity);
                }
                else if(parentId is null && entity.Kind != BodyKind.Star && stars.Count > 0)
                {
                    var star = NearestStar(entity, stars);
                    AddTreeChild(entityChildren, parentOf, star.Id, entity);
                }
                else
                {
                    rootEntities.Add(entity);
                }
            }

            var children = new Dictionary<int, List<OrderTreeNode>>();
            foreach(var pair in entityChildren)
            {
                var nodes = new List<OrderTreeNode>(pair.Value.Count);
                foreach(var entity in pair.Value)
                    nodes.Add(new OrderTreeNode { Entity = entity, Id = entity.Id });
                children[pair.Key] = nodes;
            }

            var roots = new List<OrderTreeNode>(rootEntities.Count);
            foreach(var entity in rootEntities)
                roots.Add(new OrderTreeNode { Entity = entity, Id = entity.Id });

            FoldAsteroidBands(children, parentOf, stars);

            var coversWork = new HashSet<int>();
            if(keepParentWhenChildrenRemain)
            {
                foreach(var entity in included.Values)
                {
                    if(!isTarget(entity))
                        continue;
                    var current = entity.Id;
                    while(parentOf.TryGetValue(current, out var parent))
                    {
                        if(!coversWork.Add(parent))
                            break;
                        current = parent;
                    }
                }
            }

            foreach(var root in SortNodes(roots, stars, null))
                DisplayTargetNode(root, children, stars, isTarget, coversWork, buttonPrefix, submit, starTargetsSystem, markDone, selectedId, span, blocked, select, selectOnClick, hint);
        }

        private bool Searching(string buttonPrefix)
            => targetSearch.TryGetValue(buttonPrefix, out var typed) && typed.Trim().Length > 0;

        private static void AddTreeChild(Dictionary<int, List<EntitySnapshot>> children, Dictionary<int, int> parentOf, int parentId, EntitySnapshot child)
        {
            if(!children.TryGetValue(parentId, out var list))
            {
                list = new List<EntitySnapshot>();
                children[parentId] = list;
            }
            list.Add(child);
            parentOf[child.Id] = parentId;
        }

        /// <summary>
        /// Pull asteroids that orbit a star out of that star's child list and into one closed
        /// branch per gap between its planets. A gap with a single asteroid stays a normal row.
        /// Membership uses semi-major axis, so a rock does not change branch as it orbits.
        /// A detected doom body is never folded: it stays a row under its star, beside the planets.
        /// </summary>
        internal static void FoldAsteroidBands(
            Dictionary<int, List<OrderTreeNode>> children,
            Dictionary<int, int> parentOf,
            List<EntitySnapshot> stars)
        {
            foreach(var star in stars)
            {
                if(!children.TryGetValue(star.Id, out var kids) || kids.Count == 0)
                    continue;

                var asteroids = new List<OrderTreeNode>();
                var rest = new List<OrderTreeNode>();
                foreach(var kid in kids)
                {
                    if(kid.Entity?.Kind == BodyKind.Asteroid && !kid.Entity.HasView<DoomBodyView>())
                        asteroids.Add(kid);
                    else
                        rest.Add(kid);
                }
                if(asteroids.Count < 2)
                    continue;

                var planets = new List<(OrderTreeNode node, double slot)>();
                foreach(var kid in rest)
                {
                    if(kid.Entity?.Kind == BodyKind.Planet)
                        planets.Add((kid, OrbitSlotKm(kid.Entity, star)));
                }
                planets.Sort((a, b) => a.slot.CompareTo(b.slot));

                var groups = new Dictionary<int, List<OrderTreeNode>>();
                foreach(var rock in asteroids)
                {
                    int gap = GapIndex(OrbitSlotKm(rock.Entity!, star), planets);
                    if(!groups.TryGetValue(gap, out var group))
                    {
                        group = new List<OrderTreeNode>();
                        groups[gap] = group;
                    }
                    group.Add(rock);
                }

                var folded = new List<OrderTreeNode>(rest);
                foreach(var pair in groups)
                {
                    var members = pair.Value;
                    if(members.Count < 2)
                    {
                        folded.AddRange(members);
                        continue;
                    }

                    var band = new OrderTreeNode
                    {
                        Id = BandId(star.Id, pair.Key),
                        IsBand = true,
                        StarId = star.Id,
                        Label = BandLabel(pair.Key, planets, members.Count),
                        SortKey = MedianSlotKm(members, star),
                    };
                    folded.Add(band);
                    children[band.Id] = members;
                    parentOf[band.Id] = star.Id;
                    foreach(var member in members)
                        parentOf[member.Id] = band.Id;
                }
                children[star.Id] = folded;
            }
        }

        private static int GapIndex(double slotKm, List<(OrderTreeNode node, double slot)> planets)
        {
            for(int i = 0; i < planets.Count; i++)
            {
                if(slotKm < planets[i].slot)
                    return i;
            }
            return planets.Count;
        }

        private static string BandLabel(int gap, List<(OrderTreeNode node, double slot)> planets, int count)
        {
            string name;
            if(planets.Count == 0)
                name = "Asteroids";
            else if(gap <= 0)
                name = "Inside " + DisplayName(planets[0].node.Entity!);
            else if(gap >= planets.Count)
                name = "Beyond " + DisplayName(planets[planets.Count - 1].node.Entity!);
            else
                name = DisplayName(planets[gap - 1].node.Entity!) + " – " + DisplayName(planets[gap].node.Entity!);
            return name + " (" + count + ")";
        }

        private static string DisplayName(EntitySnapshot entity)
        {
            string name = NameOf(entity);
            return name.Length == 0 ? "Unknown" : name;
        }

        private static double MedianSlotKm(List<OrderTreeNode> members, EntitySnapshot star)
        {
            var slots = new List<double>(members.Count);
            foreach(var member in members)
                slots.Add(OrbitSlotKm(member.Entity!, star));
            slots.Sort();
            return slots[slots.Count / 2];
        }

        /// <summary>Negative, stable for a star and gap. Entity ids start at 0.</summary>
        private static int BandId(int starId, int gap)
        {
            long packed = ((long)starId + 1L) * 1024L + gap + 1L;
            if(packed > int.MaxValue)
                packed = packed % int.MaxValue + 1L;
            return (int)-packed;
        }

        /// <summary>
        /// Semi-major axis when the body orbits this star. Otherwise its current distance.
        /// </summary>
        private static double OrbitSlotKm(EntitySnapshot entity, EntitySnapshot star)
        {
            if(entity.GetView<OrbitView>() is { } orbit
                && orbit.ParentId == star.Id
                && orbit.SemiMajorAxisKm > 0)
                return orbit.SemiMajorAxisKm;

            if(entity.GetView<PositionView>() is { } pos
                && star.GetView<PositionView>() is { } starPos)
                return Math.Sqrt(DistanceSquared(pos.AbsolutePosition, starPos.AbsolutePosition)) / 1000.0;

            return double.MaxValue;
        }

        private static void IncludeWithAncestors(EntitySnapshot entity, Dictionary<int, EntitySnapshot> byId, Dictionary<int, EntitySnapshot> included)
        {
            var current = entity;
            for(int guard = 0; guard < 32 && included.TryAdd(current.Id, current); guard++)
            {
                if(ParentIdOf(current) is not int parentId || parentId == current.Id)
                    break;
                if(!byId.TryGetValue(parentId, out var parent) || !IsOrbitalBody(parent))
                    break;
                current = parent;
            }
        }

        private static bool IsOrbitalBody(EntitySnapshot entity)
            => entity.Kind is BodyKind.Star or BodyKind.Planet or BodyKind.DwarfPlanet
                or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet;

        private static EntitySnapshot NearestStar(EntitySnapshot entity, List<EntitySnapshot> stars)
        {
            if(stars.Count == 1 || entity.GetView<PositionView>() is not { } pos)
                return stars[0];

            var best = stars[0];
            double bestDistance = double.MaxValue;
            foreach(var star in stars)
            {
                if(star.Id == entity.Id || star.GetView<PositionView>() is not { } starPos)
                    continue;
                double distance = DistanceSquared(pos.AbsolutePosition, starPos.AbsolutePosition);
                if(distance < bestDistance)
                {
                    bestDistance = distance;
                    best = star;
                }
            }
            return best;
        }

        private static double DistanceFromSun(EntitySnapshot entity, List<EntitySnapshot> stars)
        {
            if(entity.GetView<PositionView>() is not { } pos)
                return entity.Kind == BodyKind.Star ? 0 : double.MaxValue;

            double best = double.MaxValue;
            bool found = false;
            foreach(var star in stars)
            {
                if(star.Id == entity.Id || star.GetView<PositionView>() is not { } starPos)
                    continue;
                double distance = DistanceSquared(pos.AbsolutePosition, starPos.AbsolutePosition);
                if(distance < best)
                {
                    best = distance;
                    found = true;
                }
            }
            if(found)
                return best;
            return entity.Kind == BodyKind.Star
                ? 0
                : DistanceSquared(pos.AbsolutePosition, default);
        }

        private static double DistanceSquared(Vec3 a, Vec3 b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            double dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        private static List<OrderTreeNode> SortNodes(List<OrderTreeNode> nodes, List<EntitySnapshot> stars, EntitySnapshot? aroundStar)
            => nodes
                .OrderBy(n => n.Entity?.Kind == BodyKind.Star ? 0 : 1)
                .ThenBy(n => n.IsBand
                    ? n.SortKey
                    : aroundStar != null
                        ? OrbitSlotKm(n.Entity!, aroundStar)
                        : DistanceFromSun(n.Entity!, stars))
                .ThenBy(n => n.IsBand ? n.Label : NameOf(n.Entity!), StringComparer.Ordinal)
                .ToList();

        private void DisplayTargetNode(
            OrderTreeNode node,
            Dictionary<int, List<OrderTreeNode>> children,
            List<EntitySnapshot> stars,
            Func<EntitySnapshot, bool> isTarget,
            HashSet<int> coversWork,
            string buttonPrefix,
            Action<int> submit,
            bool starTargetsSystem,
            Func<EntitySnapshot, bool>? markDone,
            int? selectedId,
            string span,
            Func<EntitySnapshot, string?>? blocked = null,
            Action<int>? select = null,
            bool selectOnClick = false,
            Func<EntitySnapshot, string?>? hint = null)
        {
            // Refuel, load, and unload nest the colony under its planet. That planet starts closed,
            // which hides the only button. Keep the path open so the colony stays on screen.
            bool revealColony = buttonPrefix is "refuel-from" or "load-from" or "unload-to";
            if(node.IsBand)
            {
                if(revealColony || Searching(buttonPrefix))
                    ImGui.SetNextItemOpen(true, ImGuiCond.Always);
                bool bandOpen = ImGui.TreeNodeEx($"{node.Label}###{buttonPrefix}-band-{node.Id}");
                if(bandOpen)
                {
                    if(children.TryGetValue(node.Id, out var bandKids))
                    {
                        EntitySnapshot? star = null;
                        foreach(var candidate in stars)
                        {
                            if(candidate.Id == node.StarId)
                            {
                                star = candidate;
                                break;
                            }
                        }
                        foreach(var child in SortNodes(bandKids, stars, star))
                            DisplayTargetNode(child, children, stars, isTarget, coversWork, buttonPrefix, submit, starTargetsSystem, markDone, selectedId, span, blocked, select, selectOnClick, hint);
                    }
                    ImGui.TreePop();
                }
                return;
            }

            EntitySnapshot entity = node.Entity!;
            List<OrderTreeNode>? childList = null;
            if(children.TryGetValue(node.Id, out var found) && found.Count > 0)
                childList = found;

            // A finished body stays in the tree while work remains under it. It is a button only
            // when this bridge includes those bodies: Well is the body's own children, System is
            // everything under it. Body span surveys the clicked body alone, which is already done.
            bool systemSpan = span == CommandSpanLabels.System || span == CommandSpanLabels.Neighbor;
            bool reachesChildren = systemSpan || span == CommandSpanLabels.Well;
            bool starClickable = entity.Kind == BodyKind.Star && starTargetsSystem && systemSpan;
            bool childWork = coversWork.Contains(entity.Id);
            bool showDone = childWork && !isTarget(entity) && markDone != null && markDone(entity);
            string? block = blocked?.Invoke(entity);
            bool clickable = block == null && (starClickable || (entity.Kind != BodyKind.Star && (isTarget(entity) || (showDone && reachesChildren))));

            // Planets start open so their moons are in view; a search opens the whole path to each match.
            var flags = ImGuiTreeNodeFlags.OpenOnArrow;
            if(entity.Kind is BodyKind.Star or BodyKind.Planet or BodyKind.DwarfPlanet || showDone)
                flags |= ImGuiTreeNodeFlags.DefaultOpen;
            if(childList == null)
                flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
            if(revealColony || Searching(buttonPrefix))
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);

            bool open = ImGui.TreeNodeEx($"##{buttonPrefix}-node-{entity.Id}", flags);
            if (TutorialHighlight.On)
                TutorialHighlight.Item(buttonPrefix + "-node", entity.Id);
            ImGui.SameLine();
            string name = DisplayName(entity);
            string doneTooltip = systemSpan
                ? "This body is surveyed. Unsurveyed bodies under it are still included."
                : "This body is surveyed. Unsurveyed bodies in its well are still included.";
            string? autoRefusal = CrewRules.OrderRefusal(orderShip);
            if(clickable)
            {
                int colors = 0;
                if(showDone)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.28f, 0.34f, 1f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.30f, 0.40f, 0.48f, 1f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.18f, 0.32f, 0.42f, 1f));
                    colors = 3;
                }
                else if(selectedId == node.Id)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, Styles.HighlightColor);
                    colors = 1;
                }
                bool pressed = autoRefusal != null
                    ? CrewBars.GatedSmallButton($"{name}###{buttonPrefix}-{node.Id}", autoRefusal)
                    : ImGui.SmallButton($"{name}###{buttonPrefix}-{node.Id}");
                if (TutorialHighlight.On)
                    TutorialHighlight.Item(buttonPrefix, node.Id);
                if(pressed)
                {
                    if(selectOnClick)
                        select?.Invoke(node.Id);
                    else
                        submit(node.Id);
                }
                if(showDone && ImGui.IsItemHovered())
                    PlainText.Tooltip(doneTooltip);
                if(colors > 0)
                    ImGui.PopStyleColor(colors);
                if(showDone)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.Text("surveyed");
                    ImGui.PopStyleColor();
                    if(ImGui.IsItemHovered())
                        PlainText.Tooltip(doneTooltip);
                }
            }
            else
            {
                PlainText.Disabled(name);
                bool nameHovered = ImGui.IsItemHovered();
                if(!string.IsNullOrEmpty(block))
                {
                    bool breaks = block.Contains('\n');
                    if(!breaks)
                        ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                    if(breaks)
                        PlainText.Wrapped(block);
                    else
                        ImGui.TextUnformatted(block);
                    ImGui.PopStyleColor();
                }
                else if(showDone)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.Text("surveyed");
                    ImGui.PopStyleColor();
                    if(nameHovered || ImGui.IsItemHovered())
                        ImGui.SetTooltip("This body is surveyed. This bridge only covers the body you click, so pick an unsurveyed body under it.");
                }
                else if(nameHovered)
                    PlainText.Tooltip(SpanLine());
            }

            string? tag = hint?.Invoke(entity);
            if(!string.IsNullOrEmpty(tag))
            {
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(tag);
                ImGui.PopStyleColor();
            }

            if(childList != null && open)
            {
                EntitySnapshot? around = entity.Kind == BodyKind.Star ? entity : null;
                foreach(var child in SortNodes(childList, stars, around))
                    DisplayTargetNode(child, children, stars, isTarget, coversWork, buttonPrefix, submit, starTargetsSystem, markDone, selectedId, span, blocked, select, selectOnClick, hint);
                ImGui.TreePop();
            }
        }

        private void DisplayMoveGoods(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, int commandedId, OrderBand? band)
        {
            ImGui.TextWrapped("One trip. Goods that do not fit stay behind.");
            bool widen = band == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, candidates) : candidates;
            var colonies = OwnedWarehouses(pool);
            if(colonies.Count == 0)
            {
                ImGui.Text("No owned colonies with a warehouse in reach.");
                return;
            }

            var placed = Place(galaxy, pool, widen);
            bool InBand(EntitySnapshot colony, int otherId)
                => band == null || HasPartner(colony, otherId, band.Value, placed);

            if(!colonies.Any(colony => colony.Id == goodsSourceId && InBand(colony, goodsDestId)))
                goodsSourceId = -1;
            if(goodsDestId == goodsSourceId || !colonies.Any(colony => colony.Id == goodsDestId && InBand(colony, goodsSourceId)))
                goodsDestId = -1;

            string? Block(EntitySnapshot colony, int otherId)
                => band != null && OwnedWarehouse(colony) && !InBand(colony, otherId) ? SpanLine() : null;

            DisplayHelpers.Header("From");
            DisplayTargetTree(pool,
                e => OwnedWarehouse(e),
                "goods-from",
                id =>
                {
                    goodsSourceId = id;
                    if(goodsDestId == id)
                        goodsDestId = -1;
                },
                starTargetsSystem: false,
                selectedId: goodsSourceId,
                blocked: e => Block(e, goodsDestId));

            DisplayHelpers.Header("To");
            DisplayTargetTree(pool,
                e => e.Id != goodsSourceId && OwnedWarehouse(e),
                "goods-to",
                id => goodsDestId = id,
                starTargetsSystem: false,
                selectedId: goodsDestId,
                blocked: e => Block(e, goodsSourceId));

            var source = colonies.FirstOrDefault(colony => colony.Id == goodsSourceId);
            var dest = colonies.FirstOrDefault(colony => colony.Id == goodsDestId);
            if(source == null || dest == null)
                return;

            var piles = Piles(source);
            SyncAmounts(goodsAmounts, ref goodsSeedSource, source.Id, piles);
            DisplayHelpers.Header("Cargo");
            if(piles.Count == 0)
            {
                ImGui.Text("Nothing in the warehouse.");
                return;
            }
            var goodsRows = MoveGoodsCargoUi.Rows(source.GetView<CargoStorageView>());
            DrawPileAmounts("goods", goodsFilter, goodsAmounts, goodsRows, "move");

            // Drop-pod ship orders 1219: the ship (a fleet: its flagship) says which colonies only drop pods reach.
            var hull = SubjectEntity(galaxy);
            if(hull == null && selectedFleet?.FlagshipId is int flagship && SubjectSystemId() is { } systemId)
                hull = galaxy.GetSystem(systemId)?.GetEntity(flagship);
            bool podsOnly = hull?.GetView<CargoStorageView>()?.DropPodsOnlyColonyIds.Contains(dest.Id) == true;
            if(goodsPackDestId != dest.Id)
            {
                goodsPackDestId = dest.Id;
                if(podsOnly)
                    goodsPack = true;
                else if(!goodsPackByHand)
                    goodsPack = false;
            }
            if(podsOnly)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CreateTransferWindow.DropPodColour);
                PlainText.Wrapped(NameOf(dest) + " has no Spaceport and the shuttles cannot reach it: pack in drop pods so the cargo can be dropped.");
                ImGui.PopStyleColor();
            }
            double goodsShell = dest.GetView<CargoStorageView>()?.DropPodShellShare ?? DropPodPacking.ShellShare;
            if(DisplayPackInDropPods(ref goodsPack, goodsAmounts, piles, NameOf(source), goodsShell))
                goodsPackByHand = goodsPack;

            // Move goods cargo picker 1220: what the queued cargo weighs and fills, and what it does to the hull's Δv.
            var totals = MoveGoodsCargoUi.Totals(goodsRows, goodsAmounts, goodsPack, goodsShell);
            DrawCargoTotals(totals, hull, orderShip == null ? "flagship" : "ship");
            DrawGoodsDeltaV(galaxy, totals, hull, source, dest);

            if(!ImGui.Button("Move goods"))
                return;
            var items = Chosen(goodsAmounts, piles);
            if(items.Count == 0)
                return;
            if(orderShip == null)
                SubmitFleetCommand(new FleetMoveGoodsCommand(commandedId, source.Id, dest.Id, items) { PackInDropPods = goodsPack });
            else if(ManualPlot)
                SubmitFleetCommand(new QueueMoveGoodsCommand(commandedId, source.Id, dest.Id, items) { PackInDropPods = goodsPack });
            else
                SubmitFleetCommand(new MoveGoodsCommand(commandedId, source.Id, dest.Id, items) { PackInDropPods = goodsPack });
        }

        /// <summary>
        /// Drop-pod ship orders 1219: the "Pack in drop pods" box for a load from the colony <paramref name="sourceName"/>, and, ticked,
        /// the drop pods, the shell overhead (<paramref name="shellShare"/> of the goods) and the parts for the chosen piles, as Create
        /// Transfer shows them. Returns true when the player clicked it.
        /// </summary>
        static bool DisplayPackInDropPods(ref bool pack, Dictionary<int, int> amounts, List<CargoItemView> piles, string sourceName, double shellShare)
        {
            bool clicked = ImGui.Checkbox("Pack in drop pods", ref pack);
            if(ImGui.IsItemHovered())
                PlainText.Tooltip("Pack the goods loaded from " + sourceName + " into drop pods, to drop onto a colony with no Spaceport.\n"
                    + $"{DropPodPacking.KgPerPod:0} kg to a pod; shells add {shellShare * 100:0}% mass, padding {DropPodPacking.PackingVoidShare * 100:0}% hold space.");
            if(!pack)
                return clicked;

            var lines = new List<string>();
            double goodsKg = 0;
            long pods = 0, shellKg = 0;
            bool others = false;
            foreach(var item in piles)
            {
                if(!amounts.TryGetValue(item.Id, out var asked) || asked <= 0)
                    continue;
                if(!item.CanPack)
                {
                    others = true;
                    continue;
                }
                var (_, units) = DropPodPacking.Packed(asked, item.Units, item.MassPerUnitKg);
                if(units <= 0)
                    continue;
                lines.Add($"{Stringify.Quantity(units)} {item.Name}");
                goodsKg += units * item.MassPerUnitKg;
                pods += DropPodPacking.Pods(units, item.MassPerUnitKg);
                shellKg += DropPodPacking.ShellKg(units, item.MassPerUnitKg, shellShare);
            }
            ImGui.PushStyleColor(ImGuiCol.Text, CreateTransferWindow.DropPodColour);
            if(lines.Count > 0)
                PlainText.Wrapped($"Packed in drop pods: {string.Join(", ", lines)}: {pods} drop {(pods == 1 ? "pod" : "pods")}, "
                    + $"{Stringify.Mass(goodsKg)} of goods + {Stringify.Mass(shellKg)} of pod shells ({100 * shellKg / goodsKg:0} per cent more mass, and more hold space for padding and shells). "
                    + "One way down onto a colony with no Spaceport; it unpacks where it lands.");
            else
                PlainText.Wrapped($"Goods loaded from {sourceName} go aboard packed in drop pods ({DropPodPacking.KgPerPod:0} kg of goods to a pod, "
                    + $"+{shellShare * 100:0} per cent for the shells). Set the amounts above.");
            if(others)
                ImGui.TextWrapped("Colonists and prefab facilities are drop pods already: they go aboard as they are.");
            ImGui.PopStyleColor();
            if(shellKg > 0)
            {
                var (text, tooFew) = MoveGoodsCargoUi.PartsLine(piles, shellKg, sourceName);
                ImGui.PushStyleColor(ImGuiCol.Text, tooFew ? Styles.MediocreColor : CreateTransferWindow.DropPodColour);
                PlainText.Wrapped(text);
                ImGui.PopStyleColor();
            }
            return clicked;
        }

        // Source, destination and crates for one captained ship. The From and To fields are Move goods':
        // the same owned-warehouse trees, the same span blocking. The option lists and checks live in
        // BootstrapPicker so they run without a window.
        private void DisplayBootstrap(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, ShipSnapshot ship, OrderBand band)
        {
            ImGui.TextWrapped("One trip. The ship loads finished crates at the source, flies to the destination and mounts them from its hold with its Construction Bay.");
            bool widen = band == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, candidates) : candidates;
            var colonies = pool.Where(BootstrapPicker.IsPickable).OrderBy(e => NameOf(e), StringComparer.Ordinal).ToList();
            if(colonies.Count == 0)
            {
                ImGui.Text("No owned colonies with a warehouse in reach.");
                return;
            }

            var placed = Place(galaxy, pool, widen);
            bool InBand(EntitySnapshot colony, int otherId) => HasPartner(colony, otherId, band, placed);

            if(!colonies.Any(colony => colony.Id == bootSourceId && InBand(colony, bootDestId)))
                bootSourceId = -1;
            if(bootDestId == bootSourceId || !colonies.Any(colony => colony.Id == bootDestId && InBand(colony, bootSourceId)))
                bootDestId = -1;

            // Say which part holds reach back and what to change, or which band the pair belongs under.
            string? Block(EntitySnapshot colony, int otherId)
                => BootstrapPicker.IsPickable(colony) && !InBand(colony, otherId)
                    ? BootstrapPicker.Blocked(ship, PairBand(colony, otherId, placed) is { } pair ? (BootstrapPicker.ReachBand)(int)pair : null, (BootstrapPicker.ReachBand)(int)band)
                        ?? SpanLine()
                    : null;

            DisplayHelpers.Header("From");
            DisplayTargetTree(pool,
                e => BootstrapPicker.IsPickable(e),
                "bootstrap-from",
                id =>
                {
                    bootSourceId = id;
                    if(bootDestId == id)
                        bootDestId = -1;
                },
                starTargetsSystem: false,
                selectedId: bootSourceId,
                blocked: e => Block(e, bootDestId));

            DisplayHelpers.Header("To");
            DisplayTargetTree(pool,
                e => BootstrapPicker.IsPickableDestination(e, bootSourceId),
                "bootstrap-to",
                id => bootDestId = id,
                starTargetsSystem: false,
                selectedId: bootDestId,
                blocked: e => Block(e, bootSourceId));

            var source = colonies.FirstOrDefault(colony => colony.Id == bootSourceId);
            var dest = colonies.FirstOrDefault(colony => colony.Id == bootDestId);
            if(source == null || dest == null)
                return;

            var options = BootstrapPicker.CrateOptions(source, SubjectEntity(galaxy));
            BootstrapPicker.SyncCounts(bootCounts, options);
            DisplayHelpers.Header("Crates");
            if(options.Count == 0)
            {
                ImGui.TextWrapped("No finished crates at the source or in the hold.");
                return;
            }
            foreach(var option in options)
            {
                int count = bootCounts[option.DesignId];
                int cap = option.Available > int.MaxValue ? int.MaxValue : (int)option.Available;
                ImGui.TextUnformatted(option.Name);
                ImGui.SameLine();
                ImGui.TextUnformatted(Stringify.Quantity(option.Available));
                ImGui.SetNextItemWidth(120);
                ImGui.InputInt("###bootstrap-" + option.DesignId, ref count);
                ImGui.SameLine();
                if(ImGui.SmallButton("All###bootstrap-all-" + option.DesignId))
                    count = cap;
                bootCounts[option.DesignId] = Math.Clamp(count, 0, cap);
            }

            var lines = BootstrapPicker.Requests(options, bootCounts);
            string? problem = BootstrapPicker.Validate(ship, source.Id, dest.Id, lines, InBand(source, dest.Id));
            if(problem != null)
                PlainText.Wrapped(problem);
            if(problem != null)
                ImGui.BeginDisabled();
            bool send = ImGui.Button("Bootstrap colony");
            if(problem != null)
                ImGui.EndDisabled();
            if(send && problem == null)
                SubmitFleetCommand(new BootstrapColonyCommand(ship.Id, source.Id, dest.Id, lines));
        }

        // The fleet Bootstrap order. From and To are Move goods' owned-warehouse trees. The crate list is the
        // player's prioritized list: top ships first, a quantity per line, up/down buttons to reorder. It starts
        // from the mod's default list. The fleet hands the crates to its captained ships with a Construction Bay,
        // sub-fleets included, over as many trips as it takes. List edits live in BootstrapOrderList.
        private void DisplayBootstrapFleet(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, FleetSnapshot fleet, OrderBand band)
        {
            PlainText.Wrapped("The crates and resources are sealed at the source when you send the order. The fleet's ships load them there and "
                + "fly them to the destination. Whichever of the ship's Construction Bay or the destination colony has more free "
                + "construction capacity mounts the crates, and the colony on a tie. Crates higher in the list ship first, and the "
                + "resources go after every crate has arrived.");
            bool widen = band == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, candidates) : candidates;
            var colonies = pool.Where(BootstrapPicker.IsPickable).OrderBy(e => NameOf(e), StringComparer.Ordinal).ToList();
            if(colonies.Count == 0)
            {
                ImGui.Text("No owned colonies with a warehouse in reach.");
                return;
            }

            var placed = Place(galaxy, pool, widen);
            bool InBand(EntitySnapshot colony, int otherId) => HasPartner(colony, otherId, band, placed);

            if(!colonies.Any(colony => colony.Id == bootSourceId && InBand(colony, bootDestId)))
                bootSourceId = -1;
            if(bootDestId == bootSourceId || !colonies.Any(colony => colony.Id == bootDestId && InBand(colony, bootSourceId)))
                bootDestId = -1;

            string? Block(EntitySnapshot colony, int otherId)
                => BootstrapPicker.IsPickable(colony) && !InBand(colony, otherId) ? SpanLine() : null;

            DisplayHelpers.Header("From");
            DisplayTargetTree(pool,
                e => BootstrapPicker.IsPickable(e),
                "fleet-bootstrap-from",
                id =>
                {
                    bootSourceId = id;
                    if(bootDestId == id)
                        bootDestId = -1;
                },
                starTargetsSystem: false,
                selectedId: bootSourceId,
                blocked: e => Block(e, bootDestId));

            DisplayHelpers.Header("To");
            DisplayTargetTree(pool,
                e => BootstrapPicker.IsPickableDestination(e, bootSourceId),
                "fleet-bootstrap-to",
                id => bootDestId = id,
                starTargetsSystem: false,
                selectedId: bootDestId,
                blocked: e => Block(e, bootSourceId));

            var designs = galaxy.ComponentDesigns;
            if(designs == null)
            {
                ImGui.Text("No component designs yet.");
                return;
            }
            if(bootList == null || bootListFleetId != fleet.Id)
            {
                bootList = BootstrapOrderList.FromDefaults(designs);
                bootSites = new BootstrapSiteBuildList();
                bootListFleetId = fleet.Id;
                bootFitKey = "";
            }

            var pickedSource = colonies.FirstOrDefault(colony => colony.Id == bootSourceId);
            var pickedDest = colonies.FirstOrDefault(colony => colony.Id == bootDestId);
            var infraAtSource = BootstrapPicker.InfrastructureAtSource(designs, pickedSource);
            var climate = BootstrapPicker.ClimateOf(pickedDest, id => pool.FirstOrDefault(e => e.Id == id));

            // The best fit is the default whenever the pair changes. The combo below is the player's tweak.
            string fitKey = bootSourceId + ":" + bootDestId;
            if(fitKey != bootFitKey && climate != null)
            {
                bootFitKey = fitKey;
                BootstrapPicker.ApplyBestFit(bootList, designs, infraAtSource, climate);
            }
            var infraProblem = BootstrapPicker.CheckInfrastructure(bootList, designs, infraAtSource, climate);
            if(bootList.InfrastructureEntry(designs) is { } infraEntry && infraAtSource.Count > 0)
            {
                DisplayHelpers.Header("Infrastructure design");
                var fits = climate == null
                    ? new List<BootstrapPicker.InfrastructureOption>()
                    : BootstrapPicker.FittingInfrastructure(infraAtSource, climate).ToList();
                string bestId = fits.Count > 0 ? fits[0].DesignId : "";
                ImGui.SetNextItemWidth(260);
                if(ImGui.BeginCombo("###fleet-bootstrap-infra", infraEntry.Name + (infraEntry.DesignId == bestId ? " (best fit)" : "")))
                {
                    foreach(var option in infraAtSource)
                    {
                        string suffix = option.DesignId == bestId ? " (best fit)" : fits.Any(f => f.DesignId == option.DesignId) ? "" : " (does not fit)";
                        if(ImGui.Selectable(option.Name + suffix + "###fleet-bootstrap-infra-" + option.DesignId, option.DesignId == infraEntry.DesignId))
                            bootList.UseInfrastructure(designs, option.DesignId);
                    }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if(ImGui.SmallButton("Best fit###fleet-bootstrap-infra-best") && climate != null)
                    BootstrapPicker.ApplyBestFit(bootList, designs, infraAtSource, climate);
            }

            DisplayHelpers.Header("Crates, in priority order");
            ImGui.TextWrapped("Top of the list ships first. Up and down change the priority.");
            // Built obsolete crates at the source may ship, with the amber warning; new ones are never built.
            var cratesInStock = ObsoleteDesignUi.CratesAtSource(pickedSource);
            if(bootList.Entries.Count > 0 && ImGui.BeginTable("##fleet-bootstrap-crates", 3,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Crate", ImGuiTableColumnFlags.None, 0.55f);
                ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed, 120f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("^ v x").X + ImGui.GetStyle().FramePadding.X * 6 + 8f);
                ImGui.TableHeadersRow();
                for(int i = 0; i < bootList.Entries.Count; i++)
                {
                    var entry = bootList.Entries[i];
                    string id = entry.DesignId;
                    bool entryObsolete = designs.Designs.Any(d => d.Id == id && d.IsObsolete);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if(entryObsolete)
                        PlainText.Colored(PowerRing.PartialColour, (i + 1) + ". " + ObsoleteDesignUi.Label(entry.Name, true));
                    else
                        ImGui.TextUnformatted((i + 1) + ". " + entry.Name);
                    if(entryObsolete && ImGui.IsItemHovered())
                        PlainText.Tooltip(ObsoleteDesignUi.InStockWarning);
                    ImGui.TableNextColumn();
                    int count = entry.Count;
                    ImGui.SetNextItemWidth(-1);
                    if(ImGui.InputInt("###fleet-bootstrap-count-" + id, ref count))
                        bootList.SetCount(i, count);
                    ImGui.TableNextColumn();
                    bool changed = false;
                    if(ImGui.SmallButton("^###fleet-bootstrap-up-" + id))
                    {
                        bootList.MoveUp(i);
                        changed = true;
                    }
                    if(ImGui.IsItemHovered())
                        ImGui.SetTooltip("Ship it earlier");
                    ImGui.SameLine();
                    if(!changed && ImGui.SmallButton("v###fleet-bootstrap-down-" + id))
                    {
                        bootList.MoveDown(i);
                        changed = true;
                    }
                    if(ImGui.IsItemHovered())
                        ImGui.SetTooltip("Ship it later");
                    ImGui.SameLine();
                    if(!changed && ImGui.SmallButton("x###fleet-bootstrap-remove-" + id))
                    {
                        bootList.Remove(i);
                        changed = true;
                    }
                    if(ImGui.IsItemHovered())
                        ImGui.SetTooltip("Remove from the list");
                    if(changed)
                        break;
                }
                ImGui.EndTable();
            }
            if(bootList.Entries.Count == 0)
                ImGui.Text("The list is empty.");

            var allAddable = bootList.Addable(designs);
            var addable = ObsoleteDesignUi.Visible(allAddable, d => ObsoleteDesignUi.BlockedCrate(d, cratesInStock), bootHideObsolete);
            if(addable.Count > 0)
            {
                // An obsolete design with no crates at the source, shown with "Hide obsolete" off, is greyed and
                // cannot be picked. One with crates in stock is listed and pickable, in amber.
                var chosen = ObsoleteDesignUi.Pick(addable, d => d.Id, d => ObsoleteDesignUi.BlockedCrate(d, cratesInStock), bootAddPick);
                bootAddPick = chosen?.Id ?? "";
                ImGui.SetNextItemWidth(260);
                string chosenLabel = chosen == null ? "Select a design" : ObsoleteDesignUi.Label(chosen.Name, chosen.IsObsolete);
                if(ImGui.BeginCombo("###fleet-bootstrap-add-pick", chosenLabel))
                {
                    foreach(var design in addable)
                    {
                        bool blocked = ObsoleteDesignUi.BlockedCrate(design, cratesInStock);
                        bool warn = design.IsObsolete && !blocked;
                        if(blocked)
                            ImGui.BeginDisabled();
                        if(warn)
                            ImGui.PushStyleColor(ImGuiCol.Text, PowerRing.PartialColour);
                        if(ImGui.Selectable(ObsoleteDesignUi.Label(design.Name, design.IsObsolete) + "###fleet-bootstrap-add-" + design.Id, design.Id == bootAddPick))
                            bootAddPick = design.Id;
                        if(warn)
                            ImGui.PopStyleColor();
                        if(design.IsObsolete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(blocked ? ObsoleteDesignUi.QueueRefusal : ObsoleteDesignUi.InStockWarning);
                        if(blocked)
                            ImGui.EndDisabled();
                    }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if(chosen == null)
                    ImGui.BeginDisabled();
                if(ImGui.Button("Add crate###fleet-bootstrap-add") && chosen != null)
                    bootList.Add(chosen.Id, chosen.Name);
                if(chosen == null)
                    ImGui.EndDisabled();
            }
            if(ImGui.SmallButton("Reset to default list###fleet-bootstrap-reset"))
            {
                bootList = BootstrapOrderList.FromDefaults(designs);
                bootFitKey = "";
            }

            DisplayHelpers.Header("Built on site");
            ImGui.TextWrapped("Facilities that cannot ride in a hold. The fleet hauls the resources they cost, after the crates arrive.");
            for(int i = 0; i < bootSites.Entries.Count; i++)
            {
                var entry = bootSites.Entries[i];
                string id = entry.DesignId;
                ImGui.TextUnformatted(entry.Name);
                ImGui.SameLine();
                int count = entry.Count;
                ImGui.SetNextItemWidth(110);
                if(ImGui.InputInt("###fleet-bootstrap-site-count-" + id, ref count))
                    bootSites.SetCount(i, count);
                ImGui.SameLine();
                if(ImGui.SmallButton("Remove###fleet-bootstrap-site-remove-" + id))
                {
                    bootSites.Remove(i);
                    break;
                }
            }
            var allSitesAddable = bootSites.Addable(designs);
            var sitesAddable = ObsoleteDesignUi.Visible(allSitesAddable, d => d.IsObsolete, bootHideObsolete);
            if(sitesAddable.Count > 0)
            {
                var chosenSite = ObsoleteDesignUi.Pick(sitesAddable, d => d.Id, d => d.IsObsolete, bootSitePick);
                bootSitePick = chosenSite?.Id ?? "";
                ImGui.SetNextItemWidth(260);
                if(ImGui.BeginCombo("###fleet-bootstrap-site-pick", chosenSite?.Name ?? "Select a design"))
                {
                    foreach(var design in sitesAddable)
                    {
                        if(design.IsObsolete)
                            ImGui.BeginDisabled();
                        if(ImGui.Selectable(ObsoleteDesignUi.Label(design.Name, design.IsObsolete) + "###fleet-bootstrap-site-add-" + design.Id, design.Id == bootSitePick))
                            bootSitePick = design.Id;
                        if(design.IsObsolete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(ObsoleteDesignUi.QueueRefusal);
                        if(design.IsObsolete)
                            ImGui.EndDisabled();
                    }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if(chosenSite == null)
                    ImGui.BeginDisabled();
                if(ImGui.Button("Add facility###fleet-bootstrap-site-add") && chosenSite != null)
                    bootSites.Add(chosenSite.Id, chosenSite.Name);
                if(chosenSite == null)
                    ImGui.EndDisabled();
            }
            // One checkbox for both pickers, only when either has an obsolete design.
            if(ObsoleteDesignUi.AnyObsolete(allAddable, d => ObsoleteDesignUi.BlockedCrate(d, cratesInStock)) || ObsoleteDesignUi.AnyObsolete(allSitesAddable, d => d.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "###fleet-bootstrap-hide-obsolete", ref bootHideObsolete);
            var derived = bootSites.DerivedResources(designs);
            if(derived.Count > 0)
            {
                ImGui.Text("Resources to haul (worked out from the facilities; iron and Concrete are made at the destination):");
                foreach(var resource in derived)
                    PlainText.Bullet(resource.Name + ": " + resource.Amount);
            }

            var lines = bootList.Requests();
            var source = pickedSource;
            var dest = pickedDest;
            string? problem = BootstrapOrderList.Validate(
                CapableShips(fleet), source?.Id ?? -1, dest?.Id ?? -1, lines,
                source != null && dest != null && InBand(source, dest.Id),
                allAutomated: AllShipsAutomated(fleet))
                ?? infraProblem;
            if(problem != null)
                PlainText.Wrapped(problem);
            if(problem != null)
                ImGui.BeginDisabled();
            bool send = ImGui.Button("Bootstrap###fleet-bootstrap-send");
            if(problem != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(problem);
            if(problem != null)
                ImGui.EndDisabled();
            if(send && problem == null && source != null && dest != null)
                SubmitFleetCommand(new FleetBootstrapCommand(fleet.Id, source.Id, dest.Id, lines, bootSites.Requests(),
                    bootList.InfrastructureEntry(designs)?.DesignId));
        }

        bool HasFuel(IClientGalaxy galaxy)
        {
            var fuelName = SubjectEntity(galaxy)?.GetView<ThrustView>()?.FuelName;
            return !string.IsNullOrEmpty(fuelName);
        }

        private void DisplayRefuelHere(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, int shipId)
        {
            string fuelName = SubjectEntity(galaxy)?.GetView<ThrustView>()?.FuelName ?? "";
            if (string.IsNullOrEmpty(fuelName))
            {
                ImGui.Text("This ship has no fuel.");
                return;
            }

            PlainText.Wrapped("Fill the tank from a colony in cargo range. Loads " + fuelName + ".");
            var stores = SubjectEntity(galaxy)?.GetView<CargoStorageView>()?.Stores;
            var tank = stores?.FirstOrDefault(store => store.TypeId == CoreIds.FuelStorage);
            if (tank == null)
            {
                ImGui.Text("This ship has no fuel tank.");
                return;
            }
            if (tank.FreeVolume <= 0)
            {
                var held = tank.Items.Where(item => item.Units > 0).Select(item => item.Name).ToList();
                string contents = held.Count == 0 ? "other cargo" : string.Join(", ", held);
                PlainText.Wrapped("No room in the tank for " + fuelName + ". It holds " + contents + ".");
                return;
            }
            var colonies = OwnedWarehouses(candidates)
                .Where(colony => InCargoRange(colony) && FuelPile(colony, fuelName) != null)
                .ToList();
            if (colonies.Count == 0)
            {
                ImGui.TextUnformatted("No colony in cargo range has " + fuelName + ".");
                return;
            }
            if (colonies.All(colony => colony.Id != loadColonyId))
                loadColonyId = colonies[0].Id;

            DisplayHelpers.Header("From");
            DisplayTargetTree(candidates,
                e => OwnedWarehouse(e) && InCargoRange(e) && FuelPile(e, fuelName) != null,
                "refuel-from",
                id => loadColonyId = id,
                starTargetsSystem: false,
                selectedId: loadColonyId);

            var source = colonies.FirstOrDefault(colony => colony.Id == loadColonyId);
            var pile = source == null ? null : FuelPile(source, fuelName);
            if (source == null || pile == null)
                return;
            ImGui.TextUnformatted(pile.Name);
            ImGui.SameLine();
            ImGui.TextUnformatted(Stringify.Quantity(pile.Units));
            if (!ImGui.Button("Refuel###refuel-here"))
                return;
            SubmitFleetCommand(new LoadGoodsCommand(
                shipId, source.Id, new[] { new CargoTransferItem(pile.Id, pile.Units) }));
        }

        static CargoItemView? FuelPile(EntitySnapshot colony, string fuelName)
        {
            foreach (var item in Piles(colony))
            {
                if (item.Units > 0 && string.Equals(item.Name, fuelName, StringComparison.Ordinal))
                    return item;
            }
            return null;
        }


        int? WaitTargetId() => orderShip?.Id ?? selectedFleet?.FlagshipId;

        void SeedWaitDate(DateTime now)
        {
            if (waitDateSeeded)
                return;
            var until = WaitOrderUi.DefaultUntil(now);
            waitYear = until.Year;
            waitMonth = until.Month;
            waitDay = until.Day;
            waitHour = until.Hour;
            waitDateSeeded = true;
        }

        private void DisplayWait(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates)
        {
            int? shipId = WaitTargetId();
            DateTime now = galaxy.Time.GameDateTime;
            SeedWaitDate(now);

            ImGui.TextWrapped("Queue a hold on this ship until a date, for a duration, or until a colony has stock.");
            if (shipId == null)
                ImGui.TextWrapped("Select a ship. Wait cannot be queued on the fleet itself.");

            Option("Until date###wait-kind-date", waitKind == WaitIssueKind.UntilDate, true, "",
                () => waitKind = WaitIssueKind.UntilDate);
            Option("For duration###wait-kind-duration", waitKind == WaitIssueKind.ForDuration, true, "",
                () => waitKind = WaitIssueKind.ForDuration);
            Option("For stock###wait-kind-stock", waitKind == WaitIssueKind.ForStock, true, "",
                () => waitKind = WaitIssueKind.ForStock);
            ImGui.NewLine();

            string? problem = shipId == null ? "Select a ship. Wait cannot be queued on the fleet itself." : null;
            if (waitKind == WaitIssueKind.UntilDate)
                DisplayWaitUntil(now, shipId, ref problem);
            else if (waitKind == WaitIssueKind.ForDuration)
                DisplayWaitDuration(shipId, ref problem);
            else
                DisplayWaitStock(galaxy, candidates, shipId, ref problem);
        }

        void DisplayWaitUntil(DateTime now, int? shipId, ref string? problem)
        {
            ImGui.TextUnformatted("Current game date: " + DateDisplay.FormatDateTime(now));
            ImGui.SetNextItemWidth(70);
            ImGui.InputInt("Year###wait-year", ref waitYear);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(50);
            ImGui.InputInt("Month###wait-month", ref waitMonth);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(50);
            ImGui.InputInt("Day###wait-day", ref waitDay);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(50);
            ImGui.InputInt("Hour###wait-hour", ref waitHour);

            if (!WaitOrderUi.TryMakeDate(waitYear, waitMonth, waitDay, waitHour, out var until, out var dateError))
                problem ??= dateError;
            else
                problem ??= WaitOrderUi.ValidateUntil(now, until);

            if (until != default)
                ImGui.TextUnformatted("Wait until " + DateDisplay.FormatDateTime(until));

            IssueWaitButton("Wait until###wait-until", problem, () =>
            {
                if (shipId == null)
                    return;
                if (!WaitOrderUi.TryMakeDate(waitYear, waitMonth, waitDay, waitHour, out var when, out _))
                    return;
                SubmitFleetCommand(new WaitUntilCommand(shipId.Value, when));
            });
        }

        void DisplayWaitDuration(int? shipId, ref string? problem)
        {
            ImGui.SetNextItemWidth(80);
            ImGui.InputDouble("###wait-duration-amount", ref waitDurationAmount, 0, 0, "%.2f");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            ImGui.Combo("###wait-duration-unit", ref waitDurationUnit, WaitOrderUi.DurationUnitLabels, WaitOrderUi.DurationUnitLabels.Length);

            var unit = (WaitDurationUnit)Math.Clamp(waitDurationUnit, 0, WaitOrderUi.DurationUnitLabels.Length - 1);
            problem ??= WaitOrderUi.ValidateDuration(waitDurationAmount, unit);
            var seconds = WaitOrderUi.DurationSeconds(waitDurationAmount, unit);

            IssueWaitButton("Wait###wait-duration", problem, () =>
            {
                if (shipId == null || seconds is not double duration)
                    return;
                SubmitFleetCommand(new WaitForDurationCommand(shipId.Value, duration));
            });
        }

        void DisplayWaitStock(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, int? shipId, ref string? problem)
        {
            var colonies = OwnedWarehouses(candidates);
            if (colonies.Count == 0)
            {
                problem ??= "No owned colony is visible in this system.";
                PlainText.Wrapped(problem);
                IssueWaitButton("Wait for stock###wait-stock", problem, () => { });
                return;
            }

            if (colonies.All(colony => colony.Id != waitColonyId))
            {
                var inRange = colonies.FirstOrDefault(InCargoRange);
                waitColonyId = (inRange ?? colonies[0]).Id;
                waitItemId = -1;
            }

            DisplayHelpers.Header("Colony");
            DisplayTargetTree(candidates,
                OwnedWarehouse,
                "wait-stock-colony",
                id => { waitColonyId = id; waitItemId = -1; },
                starTargetsSystem: false,
                selectedId: waitColonyId);

            var colony = colonies.FirstOrDefault(c => c.Id == waitColonyId);
            if (colony == null)
            {
                problem ??= "Choose a colony.";
                IssueWaitButton("Wait for stock###wait-stock", problem, () => { });
                return;
            }

            var items = WaitStockItems(colony, shipId is int id ? galaxy.GetSystem(SubjectSystemId() ?? "")?.GetEntity(id) : null);
            if (items.Count == 0)
            {
                problem ??= "No cargo items are listed at this colony.";
                PlainText.Wrapped(problem);
                IssueWaitButton("Wait for stock###wait-stock", problem, () => { });
                return;
            }

            int selected = Math.Max(0, items.FindIndex(item => item.Id == waitItemId));
            waitItemId = items[selected].Id;
            string[] labels = items.Select(WaitStockLabel).ToArray();
            ImGui.SetNextItemWidth(280);
            if (ImGui.Combo("Item###wait-stock-item", ref selected, labels, labels.Length))
                waitItemId = items[Math.Clamp(selected, 0, items.Count - 1)].Id;

            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Units###wait-stock-units", ref waitUnits);
            if (waitUnits < 0)
                waitUnits = 0;

            problem ??= WaitOrderUi.ValidateStock(waitColonyId, waitItemId, waitUnits);
            IssueWaitButton("Wait for stock###wait-stock", problem, () =>
            {
                if (shipId == null)
                    return;
                SubmitFleetCommand(new WaitForStockCommand(shipId.Value, waitColonyId, waitItemId, waitUnits));
            });
        }

        void IssueWaitButton(string label, string? problem, Action issue)
        {
            if (problem != null)
                PlainText.Wrapped(problem);
            if (problem != null)
                ImGui.BeginDisabled();
            bool send = ImGui.Button(label);
            if (problem != null)
                ImGui.EndDisabled();
            if (send && problem == null)
                issue();
        }

        static List<CargoItemView> WaitStockItems(EntitySnapshot colony, EntitySnapshot? ship)
        {
            var items = new List<CargoItemView>();
            var seen = new HashSet<int>();
            void AddFrom(EntitySnapshot? entity)
            {
                if (entity?.GetView<CargoStorageView>() is not { } storage)
                    return;
                foreach (var store in storage.Stores)
                {
                    foreach (var item in store.Items)
                    {
                        if (seen.Add(item.Id))
                            items.Add(item);
                    }
                }
            }
            AddFrom(colony);
            AddFrom(ship);
            items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return items;
        }

        static string WaitStockLabel(CargoItemView item)
        {
            string label = item.Name;
            if (item.Units > 0)
                label += " (" + Stringify.Quantity(item.Units) + " on hand)";
            else if (!string.IsNullOrEmpty(item.CargoId))
                label += " (none on hand)";
            return label;
        }

        private void DisplayLoadGoods(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, int shipId)
        {
            ImGui.TextWrapped("Load from a colony in cargo range. Goods that do not fit stay behind.");
            var colonies = OwnedWarehouses(candidates).Where(InCargoRange).ToList();
            if(colonies.Count == 0)
            {
                ImGui.Text("No colony in cargo range.");
                return;
            }
            if(colonies.All(colony => colony.Id != loadColonyId))
                loadColonyId = colonies[0].Id;

            DisplayHelpers.Header("From");
            DisplayTargetTree(candidates,
                e => OwnedWarehouse(e) && InCargoRange(e),
                "load-from",
                id => loadColonyId = id,
                starTargetsSystem: false,
                selectedId: loadColonyId);

            var source = colonies.FirstOrDefault(colony => colony.Id == loadColonyId);
            if(source == null)
                return;
            var piles = Piles(source);
            SyncAmounts(loadAmounts, ref loadSeedSource, source.Id, piles);
            DisplayHelpers.Header("Cargo");
            if(piles.Count == 0)
            {
                ImGui.Text("Nothing in the warehouse.");
                return;
            }
            var loadRows = MoveGoodsCargoUi.Rows(source.GetView<CargoStorageView>());
            DrawPileAmounts("load", loadFilter, loadAmounts, loadRows, "load");
            var loadHull = SubjectEntity(galaxy);
            double loadShell = loadHull?.GetView<CargoStorageView>()?.DropPodShellShare ?? DropPodPacking.ShellShare;
            DisplayPackInDropPods(ref loadPack, loadAmounts, piles, NameOf(source), loadShell);
            var loadTotals = MoveGoodsCargoUi.Totals(loadRows, loadAmounts, loadPack, loadShell);
            DrawCargoTotals(loadTotals, loadHull, "ship");
            DrawDeltaVWithCargo(loadTotals.MassKg, loadHull);
            if(!ImGui.Button("Load"))
                return;
            var items = Chosen(loadAmounts, piles);
            if(items.Count == 0)
                return;
            SubmitFleetCommand(new LoadGoodsCommand(shipId, source.Id, items) { PackInDropPods = loadPack });
        }

        private void DisplayUnloadGoods(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> candidates, int shipId)
        {
            ImGui.TextWrapped("Unload onto a colony in cargo range. Goods that do not fit stay aboard.");
            var ship = SubjectEntity(galaxy);
            // Drop-pod ship orders 1219: a colony below that only drop pods reach takes cargo packed in drop pods.
            var dropTo = ship?.GetView<CargoStorageView>()?.DropPodColonyIds ?? Array.Empty<int>();
            bool Reaches(EntitySnapshot colony) => InCargoRange(colony) || dropTo.Contains(colony.Id);
            var colonies = OwnedWarehouses(candidates).Where(Reaches).ToList();
            if(colonies.Count == 0)
            {
                ImGui.Text("No colony in cargo range.");
                return;
            }
            if(colonies.All(colony => colony.Id != unloadColonyId))
                unloadColonyId = colonies[0].Id;

            DisplayHelpers.Header("To");
            DisplayTargetTree(candidates,
                e => OwnedWarehouse(e) && Reaches(e),
                "unload-to",
                id => unloadColonyId = id,
                starTargetsSystem: false,
                selectedId: unloadColonyId);

            var dest = colonies.FirstOrDefault(colony => colony.Id == unloadColonyId);
            if(dest == null || ship == null)
                return;
            var piles = Piles(ship);
            SyncAmounts(unloadAmounts, ref unloadSeedShip, ship.Id, piles);
            DisplayHelpers.Header("Cargo");
            if(piles.Count == 0)
            {
                ImGui.Text("Nothing aboard.");
                return;
            }
            DrawPileAmounts("unload", unloadFilter, unloadAmounts, MoveGoodsCargoUi.Rows(ship.GetView<CargoStorageView>()), "unload");
            if(!ImGui.Button("Unload"))
                return;
            var items = Chosen(unloadAmounts, piles);
            if(items.Count == 0)
                return;
            SubmitFleetCommand(new UnloadGoodsCommand(shipId, dest.Id, items));
        }

        bool InCargoRange(EntitySnapshot colony)
        {
            if(orderShip == null)
                return false;
            foreach(var id in orderShip.ColoniesInCargoRange)
            {
                if(id == colony.Id)
                    return true;
            }
            return false;
        }

        static bool OwnedWarehouse(EntitySnapshot entity)
            => entity.Relation == OwnerRelation.Owned && entity.Kind == BodyKind.Colony && entity.HasView<CargoStorageView>();

        static List<EntitySnapshot> OwnedWarehouses(IEnumerable<EntitySnapshot> candidates)
            => candidates.Where(OwnedWarehouse).OrderBy(e => NameOf(e), StringComparer.Ordinal).ToList();

        static List<CargoItemView> Piles(EntitySnapshot entity)
        {
            var piles = new List<CargoItemView>();
            if(entity.GetView<CargoStorageView>() is not { } storage)
                return piles;
            foreach(var store in storage.Stores)
            {
                foreach(var item in store.Items)
                {
                    if(item.Units > 0)
                        piles.Add(item);
                }
            }
            piles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return piles;
        }

        static void SyncAmounts(Dictionary<int, int> amounts, ref int seededFrom, int sourceKey, List<CargoItemView> piles)
        {
            if(seededFrom != sourceKey)
            {
                amounts.Clear();
                seededFrom = sourceKey;
            }
            var live = new HashSet<int>();
            foreach(var item in piles)
            {
                live.Add(item.Id);
                int cap = item.Units > int.MaxValue ? int.MaxValue : (int)item.Units;
                // A new pile starts at zero. The player sets the lines they want. All fills them.
                if(!amounts.ContainsKey(item.Id))
                    amounts[item.Id] = 0;
                else if(amounts[item.Id] > cap)
                    amounts[item.Id] = cap;
                else if(amounts[item.Id] < 0)
                    amounts[item.Id] = 0;
            }
            var drop = new List<int>();
            foreach(var id in amounts.Keys)
            {
                if(!live.Contains(id))
                    drop.Add(id);
            }
            foreach(var id in drop)
                amounts.Remove(id);
        }

        /// <summary>
        /// Move goods cargo picker 1220: the cargo picker Move goods, Load and Unload share. A filter bar (name search, category,
        /// in stock only), a bounded, scrolling table of the lines the filter keeps (queued ones always stay), and under it a
        /// "Queued to ..." table of the lines with an amount (typed, -/+, All, remove). Amounts are clamped to 0..stock; a line with no stock has
        /// no controls.
        /// </summary>
        static void DrawPileAmounts(string id, CargoPickFilter filter, Dictionary<int, int> amounts, List<CargoPickRow> rows, string verb)
        {
            ImGui.PushID("cargo-picker-" + id);

            // Filter bar.
            ImGui.SetNextItemWidth(170);
            ImGui.InputTextWithHint("##search", "Search cargo...", ref filter.Search, 64);
            ImGui.SameLine();
            var categories = MoveGoodsCargoUi.Categories(rows);
            string shownCategory = string.IsNullOrEmpty(filter.Category) ? MoveGoodsCargoUi.AllCategories : filter.Category;
            ImGui.SetNextItemWidth(150);
            if(ImGui.BeginCombo("##category", shownCategory))
            {
                foreach(var category in categories)
                {
                    if(ImGui.Selectable(category, string.Equals(category, shownCategory, StringComparison.OrdinalIgnoreCase)))
                        filter.Category = category == MoveGoodsCargoUi.AllCategories ? "" : category;
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.Checkbox("In stock only", ref filter.InStockOnly);

            var visible = MoveGoodsCargoUi.Visible(rows, filter, amounts);
            // Available section.
            ImGui.Spacing();
            ImGui.TextUnformatted($"Available ({visible.Count} of {rows.Count})");
            ImGui.SameLine();
            if(ImGui.SmallButton("All shown"))
            {
                foreach(var row in visible)
                {
                    if(amounts.ContainsKey(row.Id))
                        amounts[row.Id] = MoveGoodsCargoUi.Clamp(row.Units, row.Units);
                }
            }
            if(ImGui.IsItemHovered())
                ImGui.SetTooltip("Queue the whole stock of every line the filter shows.");
            ImGui.SameLine();
            if(ImGui.SmallButton("None"))
            {
                foreach(var key in amounts.Keys.ToList())
                    amounts[key] = 0;
            }
            int hidden = MoveGoodsCargoUi.HiddenQueued(rows, filter, amounts);
            if(hidden > 0)
            {
                ImGui.SameLine();
                PlainText.Disabled($"({hidden} queued shown outside the filter)");
            }

            float rowHeight = ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().CellPadding.Y;
            float height = Math.Min((visible.Count + 1) * rowHeight + 6, 12 * rowHeight);
            if(visible.Count == 0)
                PlainText.Disabled(rows.Count == 0 ? "No cargo." : "Nothing matches the filter.");
            else if(ImGui.BeginTable("available", 4, Styles.TableFlags | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.ScrollY,
                   new Vector2(0, height)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.None, 0.42f);
                ImGui.TableSetupColumn("In stock", ImGuiTableColumnFlags.None, 0.18f);
                ImGui.TableSetupColumn(char.ToUpperInvariant(verb[0]) + verb[1..], ImGuiTableColumnFlags.None, 0.28f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 34);
                ImGui.TableHeadersRow();
                foreach(var row in visible)
                {
                    ImGui.TableNextRow();
                    bool live = amounts.TryGetValue(row.Id, out var amount);
                    bool isQueued = live && amount > 0;
                    if(isQueued)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(new Vector4(0.2f, 0.45f, 0.2f, 0.45f)));
                    ImGui.TableNextColumn();
                    if(row.Units <= 0)
                        PlainText.Disabled(row.Name);
                    else if(isQueued)
                        PlainText.Colored(Styles.HighlightColor, row.Name);
                    else
                        ImGui.TextUnformatted(row.Name);
                    if(ImGui.IsItemHovered())
                        PlainText.Tooltip($"{row.Name}\n{row.ItemKind} ({row.TypeName})\n{Stringify.Mass(row.MassPerUnitKg)} and {Stringify.Volume(row.VolumePerUnit)} a unit");
                    ImGui.TableNextColumn();
                    if(row.Units <= 0)
                        ImGui.TextDisabled("0");
                    else
                        ImGui.TextUnformatted(Stringify.Quantity(row.Units));
                    ImGui.TableNextColumn();
                    if(!live)
                    {
                        ImGui.TextDisabled("-");
                        ImGui.TableNextColumn();
                        continue;
                    }
                    int step = MoveGoodsCargoUi.Step(row.Units);
                    ImGui.SetNextItemWidth(-1);
                    ImGui.InputInt("##a-" + row.Id, ref amount, step, step * 10);
                    ImGui.TableNextColumn();
                    if(ImGui.SmallButton("All##a-all-" + row.Id))
                        amount = MoveGoodsCargoUi.Clamp(row.Units, row.Units);
                    amounts[row.Id] = MoveGoodsCargoUi.Clamp(amount, row.Units);
                }
                ImGui.EndTable();
            }

            // Queued section, under the list: what goes, clearly apart from what is on offer.
            var queued = MoveGoodsCargoUi.Queued(rows, amounts);
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
            ImGui.TextUnformatted($"Queued to {verb} ({queued.Count})");
            ImGui.PopStyleColor();
            if(queued.Count > 0)
            {
                ImGui.SameLine();
                if(ImGui.SmallButton("Clear all"))
                {
                    foreach(var row in queued)
                        amounts[row.Id] = 0;
                }
                if(ImGui.BeginTable("queued", 5, Styles.TableFlags | ImGuiTableFlags.BordersOuter))
                {
                    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.None, 0.40f);
                    ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.None, 0.20f);
                    ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.15f);
                    ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.None, 0.15f);
                    ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 30);
                    ImGui.TableHeadersRow();
                    foreach(var row in queued)
                    {
                        int amount = amounts[row.Id];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(row.Name);
                        ImGui.TableNextColumn();
                        ImGui.SetNextItemWidth(-1);
                        int step = MoveGoodsCargoUi.Step(row.Units);
                        ImGui.InputInt("##q-" + row.Id, ref amount, step, step * 10);
                        if(ImGui.IsItemHovered())
                            PlainText.Tooltip($"{Stringify.Quantity(amount)} of {Stringify.Quantity(row.Units)} in stock. The +/- buttons step by {step}.");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Stringify.Mass(Math.Max(0, amount) * row.MassPerUnitKg));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Stringify.Volume(Math.Max(0, amount) * row.VolumePerUnit));
                        ImGui.TableNextColumn();
                        if(ImGui.SmallButton("x##q-x-" + row.Id))
                            amount = 0;
                        if(ImGui.IsItemHovered())
                            PlainText.Tooltip("Take " + row.Name + " off the list.");
                        amounts[row.Id] = MoveGoodsCargoUi.Clamp(amount, row.Units);
                    }
                    ImGui.EndTable();
                }
            }
            else
                PlainText.Disabled($"Nothing queued yet: set an amount above, or All.");
            ImGui.PopID();
        }

        /// <summary>
        /// Move goods cargo picker 1220: compact summary lines, one "Volume (type) used/max" per hold (the general hold always, other
        /// holds only when the cargo goes there; red when over), then the cargo's mass. <paramref name="hullWord"/> names the hull
        /// ("ship" or "flagship").
        /// </summary>
        static void DrawCargoTotals(CargoTotals totals, EntitySnapshot? hull, string hullWord)
        {
            if(totals.ByStore.Count == 0)
                return;
            var storage = hull?.GetView<CargoStorageView>();
            if(storage == null)
                PlainText.Disabled($"The {hullWord}'s hold is not known here.");
            else
            {
                foreach(var fit in MoveGoodsCargoUi.VolumeLines(totals, storage))
                {
                    if(fit.Over)
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                    ImGui.TextUnformatted(MoveGoodsCargoUi.VolumeText(fit));
                    if(fit.Over)
                        ImGui.PopStyleColor();
                    if(fit.Over && ImGui.IsItemHovered())
                        ImGui.SetTooltip("Over: the rest stays behind.");
                }
            }
            ImGui.TextUnformatted("Mass " + Stringify.Mass(totals.MassKg));
            if(totals.ShellKg > 0 && ImGui.IsItemHovered())
                PlainText.Tooltip($"Includes {Stringify.Mass(totals.ShellKg)} of drop-pod shells.");
        }

        /// <summary>
        /// Move goods cargo picker 1220: "DeltaV now / with cargo": the hull's Δv with no cargo and its current fuel, then with
        /// <paramref name="addedKg"/> aboard; n/a without a reaction drive.
        /// </summary>
        static bool DrawDeltaVWithCargo(double addedKg, EntitySnapshot? hull)
        {
            var thrust = hull?.GetView<ThrustView>();
            double mass = hull?.GetView<MassVolumeView>()?.MassKg ?? 0;
            if(thrust == null || !(thrust.ExhaustVelocityMps > 0) || !(mass > 0))
            {
                PlainText.Disabled(hull?.HasView<WarpAbilityView>() == true ? "DeltaV n/a (warp drive only)" : "DeltaV n/a (no reaction drive)");
                return false;
            }
            double with = MoveGoodsCargoUi.DeltaVWithCargo(thrust.DeltaVMps, thrust.ExhaustVelocityMps, mass, thrust.TotalFuelKg, addedKg);
            ImGui.TextUnformatted($"DeltaV {Stringify.Velocity(thrust.DeltaVMps)} / {Stringify.Velocity(with)}");
            if(ImGui.IsItemHovered())
                ImGui.SetTooltip("No cargo with the fuel aboard now / with this cargo aboard.");
            return true;
        }

        /// <summary>
        /// Move goods cargo picker 1220: the DeltaV line, then a compact "Dv to destination" line priced from the hull's move previews
        /// (to the source, then to the destination), priced once per hull and pair. Red when the cargo leaves less Δv than the loaded
        /// leg needs.
        /// </summary>
        void DrawGoodsDeltaV(IClientGalaxy galaxy, CargoTotals totals, EntitySnapshot? hull, EntitySnapshot source, EntitySnapshot dest)
        {
            if(!DrawDeltaVWithCargo(totals.MassKg, hull) || hull == null)
                return;
            var client = _uiState.GameClient;
            if(client == null)
                return;
            var thrust = hull.GetView<ThrustView>()!;
            double mass = hull.GetView<MassVolumeView>()!.MassKg;

            var key = (hull.Id, source.Id, dest.Id);
            bool reprice = ImGui.SmallButton("Re-price##goods-reprice");
            if(ImGui.IsItemHovered())
                ImGui.SetTooltip("The trip is priced once for this ship and pair of colonies. Price it again from where the ship is now.");
            if(reprice || goodsTripKey != key)
            {
                goodsTripKey = key;
                // A ship already at the source flies the empty leg for nothing.
                bool atSource = orderShip != null && orderShip.ColoniesInCargoRange.Contains(source.Id);
                goodsTripToSource = atSource ? null : client.PreviewMove(hull.Id, BodyOf(source));
                goodsTripToDest = client.PreviewMove(hull.Id, BodyOf(dest));
            }
            ImGui.SameLine();

            double leg1 = 0;
            string sourceTip;
            if(goodsTripToSource == null)
                sourceTip = $"Already at {NameOf(source)}.";
            else if(goodsTripToSource.Feasible)
            {
                leg1 = goodsTripToSource.DeltaV;
                sourceTip = $"Empty leg to {NameOf(source)}: {Stringify.Velocity(leg1)} ({goodsTripToSource.Mode}).";
            }
            else
                sourceTip = $"Empty leg to {NameOf(source)}: not priced ({goodsTripToSource.Reason}).";

            var toDest = goodsTripToDest;
            string text;
            string tip = sourceTip;
            bool tooShort = false;
            if(toDest == null || !toDest.Feasible || toDest.DeltaV <= 0 && toDest.Mode != "Warp")
            {
                text = "Dv to destination: not priced";
                if(toDest != null && !toDest.Feasible)
                    tip += $"\nLoaded leg to {NameOf(dest)}: {toDest.Reason}.";
            }
            else if(toDest.Mode == "Warp")
                text = "Dv to destination: 0 (warp)";
            else
            {
                double leg2 = toDest.DeltaV;
                double left = MoveGoodsCargoUi.DeltaVWithCargoAfterLeg(thrust.DeltaVMps, thrust.ExhaustVelocityMps, mass, thrust.TotalFuelKg, leg1, totals.MassKg);
                text = $"Dv to destination: {Stringify.Velocity(leg2)} / {Stringify.Velocity(left)} loaded";
                tip += $"\nLoaded leg to {NameOf(dest)}: {Stringify.Velocity(leg2)}; Δv left at {NameOf(source)} with the cargo: {Stringify.Velocity(left)}.";
                if(goodsTripToSource != null)
                    tip += "\nEstimate: priced from where the ship is now.";
                tooShort = left < leg2 || thrust.DeltaVMps < leg1;
                if(tooShort)
                    tip += "\nNot enough Δv for this trip with this cargo: take less, or refuel first.";
            }
            if(tooShort)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
            ImGui.TextUnformatted(text);
            if(tooShort)
                ImGui.PopStyleColor();
            if(ImGui.IsItemHovered())
                PlainText.Tooltip(tip);
        }

        /// <summary>The body a colony sits on (its planet), the target a move preview prices; the colony itself when unknown.</summary>
        static int BodyOf(EntitySnapshot colony)
            => colony.GetView<ColonyView>()?.PlanetEntityId is int planet ? planet : colony.Id;

        static List<CargoTransferItem> Chosen(Dictionary<int, int> amounts, List<CargoItemView> piles)
        {
            var items = new List<CargoTransferItem>();
            foreach(var item in piles)
            {
                if(!amounts.TryGetValue(item.Id, out var amount) || amount <= 0)
                    continue;
                long units = amount;
                if(units > item.Units)
                    units = item.Units;
                items.Add(new CargoTransferItem(item.Id, units));
            }
            return items;
        }

        private void DisplayFleetTrade(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> here)
        {
            if(selectedFleet == null)
                return;
            int fleetId = selectedFleet.Id;
            ImGui.TextWrapped("Ships buy and sell around the body you pick.");
            bool widen = selectedBand == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, here) : here;
            DisplayTargetTree(pool,
                e => e.HasView<BodyView>() && e.HasView<PositionView>(),
                "trade-" + selectedBand,
                id => SubmitFleetCommand(new FleetTradeCommand(fleetId, id)),
                starTargetsSystem: selectedBand == OrderBand.System,
                spanLabel: BandSpanLabel(selectedBand));
        }

        /// <summary>
        /// Passengers: free-roaming (the ship or fleet picks the best waiting route in this band each trip), or a standing shuttle
        /// between two colonies in this band. Colonists are carried only here, never on Trade or Haul.
        /// </summary>
        private void DisplayPassengers(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> here)
        {
            ImGui.TextWrapped("Carry colonists waiting to move, for a fare a head. Needs Passenger Quarters; no Logistics Office at either end.");
            if(ImGui.IsItemHovered())
                PlainText.Tooltip(MigrationLabels.ListingTooltip);
            if(ImGui.Button("Free-roaming: best waiting routes in this band###passengers-free-" + selectedBand))
            {
                if(orderShip != null)
                    SubmitFleetCommand(new PassengersCommand(orderShip.Id));
                else if(selectedFleet != null)
                    SubmitFleetCommand(new FleetPassengersCommand(selectedFleet.Id));
            }

            bool widen = selectedBand == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, here) : here;
            var placed = Place(galaxy, pool, widen);
            var colonies = pool
                .Where(e => e.Kind == BodyKind.Colony && e.Relation != OwnerRelation.Hostile)
                .OrderBy(e => NameOf(e), StringComparer.Ordinal)
                .ToList();
            ImGui.TextWrapped("Or a standing shuttle: it carries whoever waits at the first colony for the second, and waits there when nobody does.");
            var routes = new List<(EntitySnapshot Source, EntitySnapshot Dest, long Waiting)>();
            foreach(var source in colonies)
            {
                var migration = source.GetView<MigrationView>();
                foreach(var dest in colonies)
                {
                    if(dest.Id == source.Id || PairBand(source, dest.Id, placed) != selectedBand)
                        continue;
                    // Colonies on the same body (Earth to Earth) move people on the ground: no space shuttle route.
                    if(source.GetView<ColonyView>()?.PlanetEntityId is int sourceBody
                        && dest.GetView<ColonyView>()?.PlanetEntityId is int destBody && sourceBody == destBody)
                        continue;
                    long waiting = migration?.Routes.Where(r => r.DestinationId == dest.Id).Sum(r => r.Pushed + r.Voluntary) ?? 0;
                    routes.Add((source, dest, waiting));
                }
            }
            if(routes.Count == 0)
            {
                ImGui.Text("No two colonies in this band.");
                return;
            }

            if(!ImGui.BeginTable("passenger-routes-" + selectedBand, 4, Styles.TableFlags | ImGuiTableFlags.Sortable | ImGuiTableFlags.BordersOuter))
                return;
            ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.DefaultSort, 0.40f);
            ImGui.TableSetupColumn("Destination", ImGuiTableColumnFlags.None, 0.40f);
            ImGui.TableSetupColumn("Waiting", ImGuiTableColumnFlags.PreferSortDescending, 0.20f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.NoSort | ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableHeadersRow();
            ReadPassengerSort();

            IOrderedEnumerable<(EntitySnapshot Source, EntitySnapshot Dest, long Waiting)> sorted = passengerSortColumn switch
            {
                1 => passengerSortDescending
                    ? routes.OrderByDescending(r => NameOf(r.Dest), StringComparer.Ordinal)
                    : routes.OrderBy(r => NameOf(r.Dest), StringComparer.Ordinal),
                2 => passengerSortDescending
                    ? routes.OrderByDescending(r => r.Waiting)
                    : routes.OrderBy(r => r.Waiting),
                _ => passengerSortDescending
                    ? routes.OrderByDescending(r => NameOf(r.Source), StringComparer.Ordinal)
                    : routes.OrderBy(r => NameOf(r.Source), StringComparer.Ordinal),
            };
            // Ties keep a fixed order: source, then destination.
            sorted = sorted.ThenBy(r => NameOf(r.Source), StringComparer.Ordinal).ThenBy(r => NameOf(r.Dest), StringComparer.Ordinal);

            foreach(var (source, dest, waiting) in sorted)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(NameOf(source));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(NameOf(dest));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(waiting.ToString("N0"));
                ImGui.TableNextColumn();
                if(!ImGui.SmallButton("Shuttle###passengers-" + source.Id + "-" + dest.Id))
                    continue;
                if(orderShip != null)
                    SubmitFleetCommand(new PassengersCommand(orderShip.Id, source.Id, dest.Id));
                else if(selectedFleet != null)
                    SubmitFleetCommand(new FleetPassengersCommand(selectedFleet.Id, source.Id, dest.Id));
            }
            ImGui.EndTable();
        }

        /// <summary>Which column the passenger route table is sorted by (0 source, 1 destination, 2 waiting), kept between frames.</summary>
        int passengerSortColumn;
        bool passengerSortDescending;

        unsafe void ReadPassengerSort()
        {
            var specs = ImGui.TableGetSortSpecs();
            if(specs.NativePtr == null || !specs.SpecsDirty)
                return;
            if(specs.SpecsCount > 0)
            {
                passengerSortColumn = specs.Specs.ColumnIndex;
                passengerSortDescending = specs.Specs.SortDirection == ImGuiSortDirection.Descending;
            }
            specs.SpecsDirty = false;
        }

        private void DisplayFreightPairs(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> here, bool trade)
        {
            bool widen = selectedBand == OrderBand.System;
            var pool = widen ? LogisticsCandidates(galaxy, here) : here;
            var placed = Place(galaxy, pool, widen);
            var colonies = pool
                .Where(e => e.Kind == BodyKind.Colony && e.HasView<MarketView>() && (trade || e.Relation == OwnerRelation.Owned))
                .OrderBy(e => NameOf(e), StringComparer.Ordinal)
                .ToList();
            PlainText.Wrapped(trade
                ? "One buy and one sell inside this band."
                : "One posted haul inside this band. A fleet splits that load across its holds.");
            if(!trade)
                ImGui.TextWrapped("The captain packs cargo in drop pods when the destination has no Spaceport and the shuttles cannot reach it.");

            bool any = false;
            for(int i = 0; i < colonies.Count; i++)
            {
                for(int j = 0; j < colonies.Count; j++)
                {
                    if(i == j)
                        continue;
                    var source = colonies[i];
                    var dest = colonies[j];
                    if(PairBand(source, dest.Id, placed) != selectedBand)
                        continue;
                    var sourceBook = source.GetView<MarketView>();
                    var destBook = dest.GetView<MarketView>();
                    if(sourceBook == null || destBook == null)
                        continue;
                    // Colonists are not freight: they are on the Passengers row.
                    foreach(var sell in sourceBook.Goods.Where(good => good.SellQuantity > 0 && !good.Relocation).OrderBy(good => good.Name, StringComparer.Ordinal))
                    {
                        var buy = destBook.Goods.FirstOrDefault(good => good.CargoId == sell.CargoId && good.BuyQuantity > 0);
                        if(buy == null)
                            continue;
                        any = true;
                        long units = Math.Min(sell.SellQuantity, buy.BuyQuantity);
                        string id = "pair-" + source.Id + "-" + dest.Id + "-" + sell.CargoId;
                        bool clicked = ImGui.Button(NameOf(source) + " to " + NameOf(dest) + ": " + sell.Name + " (" + units + ")###" + id);
                        if(!clicked)
                            continue;
                        if(trade && orderShip != null)
                            SubmitFleetCommand(new TradePairCommand(orderShip.Id, source.Id, dest.Id, sell.CargoId));
                        else if(!trade && orderShip != null)
                            SubmitFleetCommand(new HaulPairCommand(orderShip.Id, source.Id, dest.Id, sell.CargoId));
                        else if(!trade && selectedFleet != null)
                            SubmitFleetCommand(new FleetHaulContractCommand(selectedFleet.Id, source.Id, dest.Id, sell.CargoId));
                    }
                }
            }

            if(!any)
                ImGui.TextUnformatted(trade ? "No posted trade in this reach." : "No posted haul in this reach.");
        }

        sealed class Placed
        {
            public string Home = "";
            public Dictionary<int, string> SystemOf = new();
            public Dictionary<int, EntitySnapshot> ById = new();
        }

        Placed Place(IClientGalaxy galaxy, IEnumerable<EntitySnapshot> pool, bool widen)
        {
            var placed = new Placed { Home = SubjectSystemId() ?? "" };
            if(!widen)
            {
                foreach(var entity in pool)
                {
                    placed.ById[entity.Id] = entity;
                    placed.SystemOf[entity.Id] = placed.Home;
                }
                return placed;
            }

            var ids = LogisticsIds();
            if(ids.Count <= 1)
                ids = string.IsNullOrEmpty(placed.Home) ? ids : new[] { placed.Home };
            foreach(var systemId in ids)
            {
                var system = galaxy.GetSystem(systemId);
                if(system == null)
                    continue;
                foreach(var entity in system.Entities)
                {
                    if(entity.Relation == OwnerRelation.Hostile)
                        continue;
                    placed.ById[entity.Id] = entity;
                    placed.SystemOf[entity.Id] = system.SystemId;
                }
            }
            foreach(var entity in pool)
            {
                placed.ById[entity.Id] = entity;
                if(!placed.SystemOf.ContainsKey(entity.Id))
                    placed.SystemOf[entity.Id] = placed.Home;
            }
            return placed;
        }

        OrderBand? PairBand(EntitySnapshot colony, int otherId, Placed placed)
        {
            if(otherId >= 0 && otherId != colony.Id && placed.ById.TryGetValue(otherId, out var other))
                return BandOf(colony, other, placed);
            return null;
        }

        bool HasPartner(EntitySnapshot colony, int otherId, OrderBand band, Placed placed)
        {
            if(otherId >= 0 && otherId != colony.Id)
                return PairBand(colony, otherId, placed) == band;
            foreach(var candidate in placed.ById.Values)
            {
                if(candidate.Id == colony.Id || candidate.Kind != BodyKind.Colony)
                    continue;
                if(!candidate.HasView<CargoStorageView>() && !candidate.HasView<MarketView>())
                    continue;
                if(BandOf(colony, candidate, placed) == band)
                    return true;
            }
            return false;
        }

        static OrderBand? BandOf(EntitySnapshot left, EntitySnapshot right, Placed placed)
        {
            string home = placed.Home;
            string leftSystem = placed.SystemOf.TryGetValue(left.Id, out var leftId) ? leftId : home;
            string rightSystem = placed.SystemOf.TryGetValue(right.Id, out var rightId) ? rightId : home;
            if(leftSystem != home || rightSystem != home)
                return OrderBand.System;
            if(ShareWell(left, right, placed.ById))
                return OrderBand.Ship;
            return OrderBand.Well;
        }

        static bool ShareWell(EntitySnapshot left, EntitySnapshot right, Dictionary<int, EntitySnapshot> byId)
        {
            int a = BodyId(left);
            int b = BodyId(right);
            if(a == b)
                return true;
            if(!byId.TryGetValue(a, out var bodyA) || !byId.TryGetValue(b, out var bodyB))
                return false;
            int? parentA = ParentIdOf(bodyA);
            int? parentB = ParentIdOf(bodyB);
            if(parentB == a || parentA == b)
                return true;
            if(parentA == null || parentB == null || parentA != parentB)
                return false;
            return byId.TryGetValue(parentA.Value, out var parent) && ParentIdOf(parent) != null;
        }

        static int BodyId(EntitySnapshot colony)
            => colony.GetView<ColonyView>()?.PlanetEntityId ?? colony.Id;

        private void SelectTrip(int id)
        {
            if(tripTargetId != id)
            {
                moveOptions = new MoveOrderOptions();
                moveDayNote = "";
                moveSeenDay = int.MinValue;
                moveShownMode = "";
                moveCanPick = true;
                movePork.Reset();
                movePorkShip = int.MinValue;
            }
            tripTargetId = id;
            moveReject = null;
        }

        private string? MoveHint(int? shipId, EntitySnapshot target, IClientSystem system)
        {
            if(shipId == null)
                return null;
            var ship = system.GetEntity(shipId.Value);
            int? parent = ship != null ? ParentIdOf(ship) : selectedFleet?.OrbitingEntityId;
            return MoveTargetHints.Of(target, parent, system.SystemId, system.SystemId, NoJumpLinks);
        }

        // Radios edit the options before the one preview, so a click is not a wasted plan.
        // A porkchop cell click is the only second preview, and only when the cell changed.
        private void DisplayTrip(IClientGalaxy galaxy, int? shipId, int commandedId, bool plot, IClientSystem system)
        {
            if(shipId == null || tripTargetId < 0)
                return;
            var client = _uiState.GameClient;
            if(client == null)
                return;

            DateTime now = galaxy.Time.GameDateTime;
            int day = GameDay(now);
            var target = system.GetEntity(tripTargetId);

            ImGui.Separator();
            ImGui.TextUnformatted(target == null ? "Trip" : "Trip to " + DisplayName(target));

            var thrust = system.GetEntity(shipId.Value)?.GetView<ThrustView>();
            // The previewed ship's own warp drive. CanJump is the jump drive, not warp.
            var warpDrive = system.GetEntity(shipId.Value)?.GetView<WarpAbilityView>();
            bool canWarp = warpDrive != null;
            bool canNewton = thrust == null || thrust.ThrustNewtons != 0;
            double warpSpeed = warpDrive?.MaxSpeedMps ?? 0;
            ImGui.Text("Mode");
            ImGui.SameLine();
            Option("Auto###move-mode-auto", moveOptions.Mode == MoveDriveChoice.Auto, true, "",
                () => moveOptions = moveOptions with { Mode = MoveDriveChoice.Auto });
            Option("Warp###move-mode-warp", moveOptions.Mode == MoveDriveChoice.Warp, canWarp, "no warp drive",
                () => moveOptions = moveOptions with { Mode = MoveDriveChoice.Warp });
            Option("Newtonian###move-mode-newton", moveOptions.Mode == MoveDriveChoice.Newtonian, canNewton, "no reaction drive",
                () => moveOptions = moveOptions with { Mode = MoveDriveChoice.Newtonian });
            ImGui.NewLine();

            bool warpLeavesNow = moveOptions.Mode == MoveDriveChoice.Warp
                || (moveOptions.Mode == MoveDriveChoice.Auto && moveShownMode == "Warp");
            bool timingLive = !warpLeavesNow && (moveOptions.Mode == MoveDriveChoice.Newtonian
                || (moveOptions.Mode == MoveDriveChoice.Auto && moveShownMode == "Newtonian"));
            // Auto's first frame has no preview yet. Leave timing live so a Newtonian plan is not hidden.
            if(moveOptions.Mode == MoveDriveChoice.Auto && moveShownMode.Length == 0)
                timingLive = true;
            bool pickLive = timingLive && moveCanPick;
            ImGui.Text("Timing");
            ImGui.SameLine();
            // Warp leaves now. Show that radio selected, and leave the stored timing alone
            // so a switch back to Newtonian still has the window the player picked.
            Option("Best window###timing-best", !warpLeavesNow && moveOptions.Timing == DepartureTiming.BestWindow, timingLive, "warp leaves now",
                () => moveOptions = moveOptions with { Timing = DepartureTiming.BestWindow });
            Option("Depart now###timing-now", warpLeavesNow || moveOptions.Timing == DepartureTiming.DepartNow, timingLive, "warp leaves now",
                () => moveOptions = moveOptions with { Timing = DepartureTiming.DepartNow });
            Option("Pick###timing-pick", !warpLeavesNow && moveOptions.Timing == DepartureTiming.PickOnPorkchop, pickLive,
                timingLive ? "the porkchop cannot price this trip" : "warp leaves now",
                () => moveOptions = moveOptions with { Timing = DepartureTiming.PickOnPorkchop });
            ImGui.NewLine();

            bool showPork = timingLive && moveOptions.Timing == DepartureTiming.PickOnPorkchop;
            bool porkPriced = false;
            bool tripCost = false;
            if(showPork)
                porkPriced = EnsureMovePorkchop(system, shipId.Value, tripTargetId, now, out tripCost);

            TripPreview preview = moveSession.Get(shipId.Value, tripTargetId, day, moveOptions,
                options => client.PreviewMove(shipId.Value, tripTargetId, options));
            if(showPork)
                preview = DrawMovePorkchop(preview, client, shipId.Value, day, tripCost, porkPriced);

            if(day != moveSeenDay)
            {
                if(moveSeenDay != int.MinValue && moveWasFeasible && !preview.Feasible)
                    moveDayNote = "The day changed and this plan no longer fits.";
                else if(moveSeenDay != int.MinValue)
                    moveDayNote = "";
                moveSeenDay = day;
            }
            moveWasFeasible = preview.Feasible;
            moveShownMode = preview.Mode ?? "";
            moveCanPick = preview.CanPickWindow;

            if(!string.IsNullOrEmpty(preview.Mode))
                ImGui.TextUnformatted("Mode: " + preview.Mode);
            PlainText.Wrapped($"Δv {Stringify.Velocity(preview.DeltaV)}, have {Stringify.Velocity(preview.Have)}");
            if(preview.Feasible && preview.DepartInSeconds > 60 && preview.DepartInSeconds < 1e10)
                PlainText.Wrapped("Departure " + DateDisplay.FormatDateTime(now.AddSeconds(preview.DepartInSeconds)));
            if(preview.Feasible && preview.EtaSeconds > 0 && preview.EtaSeconds < 1e10)
                PlainText.Wrapped("Arrival " + DateDisplay.FormatDateTime(now.AddSeconds(preview.EtaSeconds)));

            foreach(var other in preview.Modes)
                PlainText.Wrapped(OtherModeLine(other, preview, warpSpeed));

            // Fixed-fit columns with horizontal scroll: in the narrow orders panel a stretch table squeezed every
            // column (and cut the dates); now each column keeps its width and the table scrolls sideways if needed.
            var cellPad = ImGui.GetStyle().CellPadding;
            float timingHeight = (preview.Timings.Count + 1) * (ImGui.GetTextLineHeight() + 2 * cellPad.Y + 1f)
                + ImGui.GetStyle().ScrollbarSize + 4f;
            if(preview.Timings.Count > 0 && ImGui.BeginTable("trip-timing", 6,
                (Styles.TableFlags & ~SizingPolicies) | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollX, new Vector2(0, timingHeight)))
            {
                ImGui.TableSetupColumn("Timing");
                ImGui.TableSetupColumn("Wait");
                // Fixed to the longest date the format setting can give, so the stretch columns can't squeeze it.
                ImGui.TableSetupColumn("Depart", ImGuiTableColumnFlags.WidthFixed,
                    DateDisplay.DateTimeColumnWidth(t => ImGui.CalcTextSize(t).X, padding: 2 * cellPad.X));
                ImGui.TableSetupColumn("Arrive");
                ImGui.TableSetupColumn("Δv");
                ImGui.TableSetupColumn("Fuel");
                ImGui.TableHeadersRow();
                TimingOffer? best = null;
                TimingOffer? departNow = null;
                foreach(var row in preview.Timings)
                {
                    if(row.Kind == DepartureTiming.BestWindow)
                        best = row;
                    if(row.Kind == DepartureTiming.DepartNow)
                        departNow = row;
                    ImGui.TableNextColumn();
                    string name = TimingName(row.Kind);
                    if(row.Kind == preview.Timing && row.Feasible)
                        name += "  will fly this";
                    ImGui.TextUnformatted(name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.WaitSeconds < 60 ? "0" : WaitText(row.WaitSeconds));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.WaitSeconds < 60 ? "now" : DateDisplay.FormatDateTime(now.AddSeconds(row.WaitSeconds)));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted("+" + WaitText(row.EtaSeconds));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Velocity(row.DeltaV));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(double.IsNaN(row.FuelKg) ? "—" : Stringify.Mass(row.FuelKg));
                }
                ImGui.EndTable();
                if(best != null && departNow != null && best.Feasible && departNow.Feasible
                    && best.DeltaV < departNow.DeltaV && departNow.DeltaV > 0)
                {
                    double saved = departNow.DeltaV - best.DeltaV;
                    double pct = 100.0 * saved / departNow.DeltaV;
                    ImGui.TextUnformatted($"Best window saves {saved:N0} m/s ({pct:N0}%) for a {WaitText(best.WaitSeconds)} wait");
                }
            }

            foreach(var leg in preview.Route)
            {
                double shown = leg.DeltaV;
                if(leg.Kind == "warp" && !(shown > 1) && warpSpeed > 1)
                    shown = warpSpeed;
                ImGui.TextUnformatted(leg.Kind + "  " + Stringify.Velocity(shown));
            }
            if(preview.LocalTransferAfterWarp)
                Grey("After the warp, a local transfer is planned on arrival");
            Grey(preview.TimingNote);
            Grey(moveDayNote);

            if(!preview.Feasible)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                if(!string.IsNullOrEmpty(preview.Reason))
                    PlainText.Wrapped(preview.Reason);
                ImGui.Text("Refused, nothing was started");
                ImGui.PopStyleColor();
                foreach(var alt in preview.Alternatives)
                {
                    string orbit = alt.Apoapsis > alt.Periapsis
                        ? $"{Stringify.Distance(alt.Periapsis)} × {Stringify.Distance(alt.Apoapsis)}"
                        : Stringify.Distance(alt.Periapsis);
                    string label = $"{alt.Label} {Stringify.Velocity(alt.DeltaV)} {orbit}###trip-{tripTargetId}-{alt.Periapsis:F0}-{alt.Apoapsis:F0}";
                    if(ImGui.SmallButton(label))
                        moveOptions = moveOptions with { Periapsis = alt.Periapsis, Apoapsis = alt.Apoapsis };
                }
            }

            ImGui.Text("Arrival");
            ImGui.SameLine();
            Option("Orbit###arrival-orbit", moveOptions.Arrival == ArrivalKind.Orbit, true, "",
                () => moveOptions = moveOptions with { Arrival = ArrivalKind.Orbit });
            Option("Flyby###arrival-flyby", moveOptions.Arrival == ArrivalKind.Flyby, false, "not built",
                () => { });
            Option("Stop###arrival-stop", moveOptions.Arrival == ArrivalKind.Stop, false, "not built",
                () => { });
            ImGui.NewLine();

            double lowM = target?.LowOrbitRadiusM() ?? 0;
            double periM = moveOptions.Periapsis > 0 ? moveOptions.Periapsis : lowM;
            double periKm = periM / 1000.0;
            double ecc = OrbitEccentricity(periM, moveOptions.Apoapsis);
            ImGui.SetNextItemWidth(160);
            if(ImGui.InputDouble("Periapsis (km)", ref periKm, 0, 0, "%.3f"))
            {
                double newPeri = Math.Max(0, periKm) * 1000.0;
                double newApo = ecc > 0 && newPeri > 0 ? ApoapsisFrom(newPeri, ecc) : 0;
                moveOptions = moveOptions with { Periapsis = newPeri, Apoapsis = newApo };
            }
            double eccMax = Math.Max(0.9, ecc);
            ImGui.SetNextItemWidth(160);
            if(ImGuiExt.SliderDouble("Eccentricity", ref ecc, 0, eccMax, "%.3f", ImGuiSliderFlags.AlwaysClamp))
            {
                double rp = moveOptions.Periapsis > 0 ? moveOptions.Periapsis : lowM;
                double ra = ecc <= 1e-4 ? 0 : ApoapsisFrom(rp, ecc);
                moveOptions = moveOptions with { Apoapsis = ra };
            }
            double apoM = moveOptions.Apoapsis > periM ? moveOptions.Apoapsis : periM;
            Grey("Apoapsis " + (apoM > 0 ? Stringify.Distance(apoM) : "—"));
            if((moveOptions.Periapsis != 0 || moveOptions.Apoapsis != 0) && ImGui.SmallButton("Low circular"))
                moveOptions = moveOptions with { Periapsis = 0, Apoapsis = 0 };

            bool canSend = preview.Feasible && moveOptions.Arrival == ArrivalKind.Orbit;
            if(!canSend)
                ImGui.BeginDisabled();
            if(ImGui.Button("Execute") && canSend)
            {
                SubmitMove(commandedId, tripTargetId, plot);
                // The order is queued: show the orders list at full width again, like Back.
                ordersLayout.OnOrderExecuted();
            }
            if(!canSend)
                ImGui.EndDisabled();

            if(!string.IsNullOrEmpty(moveReject))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                PlainText.Wrapped(moveReject);
                ImGui.PopStyleColor();
            }
        }

        private bool EnsureMovePorkchop(IClientSystem system, int shipId, int bodyId, DateTime now, out bool tripCost)
        {
            tripCost = false;
            if(!TryMovePorkchop(system, shipId, bodyId, out var shipKe, out var targetKe, out var departCost, out var arriveCost, out tripCost))
            {
                if(movePorkShip != int.MinValue)
                {
                    movePork.Reset();
                    movePorkShip = int.MinValue;
                }
                return false;
            }

            int day = GameDay(now);
            if(movePorkShip == shipId && movePorkBody == bodyId && movePorkDay == day)
                return true;
            movePork.Reset();
            movePorkShip = shipId;
            movePorkBody = bodyId;
            movePorkDay = day;
            if(!PorkchopPanel.TrySuggest(shipKe, targetKe, now, out double depart, out double tofMin, out double tofMax, out bool prograde))
            {
                movePorkShip = int.MinValue;
                return false;
            }
            movePork.Start(shipKe, targetKe, now, depart, tofMin, tofMax, 48, prograde, departCost, arriveCost);
            return true;
        }

        private static bool TryMovePorkchop(
            IClientSystem system, int shipId, int bodyId,
            out Pulsar4X.Orbital.KeplerElements shipKe,
            out Pulsar4X.Orbital.KeplerElements targetKe,
            out Func<Pulsar4X.Orbital.Vector3, Pulsar4X.Orbital.Vector3, double> departCost,
            out Func<Pulsar4X.Orbital.Vector3, Pulsar4X.Orbital.Vector3, double> arriveCost,
            out bool tripCost)
        {
            shipKe = default;
            targetKe = default;
            departCost = Pulsar4X.Orbital.TransferWindows.MagnitudeCost;
            arriveCost = departCost;
            tripCost = false;

            var ship = system.GetEntity(shipId);
            var target = system.GetEntity(bodyId);
            var shipOrbit = ship?.ResolveOrbit();
            var targetOrbit = target?.ResolveOrbit();
            if(shipOrbit == null || targetOrbit == null || !(shipOrbit.StandardGravParameter > 0) || !(targetOrbit.StandardGravParameter > 0))
                return false;

            if(shipOrbit.ParentId is int shipParent && targetOrbit.ParentId == shipParent)
            {
                shipKe = shipOrbit.ToKeplerElements();
                targetKe = targetOrbit.ToKeplerElements();
                return true;
            }

            if(shipOrbit.ParentId is not int planetId || !(shipOrbit.SemiMajorAxisM > 1))
                return false;
            var planetOrbit = system.GetEntity(planetId)?.ResolveOrbit();
            if(planetOrbit?.ParentId is not int starId || targetOrbit.ParentId != starId || !(planetOrbit.StandardGravParameter > 0))
                return false;
            double targetMass = target!.GetView<MassVolumeView>()?.MassKg ?? 0;
            double rp = target.LowOrbitRadiusM();
            if(!(targetMass > 0) || !(rp > 1))
                return false;

            double muPlanet = shipOrbit.StandardGravParameter;
            double rPark = shipOrbit.SemiMajorAxisM;
            double muTarget = Pulsar4X.Orbital.GeneralMath.StandardGravitationalParameter(targetMass);
            shipKe = planetOrbit.ToKeplerElements();
            targetKe = targetOrbit.ToKeplerElements();
            departCost = (vInf, _) => PorkBurn(vInf, v => Pulsar4X.Orbital.OrbitalMath.EscapeBurn(muPlanet, rPark, v));
            arriveCost = (vInf, _) => PorkBurn(vInf, v => Pulsar4X.Orbital.OrbitalMath.CaptureBurn(muTarget, v, rp));
            tripCost = true;
            return true;
        }

        private TripPreview DrawMovePorkchop(TripPreview preview, IGameClient client, int shipId, int day, bool tripCost, bool priced)
        {
            if(!priced)
            {
                ImGui.TextDisabled("the porkchop cannot price this trip");
                return preview;
            }
            movePork.Take();
            if(movePork.Scanning)
            {
                ImGui.Text("Scanning…");
                return preview;
            }
            if(movePork.Error.Length > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                PlainText.Wrapped(movePork.Error);
                ImGui.PopStyleColor();
            }
            if(movePork.Grid == null)
                return preview;

            movePork.MarkRule(preview.Have);
            float ceiling = preview.Have > 0 && double.IsFinite(preview.Have) ? (float)preview.Have : 1_000_000f;
            int beforeI = movePork.SelectedI;
            int beforeJ = movePork.SelectedJ;
            movePork.Draw(ceiling, tripCost);
            if((movePork.SelectedI == beforeI && movePork.SelectedJ == beforeJ)
                || movePork.Selected is not Pulsar4X.Orbital.TransferWindow cell)
                return preview;

            moveOptions = moveOptions with
            {
                PickedWindow = new WindowChoice(
                    cell.Depart,
                    cell.Arrive,
                    new Vec3(cell.DepartDeltaV.X, cell.DepartDeltaV.Y, cell.DepartDeltaV.Z),
                    new Vec3(cell.ArriveDeltaV.X, cell.ArriveDeltaV.Y, cell.ArriveDeltaV.Z))
            };
            return moveSession.Get(shipId, tripTargetId, day, moveOptions,
                options => client.PreviewMove(shipId, tripTargetId, options));
        }

        private void SubmitMove(int commandedId, int bodyId, bool plot)
        {
            tripTargetId = bodyId;
            GameCommand command = plot
                ? new GoToBodyCommand(commandedId, bodyId, moveOptions.Periapsis, moveOptions.Apoapsis,
                    moveOptions.Mode, moveOptions.Timing, moveOptions.PickedWindow, moveOptions.Arrival)
                : new MoveToBodyCommand(commandedId, bodyId, moveOptions.Periapsis, moveOptions.Apoapsis,
                    moveOptions.Mode, moveOptions.Timing, moveOptions.PickedWindow, moveOptions.Arrival);
            var task = _uiState.GameClient?.SubmitCommandAsync(command);
            if(task != null && task.IsCompleted)
                moveReject = task.Result.Accepted ? null : task.Result.RejectionReason;
        }

        private static void Option(string label, bool on, bool enabled, string tip, Action pick)
        {
            if(!enabled)
                ImGui.BeginDisabled();
            if(ImGui.RadioButton(label, on) && enabled)
                pick();
            if(!enabled)
            {
                ImGui.EndDisabled();
                if(tip.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(tip);
            }
            ImGui.SameLine();
        }

        private static void Grey(string text)
        {
            if(string.IsNullOrEmpty(text))
                return;
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            PlainText.Wrapped(text);
            ImGui.PopStyleColor();
        }

        private static string OtherModeLine(ModeOffer other, TripPreview preview, double warpSpeed)
        {
            double dv = other.Mode == "Warp" && !(other.DeltaV > 1) && warpSpeed > 1 ? warpSpeed : other.DeltaV;
            if(other.Feasible && preview.Feasible && other.EtaSeconds + 60 < preview.EtaSeconds)
            {
                double sooner = preview.EtaSeconds - other.EtaSeconds;
                return $"{other.Mode} would arrive {WaitText(sooner)} sooner, {Stringify.Velocity(dv)}";
            }
            if(other.Feasible && other.Mode == "Warp")
                return $"Warp leaves now, arrives in {WaitText(other.EtaSeconds)}, {Stringify.Velocity(dv)}";
            if(other.Feasible && other.Mode == "Newtonian")
                return $"Newtonian would need {Stringify.Velocity(other.DeltaV)}, arrive in {WaitText(other.EtaSeconds)}";
            return string.IsNullOrEmpty(other.Reason) ? other.Mode : $"{other.Mode}: {other.Reason}";
        }

        private static double OrbitEccentricity(double periapsis, double apoapsis)
        {
            if(!(periapsis > 0) || !(apoapsis > periapsis))
                return 0;
            double e = (apoapsis - periapsis) / (apoapsis + periapsis);
            return double.IsFinite(e) && e > 0 ? e : 0;
        }

        private static double ApoapsisFrom(double periapsis, double eccentricity)
        {
            if(!(periapsis > 0) || !(eccentricity > 0) || eccentricity >= 1)
                return 0;
            return periapsis * (1 + eccentricity) / (1 - eccentricity);
        }

        private static string TimingName(DepartureTiming kind) => kind switch
        {
            DepartureTiming.DepartNow => "Depart now",
            DepartureTiming.PickOnPorkchop => "Pick",
            _ => "Best window",
        };

        // Same words as TransferPlanner.FormatWait. The client cannot reference the engine.
        private static string WaitText(double seconds)
        {
            if(!double.IsFinite(seconds) || seconds < 60)
                return "under a minute";
            if(seconds < 3600)
                return $"{Math.Max(1, (int)Math.Round(seconds / 60.0))} min";
            if(seconds < 86400)
            {
                int hours = (int)(seconds / 3600.0);
                int minutes = (int)Math.Round((seconds - hours * 3600.0) / 60.0);
                if(minutes == 60)
                {
                    hours++;
                    minutes = 0;
                }
                return minutes == 0 ? $"{hours} h" : $"{hours} h {minutes} min";
            }
            return $"{Math.Max(1, (int)Math.Round(seconds / 86400.0))} d";
        }

        private static int GameDay(DateTime now) => (int)(now.Date - DateTime.UnixEpoch).TotalDays;

        private static double PorkBurn(Pulsar4X.Orbital.Vector3 vInf, Func<double, double> burn)
        {
            double v = vInf.Length();
            if(!(v > 1) || !double.IsFinite(v))
                return double.NaN;
            double dv = burn(v);
            return double.IsFinite(dv) && dv >= 0 ? dv : double.NaN;
        }

        /// <summary>Every submit's result is shown: a refusal (cause and fix) appears under the orders for the unit it targeted.</summary>
        private void SubmitFleetCommand(GameCommand command)
            => submitNotice.Watch(command.TargetEntityId, _uiState.GameClient?.SubmitCommandAsync(command));

        /// <summary>
        /// The command block (docs/plans/bridge-levels-review.md): level and who runs the unit, survey vs trade reach side by side,
        /// what limits the reach, and the Flag Bridge with its Flag Officer and the "fills captains" checkbox. All from the engine gate.
        /// </summary>
        private void DisplayCommandRows(CommandView? command)
        {
            if (command == null || string.IsNullOrEmpty(command.Level))
                return;
            DisplayHelpers.PrintRow("Command", command.Line,
                tooltipTwo: "Automated: no Ship Bridge. Helm: empty chair, plot actions. Ship: a captain takes ship goals. "
                    + "Well, System, Sector: a Flag Officer on a Flag Bridge (a Command Room with a rated Flag Deck) takes fleet goals.");
            DisplayHelpers.PrintRow("Reach", "Survey: " + command.SurveyReach + "   Trade: " + command.TradeReach,
                tooltipTwo: "Trade and haul reach one step further than survey: a trade joins two ends.");
            if (!string.IsNullOrEmpty(command.Limit))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.Text("Limited by");
                ImGui.PopStyleColor();
                ImGui.NextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                PlainText.Wrapped(command.Limit);
                ImGui.PopStyleColor();
                ImGui.NextColumn();
                ImGui.Separator();
            }
            if (command.FlagHolderId is not int holderId)
                return;

            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text("Flag Bridge");
            ImGui.PopStyleColor();
            ImGui.NextColumn();
            string where = command.HeadquartersId == holderId ? " at HQ " : " on ";
            ImGui.TextUnformatted(command.FlagRated + (command.FlagWorking ? "" : " (disabled)") + where + (command.FlagHolderName ?? "#" + holderId));
            string officer = command.FlagOfficerId == null ? "Seat a Flag Officer" : "Flag Officer: " + command.FlagOfficerName + " (rank " + command.FlagOfficerRank + ")";
            if (ImGui.SmallButton(officer + "###flag-officer-" + holderId))
                flagChooserHolderId = holderId;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(FlagOfficerTip);
            bool autofill = command.AutofillCaptains;
            if (ImGui.Checkbox("Flag Officer fills captains###flag-autofill-" + holderId, ref autofill))
                SubmitFleetCommand(new SetFlagAutofillCommand(holderId, autofill));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fills empty captain chairs in the fleet from free navy officers, highest rank first.");
            ImGui.NextColumn();
            ImGui.Separator();
        }

        private void DisplayFlagOfficerChooser(IClientGalaxy galaxy)
        {
            if (flagChooserHolderId is not int holderId)
                return;
            var navy = galaxy.Commanders
                .Where(commander => commander.Kind == CommanderKind.Navy)
                .OrderBy(commander => commander.Name, StringComparer.Ordinal)
                .ToList();
            var holder = FindShip(galaxy, holderId);
            int current = (selectedFleet?.Command.FlagHolderId == holderId ? selectedFleet.Command.FlagOfficerId : null)
                ?? (holder?.Command.FlagOfficerId) ?? -1;
            string post = holder == null || string.IsNullOrEmpty(holder.Name) ? "Flag Officer" : "Flag Officer on " + holder.Name;
            PersonAssignmentWindow.GetInstance().Present(
                "Assign Flag Officer",
                post,
                () => navy,
                current,
                selected => SubmitFleetCommand(new AssignFlagOfficerCommand(holderId, selected)),
                () => SubmitFleetCommand(new AssignFlagOfficerCommand(holderId, -1)),
                () => flagChooserHolderId = null,
                OfficerRow);
        }

        /// <summary>The collapsed orders drawer: a toggle to peek at the queue, and how many orders it holds.</summary>
        private void DisplayOrdersDrawerStrip()
        {
            if (ImGui.Button(">##orders-drawer", new Vector2(-1, 0)))
                ordersLayout.ToggleDrawer();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show the orders list");
            int count = orderShip?.Orders.Count ?? selectedFleet?.Orders.Count ?? 0;
            ImGui.TextUnformatted(count.ToString());
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(count == 1 ? "1 order queued" : count + " orders queued");
            if (ImGui.Button("X##orders-drawer-back", new Vector2(-1, 0)))
                ordersLayout.Reset();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Back: stop editing and restore the orders list. Queued orders are kept.");
        }

        /// <summary>The drawer pulled open while editing: fold it away again, or go back to the normal layout.</summary>
        private void DisplayOrdersDrawerBar()
        {
            if (ImGui.Button("<##orders-drawer"))
                ordersLayout.ToggleDrawer();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Hide the orders list");
            ImGui.SameLine();
            if (ImGui.Button("Back##orders-drawer-back"))
                ordersLayout.Reset();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Stop editing and restore the orders list. Queued orders are kept.");
            ImGui.Separator();
        }

        private void DisplayOrders()
        {
            if(selectedFleet == null && orderShip == null)
                return;

            bool shipActionsOnly = orderShip != null && !ShipHasCaptain(orderShip);
            string header = orderShip != null ? orderShip.Name : "Fleet orders";
            GoalSnapshot? goal = orderShip != null ? orderShip.Goal : selectedFleet?.Goal;
            IReadOnlyList<OrderSnapshot> orders = orderShip != null
                ? orderShip.Orders
                : selectedFleet?.Orders ?? Array.Empty<OrderSnapshot>();
            int holderId = orderShip?.Id ?? selectedFleet!.Id;

            DisplayHelpers.Header(header);
            if (!shipActionsOnly && HasGoal(goal))
            {
                if (ImGui.BeginTable("SubjectGoal", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Goal", ImGuiTableColumnFlags.None, 0.4f);
                    ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.6f);
                    ImGui.TableHeadersRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(goal!.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(goal.Status);
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip(goal.Message);
                    ImGui.EndTable();
                }
                if (CanCancelGoal(goal))
                {
                    if (ImGui.Button("Cancel now"))
                        SubmitFleetCommand(new CancelGoalCommand(holderId, CancelTiming.Now));
                    ImGui.SameLine();
                    if (ImGui.Button("Cancel when convenient"))
                        SubmitFleetCommand(new CancelGoalCommand(holderId, CancelTiming.WhenConvenient));
                }
            }

            if (orders.Count == 0)
            {
                ImGui.Text("None");
            }
            else if (ImGui.BeginTable("SubjectOrders", 4, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.None, 0.55f);
                ImGui.TableSetupColumn("Pause", ImGuiTableColumnFlags.None, 0.15f);
                ImGui.TableSetupColumn("Cancel", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableHeadersRow();

                for (int i = 0; i < orders.Count; i++)
                {
                    var order = orders[i];
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((i + 1).ToString());
                    ImGui.TableNextColumn();
                    // Progress is null while waiting for stock (and for any unknown order); the bar stays hidden.
                    bool hasPhase = !string.IsNullOrEmpty(order.PhaseText);
                    OrderRowProgress.DrawBehindLabel(order.Progress, OrderRowProgress.LabelLines(order));
                    string caption = WaitOrderUi.OrderLabel(order);
                    if (order.IsEditableManeuver && orderShip != null && orderShip.SystemId.Length > 0)
                    {
                        if (ImGui.Selectable(caption + "##edit-" + i))
                            _uiState.OpenManeuverPanelForOrder(orderShip.Id, orderShip.SystemId, order);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Click to edit or delete this order");
                    }
                    else
                    {
                        ImGui.TextUnformatted(caption);
                        if (ImGui.IsItemHovered())
                        {
                            string tip = order.IsWaiting && !string.IsNullOrEmpty(order.StatusText)
                                ? order.StatusText
                                : (order.IsRunning ? "Running" : order.IsFinished ? "Finished" : order.Details ?? "");
                            if (tip.Length > 0)
                            {
                                ImGui.BeginTooltip();
                                ImGui.TextUnformatted(tip);
                                ImGui.EndTooltip();
                            }
                        }
                    }
                    if (hasPhase)
                        OrderRowProgress.PhaseLine(order.PhaseText, order.PhaseProgress);
                    ImGui.TableNextColumn();
                    if (order.OrderId.Length > 0)
                    {
                        bool pause = order.PauseOnAction;
                        if (ImGui.Checkbox("##pause-" + order.OrderId, ref pause))
                        {
                            SubmitFleetCommand(new SetOrderPauseCommand(holderId, order.OrderId, pause));
                        }
                    }
                    ImGui.TableNextColumn();
                    if (order.OrderId.Length > 0 && ImGui.SmallButton("Cancel##" + order.OrderId))
                        SubmitFleetCommand(new CancelOrderCommand(holderId, order.OrderId));
                }

                ImGui.EndTable();
            }
        }

        private void DisplayInspectedShip(IClientGalaxy galaxy, EntitySnapshot ship, string systemId)
        {
            if (ImGui.BeginChild("InspectShip"))
            {
                ImGui.BeginTabBar("InspectShipTabBar", ImGuiTabBarFlags.None);
                if (ImGui.BeginTabItem("Summary"))
                {
                    Vector2 size = ImGui.GetContentRegionAvail();
                    if (ImGui.BeginChild("InspectShipSummary", size, ImGuiChildFlags.AlwaysUseWindowPadding))
                    {
                        if (ImGui.CollapsingHeader("Ship", ImGuiTreeNodeFlags.DefaultOpen))
                        {
                            ImGui.TextDisabled("Not your ship. View only.");
                            ImGui.Columns(2, "##inspect-ship-summary", true);

                            string name = ship.GetView<NameView>()?.Name ?? "Unknown ship";
                            DisplayHelpers.PrintRow("Name", name);
                            DisplayHelpers.PrintRow("Owner", ForeignEntities.FactionName(galaxy.Stances, ship.FactionId));

                            var shipView = ship.GetView<ShipView>();
                            string design = string.IsNullOrEmpty(shipView?.DesignName) ? "-" : shipView!.DesignName;
                            DisplayHelpers.PrintRow("Design", design);
                            string captain = string.IsNullOrEmpty(shipView?.CommanderName) ? "Unknown" : shipView!.CommanderName!;
                            DisplayHelpers.PrintRow("Captain", captain);
                            if (shipView != null && shipView.TotalComponents > 0)
                            {
                                DisplayHelpers.PrintRow("Status",
                                    shipView.OperationalComponents + " / " + shipView.TotalComponents + " components");
                            }

                            string systemName = galaxy.GetSystem(systemId)?.Name ?? "Unknown";
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                            ImGui.Text("Current System");
                            ImGui.PopStyleColor();
                            ImGui.NextColumn();
                            if (ImGui.SmallButton(systemName + "##inspect-system"))
                                _uiState.SetActiveSystem(systemId);
                            ImGui.NextColumn();
                            ImGui.Separator();

                            int? parentId = ship.GetView<PositionView>()?.ParentId;
                            var parent = parentId is int pid ? galaxy.GetSystem(systemId)?.GetEntity(pid) : null;
                            if (parent != null)
                            {
                                string parentName = parent.GetView<NameView>()?.Name ?? "Unknown";
                                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                                ImGui.Text("Orbiting");
                                ImGui.PopStyleColor();
                                ImGui.NextColumn();
                                if (ImGui.SmallButton(parentName + "##inspect-orbit"))
                                    _uiState.EntityClicked(parent.Id, systemId, MouseButtons.Primary);
                                ImGui.NextColumn();
                                ImGui.Separator();
                            }

                            string activity = "Unknown";
                            if (ship.GetView<OrdersView>() is { } orders)
                            {
                                activity = "Idle";
                                if (orders.goal.Name.Length > 0)
                                    activity = orders.goal.Name;
                                else if (orders.Orders.Count > 0)
                                    activity = orders.Orders[0].Name;
                            }
                            DisplayHelpers.PrintRow("Activity", activity, separator: false);
                            ImGui.Columns(1);
                        }

                        if (ship.GetView<CargoStorageView>() is { } cargo
                            && ImGui.CollapsingHeader("Cargo", ImGuiTreeNodeFlags.DefaultOpen))
                        {
                            cargo.Display(ship.Id, _uiState, readOnly: true);
                        }
                    }
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
            ImGui.EndChild();
        }

        const float SideBySideWidth = 1100f;

        /// <summary>About how many rows the fleet table draws, so a short table does not take a large part of the panel.</summary>
        private static int FleetRowCount(IClientGalaxy galaxy)
        {
            int rows = 1 + galaxy.UnattachedShips.Count;
            foreach (var fleet in galaxy.Fleets)
                rows += Count(fleet);
            return rows;

            static int Count(FleetSnapshot fleet) => 1 + fleet.Ships.Count + fleet.SubFleets.Sum(Count);
        }

        /// <summary>
        /// Every fleet and ship as a table: the tree in the first column (drag, drop and right-click as before), then where it is,
        /// what it is doing now and how many orders it has queued.
        /// </summary>
        enum ListFilter { All, Idle, NoCaptain }
        ListFilter _listFilter = ListFilter.All;
        string _listSearch = "";
        /// <summary>Set while drawing the list: fleets start open only when the whole tree fits the box.</summary>
        bool _listFits;

        static bool IsIdle(ShipSnapshot ship) => !ship.Automated && !HasGoal(ship.Goal) && !ship.Orders.Any(o => !o.IsFinished);

        /// <summary>The ship shows under the list's search and filter.</summary>
        bool ShipShown(ShipSnapshot ship)
        {
            if (_listFilter == ListFilter.Idle && !IsIdle(ship)) return false;
            if (_listFilter == ListFilter.NoCaptain && !(ship.NoCaptain && !ship.Automated)) return false;
            string search = _listSearch.Trim();
            return search.Length == 0 || ship.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                   || (ship.DesignName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false);
        }

        bool FleetNameHit(FleetSnapshot fleet)
            => _listFilter == ListFilter.All && _listSearch.Trim().Length > 0 && fleet.Name.Contains(_listSearch.Trim(), StringComparison.CurrentCultureIgnoreCase);

        /// <summary>Test hook: turn the No captain filter on or off.</summary>
        internal void SetListFilterForTest(bool noCaptain) => _listFilter = noCaptain ? ListFilter.NoCaptain : ListFilter.All;

        bool Narrowed => _listFilter != ListFilter.All || _listSearch.Trim().Length > 0;

        static IEnumerable<ShipSnapshot> FleetShips(FleetSnapshot fleet) => fleet.Ships.Concat(fleet.SubFleets.SelectMany(FleetShips));

        bool FleetShown(FleetSnapshot fleet)
        {
            if (!Narrowed) return true;
            string search = _listSearch.Trim();
            bool nameHit = _listFilter == ListFilter.All && search.Length > 0 && fleet.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase);
            return nameHit || FleetShips(fleet).Any(ShipShown);
        }

        /// <summary>Search and the Idle and No captain filters, over the list.</summary>
        private void ListFilters(IClientGalaxy galaxy)
        {
            var all = galaxy.Fleets.SelectMany(FleetShips).Concat(galaxy.UnattachedShips).ToList();
            int idle = all.Count(IsIdle), noCaptain = all.Count(s => s.NoCaptain && !s.Automated);
            ImGui.SetNextItemWidth(MathF.Max(120, ImGui.GetContentRegionAvail().X - 250));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.InputTextWithHint("##fleet-search", "Search ships, designs, fleets", ref _listSearch, 64);
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
            ImGui.SameLine(0, 8);
            if (Kit.Chip("Idle##fleet-idle", _listFilter == ListFilter.Idle, idle, idle > 0 ? Kit.Accent : null))
                _listFilter = _listFilter == ListFilter.Idle ? ListFilter.All : ListFilter.Idle;
            Kit.Tip("Ships with nothing queued. Click again to show all.");
            ImGui.SameLine(0, 6);
            if (Kit.Chip("No captain##fleet-nocap", _listFilter == ListFilter.NoCaptain, noCaptain, noCaptain > 0 ? Kit.Warning : null))
                _listFilter = _listFilter == ListFilter.NoCaptain ? ListFilter.All : ListFilter.NoCaptain;
            Kit.Tip("Ships waiting for a captain: they take plotted moves only. Click again to show all.");
        }

        private void DisplayFleetList(IClientGalaxy galaxy)
        {
            ListFilters(galaxy);
            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            // Fleets start open only when every row fits the box; past that they start closed, one row each.
            _listFits = (FleetRowCount(galaxy) + 2) * ListRowHeight <= windowContentSize.Y;
            var tableFlags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoBordersInBody;
            Kit.PushInherited();
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 8));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginTable("##fleet-table", 4, tableFlags, new Vector2(0, windowContentSize.Y)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Fleet / ship", ImGuiTableColumnFlags.NoHide, 0.40f);
                ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.None, 0.20f);
                ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.None, 0.30f);
                ImGui.TableSetupColumn("Orders", ImGuiTableColumnFlags.None, 0.10f);
                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                foreach (var (head, right) in new[] { ("FLEET / SHIP", false), ("WHERE", false), ("NOW", false), ("QUEUED", true) })
                {
                    ImGui.TableNextColumn();
                    var p = ImGui.GetCursorScreenPos();
                    float w = ImGui.GetContentRegionAvail().X;
                    float tw = Kit.Measure(head, Kit.SmallPx).X;
                    Kit.TextAt(new Vector2(right ? p.X + w - tw : p.X, p.Y), head, Kit.Faint, Kit.SmallPx);
                    ImGui.Dummy(new Vector2(MathF.Max(1, w), 14));
                    ImGui.GetWindowDrawList().AddLine(new Vector2(p.X - 6, p.Y + 22), new Vector2(p.X + w + 6, p.Y + 22), Kit.U32(Kit.Line));
                }

                // We need a drop target here so nested items can be un-nested to the root of the tree
                DisplayEmptyDropTarget();

                foreach(var fleet in galaxy.Fleets)
                {
                    if (FleetShown(fleet))
                        DisplayFleetItem(fleet);
                }

                var unattached = Narrowed ? galaxy.UnattachedShips.Where(ShipShown).ToList() : galaxy.UnattachedShips;
                if (!Narrowed || unattached.Count > 0)
                    DisplayUnassignedBranch(unattached);

                if (inspectShip != null)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    string factionName = ForeignEntities.FactionName(galaxy.Stances, inspectShip.FactionId);
                    if (ImGui.TreeNodeEx(factionName + "###inspect-faction", ImGuiTreeNodeFlags.DefaultOpen))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        string shipName = inspectShip.GetView<NameView>()?.Name ?? "Unknown ship";
                        ImGui.TreeNodeEx(shipName + "###inspect-ship-" + inspectShip.Id,
                            ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.Selected);
                        ImGui.TreePop();
                    }
                }

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.InvisibleButton("invis-droptarget", new Vector2(Math.Max(1f, ImGui.GetContentRegionAvail().X), 24f));
                DisplayEmptyDropTarget();
                ImGui.EndTable();
            }
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
            Kit.PopInherited();
        }

        private void DisplayFleetItem(FleetSnapshot fleet)
        {
            ImGui.PushID(fleet.Id.ToString());
            string name = fleet.Name;
            bool hasChildren = fleet.SubFleets.Count > 0 || fleet.Ships.Count > 0;
            // The arrow, or a double-click, opens the fleet. A single click on the name only selects it.
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAllColumns;
            // Open when it all fits, when a search or filter is on, or when it holds the ship being brought into view.
            if (Narrowed || (scrollToShipId is { } goTo && FleetShips(fleet).Any(sh => sh.Id == goTo)))
                ImGui.SetNextItemOpen(true);
            else
                ImGui.SetNextItemOpen(_listFits, ImGuiCond.Once);
            if(!hasChildren)
                flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;

            // A ship subject owns the pane. The fleet row stays unselected until it is clicked again.
            if(selectedFleetId == fleet.Id && orderShipId == null)
            {
                flags |= ImGuiTreeNodeFlags.Selected;
            }

            string description = "";

            if(fleet.Orders.Count == 0)
            {
                description = "No Orders";
            }
            else
            {
                foreach(var order in fleet.Orders)
                {
                    description += order.Name + "\n";
                }
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool isTreeOpen = ImGui.TreeNodeEx(name, flags);
            if(ImGui.IsItemHovered())
                DisplayHelpers.DescriptiveTooltip(name, "Fleet", description + "\nDouble-click to rename.");
            bool rowClicked = ImGui.IsItemClicked();
            bool rowHovered = ImGui.IsItemHovered();
            if(rowClicked)
                SelectFleet(fleet.Id);
            if(rowHovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                RenameWindow.GetInstance().SetTarget(fleet.Id, fleet.Name);
                RenameWindow.GetInstance().SetActive(true);
            }
            DisplayContextMenu(fleet);
            DisplayDropSource(fleet.Id, name);
            DisplayFleetDropTarget(fleet);
            // After the menu and drag hooks, which attach to the tree node. Closed, the row says what is inside: how many ships, and how many wait for orders or a captain.
            if (!isTreeOpen && hasChildren)
            {
                var ships = FleetShips(fleet).ToList();
                ImGui.SameLine(0, 8);
                Kit.Small(ships.Count == 1 ? "1 ship" : $"{ships.Count} ships", Kit.Faint);
                int noCap = ships.Count(sh => sh.NoCaptain && !sh.Automated);
                if (noCap > 0)
                {
                    ImGui.SameLine(0, 6);
                    Kit.Pill($"{noCap} no captain", Kit.Warning);
                    Kit.Tip("Ships here waiting for a captain: they take plotted moves only.");
                }
            }

            RowInfo(fleet.OrbitingName ?? fleet.SystemName ?? "", fleet.Goal, fleet.Orders);

            if(hasChildren && isTreeOpen)
            {
                foreach(var ship in fleet.Ships)
                    if (ShipShown(ship) || (Narrowed && FleetNameHit(fleet)))
                        DisplayFleetShip(fleet, ship);
                foreach(var subFleet in fleet.SubFleets)
                    if (FleetShown(subFleet))
                        DisplayFleetItem(subFleet);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }

        private void DisplayFleetShip(FleetSnapshot fleet, ShipSnapshot ship)
        {
            ImGui.PushID("ship-" + ship.Id);
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAllColumns;
            bool checkedForDrag = selectedFleetId == fleet.Id && selectedShips.TryGetValue(ship.Id, out var selected) && selected;
            if(checkedForDrag || orderShipId == ship.Id)
                flags |= ImGuiTreeNodeFlags.Selected;

            string name = ship.Id == fleet.FlagshipId ? ship.Name + " (flagship)" : ship.Name;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TreeNodeEx($"{name}###fleet-ship-{ship.Id}", flags);
            if (scrollToShipId == ship.Id)
            {
                ImGui.SetScrollHereY(0.5f);
                scrollToShipId = null;
            }
            if(ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                if(selectedFleetId != fleet.Id)
                    SelectFleet(fleet.Id);
                if(!selectedShips.ContainsKey(ship.Id))
                    selectedShips[ship.Id] = false;
                selectedShips[ship.Id] = !selectedShips[ship.Id];
                // SelectFleet clears the ship subject. Put it back: the pane follows the ship.
                orderShipId = ship.Id;
                autoSelectFirstFleet = false;
            }
            DisplayHelpers.ShipTooltip(ship);
            DisplayShipContextMenu(selectedShips, ship, fleet);
            DisplayShipDropSource(ship, selectedFleetId == fleet.Id ? selectedShips : null);
            // A ship row accepts ships only. A fleet dropped here must not nest under this fleet.
            DisplayShipDropTarget(fleet);
            // Recompute from the live entity view each frame (same CrewRules check as the Crew tab).
            // The fleet-tree ShipSnapshot is only refreshed on FleetsChanged, so it can stay
            // under-crewed after a top-up or a refit.
            var live = LiveShipView(ship);
            if (CrewRules.FleetCrewWarning(live, ship))
            {
                int aboard = live?.CrewAboard ?? ship.CrewAboard;
                int required = live?.CrewRequired ?? ship.CrewRequired;
                ImGui.SameLine(0, 6);
                Kit.Pill("crew", Kit.Warning);
                Kit.Tip("Under-crewed: " + aboard.ToString("N0") + " of " + required.ToString("N0") + " crew aboard.");
            }
            if (live?.NoCaptain ?? ship.NoCaptain)
            {
                ImGui.SameLine(0, 6);
                Kit.Pill("no captain", Kit.Warning);
                Kit.Tip("No captain: it takes plotted moves only.");
            }
            RowInfo(ShipWhere(ship), ship.Goal, ship.Orders);
            ImGui.PopID();
        }

        /// <summary>The Where, Now and Orders cells of a fleet or ship row.</summary>
        private static void RowInfo(string where, GoalSnapshot? goal, IReadOnlyList<OrderSnapshot> orders)
        {
            ImGui.TableNextColumn();
            Kit.TextFit(ImGui.GetCursorScreenPos(), where, ImGui.GetContentRegionAvail().X, Kit.Muted, Kit.SmallPx + 1);
            ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight()));
            ImGui.TableNextColumn();
            // A goal with no name is no goal: fall back to the first queued order.
            if (!HasGoal(goal))
                goal = null;
            string now = goal != null ? goal.Name : orders.FirstOrDefault(o => !o.IsFinished)?.Name ?? "";
            var colour = goal?.Status is "Failing" ? Kit.Danger : goal?.Status is "Holding" ? Kit.Warning : Kit.Text;
            Kit.TextFit(ImGui.GetCursorScreenPos(), now.Length == 0 ? "idle" : now, ImGui.GetContentRegionAvail().X,
                now.Length == 0 ? Kit.Faint : colour, Kit.SmallPx + 1);
            ImGui.Dummy(new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), ImGui.GetTextLineHeight()));
            if (goal != null && ImGui.IsItemHovered())
                PlainText.Tooltip(GoalTip(goal) is { Length: > 0 } tip ? $"{goal.Status}: {tip}" : goal.Status);
            ImGui.TableNextColumn();
            int queued = orders.Count(o => !o.IsFinished);
            if (queued > 0)
            {
                string text = queued.ToString();
                float w = ImGui.GetContentRegionAvail().X;
                Kit.TextAt(ImGui.GetCursorScreenPos() + new Vector2(w - Kit.Measure(text, Kit.SmallPx + 1).X, 0), text, Kit.Muted, Kit.SmallPx + 1);
            }
        }

        /// <summary>The body the ship is at, from its live entity; its system's name when it is between bodies.</summary>
        private string ShipWhere(ShipSnapshot ship)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            var system = galaxy?.GetSystem(string.IsNullOrEmpty(ship.SystemId) ? _uiState.SelectedStarSystemId : ship.SystemId);
            var entity = system?.GetEntity(ship.Id);
            if (entity?.GetView<TowView>()?.TowedByEntityId is { } tugId && system!.GetEntity(tugId) is { } tug)
                entity = tug; // in tow: wherever its tug is
            if (entity != null && Navigation.ParentOf(entity) is { } parentId && system!.GetEntity(parentId) is { } parent
                && parent.Kind != BodyKind.Ship)
                return parent.GetView<NameView>()?.Name ?? "";
            return galaxy?.KnownSystems.FirstOrDefault(k => k.SystemId == ship.SystemId)?.Name ?? "";
        }

        /// <summary>The entity <see cref="ShipView"/> the Crew tab uses, or null if it is not in the galaxy yet.</summary>
        private ShipView? LiveShipView(ShipSnapshot ship)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null)
                return null;
            string systemId = string.IsNullOrEmpty(ship.SystemId) ? _uiState.SelectedStarSystemId : ship.SystemId;
            if (string.IsNullOrEmpty(systemId))
                return null;
            return galaxy.GetSystem(systemId)?.GetEntity(ship.Id)?.GetView<ShipView>();
        }

        private void DisplayUnassignedBranch(IReadOnlyList<ShipSnapshot> ships)
        {
            var flags = ImGuiTreeNodeFlags.DefaultOpen;
            if(ships.Count == 0)
                flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool open = ImGui.TreeNodeEx("Unassigned###unassigned-ships", flags);
            DisplayUnassignedDropTarget();
            if(ships.Count > 0 && open)
            {
                foreach(var ship in ships)
                    DisplayUnassignedShip(ship);
                ImGui.TreePop();
            }
        }

        private void DisplayUnassignedShip(ShipSnapshot ship)
        {
            ImGui.PushID("loose-" + ship.Id);
            if(!selectedUnattachedShips.ContainsKey(ship.Id))
                selectedUnattachedShips[ship.Id] = false;

            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAllColumns;
            if(selectedUnattachedShips[ship.Id] || orderShipId == ship.Id)
                flags |= ImGuiTreeNodeFlags.Selected;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TreeNodeEx($"{ship.Name}###loose-ship-{ship.Id}", flags);
            if(ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                selectedUnattachedShips[ship.Id] = !selectedUnattachedShips[ship.Id];
                OrderShip(ship.Id);
            }
            DisplayHelpers.ShipTooltip(ship);
            DisplayShipContextMenu(selectedUnattachedShips, ship, owner: null);
            DisplayShipDropSource(ship, selectedUnattachedShips);
            DisplayUnassignedDropTarget();
            RowInfo(ShipWhere(ship), ship.Goal, ship.Orders);
            ImGui.PopID();
        }

        private void DisplayContextMenu(FleetSnapshot fleet)
        {
            if(ImGui.BeginPopupContextItem())
            {
                if(ImGui.MenuItem("Rename"))
                {
                    RenameWindow.GetInstance().SetTarget(fleet.Id, fleet.Name);
                    RenameWindow.GetInstance().SetActive(true);
                }
                ImGui.Separator();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                // A submenu, so a stray click cannot disband: the second click confirms.
                if(ImGui.BeginMenu("Disband###delete-" + fleet.Id))
                {
                    ImGui.PopStyleColor();
                    if(ImGui.MenuItem($"Yes, disband {fleet.Name}"))
                    {
                        SubmitFleetCommand(new DisbandFleetCommand(fleet.Id));
                        SelectFleet(null);
                    }
                    ImGui.EndMenu();
                }
                else
                {
                    ImGui.PopStyleColor();
                }
                ImGui.EndPopup();
            }
        }

        private void DisplayShipContextMenu(Dictionary<int, bool> selected, ShipSnapshot ship, FleetSnapshot? owner)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            if(galaxy == null) return;

            if(ImGui.BeginPopupContextItem())
            {
                if(ImGui.MenuItem("Give orders"))
                    OrderShip(ship.Id);
                if(ImGui.MenuItem("View Ship"))
                {
                    var systemId = string.IsNullOrEmpty(ship.SystemId) ? _uiState.SelectedStarSystemId : ship.SystemId;
                    _uiState.EntityClicked(ship.Id, systemId, MouseButtons.Primary);
                }
                if(owner != null)
                {
                    bool isFlagship = ship.Id == owner.FlagshipId;
                    if(isFlagship)
                    {
                        ImGui.BeginDisabled();
                    }
                    string? flagRefusal = CrewRules.SetFlagshipRefusal(ship);
                    if (flagRefusal != null)
                    {
                        ImGui.BeginDisabled();
                        ImGui.MenuItem("Promote to Flagship");
                        ImGui.EndDisabled();
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(flagRefusal);
                    }
                    else if(ImGui.MenuItem("Promote to Flagship"))
                    {
                        SubmitFleetCommand(new SetFlagshipCommand(owner.Id, ship.Id));
                    }
                    if(isFlagship)
                    {
                        ImGui.EndDisabled();
                    }
                    if(ImGui.MenuItem("Remove from fleet"))
                        SubmitFleetCommand(new DetachShipCommand(ship.Id));
                }
                ImGui.Separator();

                if(ImGui.BeginMenu("Re-assign ships"))
                {
                    ImGui.Text("Re-assign ships to:");
                    ImGui.Separator();
                    foreach(var fleet in galaxy.Fleets)
                    {
                        DisplayShipAssignmentOption(selected, ship, fleet, currentFleetId: owner?.Id);
                    }
                    ImGui.EndMenu();
                }
                ImGui.EndPopup();
            }
        }

        private void DisplayShipAssignmentOption(Dictionary<int, bool> selected, ShipSnapshot ship, FleetSnapshot fleet, int depth = 0, int? currentFleetId = null)
        {
            for(int i = 0; i < depth; i++)
            {
                ImGui.InvisibleButton("invis", new Vector2(8, 8));
                ImGui.SameLine();
            }

            if(fleet.Id == currentFleetId)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(fleet.Name);
                ImGui.PopStyleColor();
            }
            else
            {
                ImGui.PushID(fleet.Id.ToString());
                if(ImGui.MenuItem(fleet.Name))
                {
                    // The server detaches each ship from whichever fleet (or the faction root)
                    // currently holds it, so no unassign bookkeeping is needed here.
                    if(!selected.Any(x => x.Value))
                    {
                        SubmitFleetCommand(new ReassignShipCommand(ship.Id, fleet.Id));
                    }
                    else
                    {
                        foreach(var (selectedShipId, isSelected) in selected)
                        {
                            if(!isSelected) continue;
                            SubmitFleetCommand(new ReassignShipCommand(selectedShipId, fleet.Id));
                        }
                        // Clean up the selections
                        selected.Clear();
                    }
                }
                ImGui.PopID();
            }

            foreach(var subFleet in fleet.SubFleets)
            {
                DisplayShipAssignmentOption(selected, ship, subFleet, depth + 1, currentFleetId);
            }
        }

        private void DisplayEmptyDropTarget()
        {
            if(ImGui.BeginDragDropTarget())
            {
                ImGui.AcceptDragDropPayload("FLEET", ImGuiDragDropFlags.None);
                if(ImGui.IsMouseReleased(ImGuiMouseButton.Left) && dragFleetId != -1)
                {
                    if(_uiState.GameClient != null)
                    {
                        // Dropping on empty space re-parents to the faction root.
                        SubmitFleetCommand(new ChangeFleetParentCommand(dragFleetId, _uiState.GameClient.Session.FactionId));
                        dragFleetId = -1;
                    }
                }
                ImGui.EndDragDropTarget();
            }
        }

        private void DisplayFleetDropTarget(FleetSnapshot fleet)
        {
            if(!ImGui.BeginDragDropTarget())
                return;

            ImGui.AcceptDragDropPayload("FLEET", ImGuiDragDropFlags.None);
            ImGui.AcceptDragDropPayload("SHIP", ImGuiDragDropFlags.None);
            if(ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                if(dragFleetId != -1 && dragFleetId != fleet.Id)
                {
                    SubmitFleetCommand(new ChangeFleetParentCommand(dragFleetId, fleet.Id));
                    dragFleetId = -1;
                }
                else if(dragShipIds.Count > 0)
                {
                    DropShipsOnFleet(fleet);
                }
            }
            ImGui.EndDragDropTarget();
        }

        private void DisplayShipDropTarget(FleetSnapshot fleet)
        {
            if(!ImGui.BeginDragDropTarget())
                return;

            ImGui.AcceptDragDropPayload("SHIP", ImGuiDragDropFlags.None);
            if(ImGui.IsMouseReleased(ImGuiMouseButton.Left) && dragShipIds.Count > 0)
                DropShipsOnFleet(fleet);
            ImGui.EndDragDropTarget();
        }

        private void DisplayUnassignedDropTarget()
        {
            if(!ImGui.BeginDragDropTarget())
                return;

            ImGui.AcceptDragDropPayload("SHIP", ImGuiDragDropFlags.None);
            if(ImGui.IsMouseReleased(ImGuiMouseButton.Left) && dragShipIds.Count > 0)
            {
                var loose = new HashSet<int>();
                var galaxy = _uiState.GameClient?.Galaxy;
                if(galaxy != null)
                {
                    foreach(var ship in galaxy.UnattachedShips)
                        loose.Add(ship.Id);
                }
                int focusId = dragShipIds[dragShipIds.Count - 1];
                foreach(var shipId in dragShipIds)
                {
                    if(!loose.Contains(shipId))
                        SubmitFleetCommand(new DetachShipCommand(shipId));
                }
                dragShipIds.Clear();
                selectedShips.Clear();
                selectedUnattachedShips.Clear();
                // The ship that just left the fleet is what the pane should show.
                OrderShip(focusId);
            }
            ImGui.EndDragDropTarget();
        }

        private void DropShipsOnFleet(FleetSnapshot fleet)
        {
            var already = new HashSet<int>();
            foreach(var ship in fleet.Ships)
                already.Add(ship.Id);
            foreach(var shipId in dragShipIds)
            {
                if(!already.Contains(shipId))
                    SubmitFleetCommand(new ReassignShipCommand(shipId, fleet.Id));
            }
            dragShipIds.Clear();
            selectedShips.Clear();
            selectedUnattachedShips.Clear();
        }

        private void DisplayShipDropSource(ShipSnapshot ship, Dictionary<int, bool>? selected)
        {
            if(!ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceNoDisableHover))
                return;

            dragFleetId = -1;
            dragShipIds.Clear();
            if(selected != null && selected.TryGetValue(ship.Id, out var on) && on)
            {
                foreach(var (id, isSelected) in selected)
                {
                    if(isSelected)
                        dragShipIds.Add(id);
                }
            }
            if(!dragShipIds.Contains(ship.Id))
                dragShipIds.Add(ship.Id);

            ImGui.SetDragDropPayload("SHIP", IntPtr.Zero, 0);
            ImGui.TextUnformatted(dragShipIds.Count == 1 ? ship.Name : dragShipIds.Count + " ships");
            ImGui.EndDragDropSource();
        }

        private void DisplayDropSource(int fleetId, string name)
        {
            // Begin drag source
            if(ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceNoDisableHover))
            {
                dragFleetId = fleetId;
                dragShipIds.Clear();

                ImGui.SetDragDropPayload("FLEET", IntPtr.Zero, 0);
                ImGui.TextUnformatted(name);
                ImGui.EndDragDropSource();
            }
        }

        #region Standing Orders editor

        /// <summary>The local working copy, (re)loaded from the snapshot when nothing is being
        /// edited; player edits are kept until saved or the fleet selection changes.</summary>
        private List<StandingOrderEdit> EditedOrders(FleetSnapshot fleet)
        {
            if (editedOrders != null
                && (standingOrdersDirty || ReferenceEquals(editedOrdersSource, fleet.StandingOrders)))
                return editedOrders;

            editedOrders = new List<StandingOrderEdit>(fleet.StandingOrders.Count);
            foreach (var order in fleet.StandingOrders)
            {
                var edit = new StandingOrderEdit
                {
                    NameBuffer = string.IsNullOrEmpty(order.Name) ? new byte[32] : Utils.BytesFromString(order.Name, 32),
                    Actions = order.Actions.ToList(),
                };
                foreach (var condition in order.Conditions)
                {
                    edit.Conditions.Add(new StandingOrderConditionEdit
                    {
                        ConditionType = condition.ConditionType,
                        Comparison = condition.Comparison,
                        Threshold = condition.Threshold,
                        Logic = condition.Logic ?? StandingOrderLogic.And,
                    });
                }
                editedOrders.Add(edit);
            }

            editedOrdersSource = fleet.StandingOrders;
            standingOrdersDirty = false;
            if (selectedOrderIndex >= editedOrders.Count)
                selectedOrderIndex = -1;
            return editedOrders;
        }

        private void SaveStandingOrders(int fleetId, List<StandingOrderEdit> orders)
        {
            var payload = new List<StandingOrder>(orders.Count);
            foreach (var edit in orders)
            {
                var conditions = new List<StandingOrderCondition>(edit.Conditions.Count);
                for (int i = 0; i < edit.Conditions.Count; i++)
                {
                    var condition = edit.Conditions[i];
                    conditions.Add(new StandingOrderCondition(
                        condition.ConditionType,
                        condition.Comparison,
                        condition.Threshold,
                        i < edit.Conditions.Count - 1 ? condition.Logic : null));
                }
                payload.Add(new StandingOrder(Utils.StringFromBytes(edit.NameBuffer), conditions, edit.Actions.ToList()));
            }

            _uiState.GameClient?.SubmitCommandAsync(new SetStandingOrdersCommand(fleetId, payload));
            // Keep the local copy on screen until the refreshed fleet snapshot is pushed back.
            standingOrdersDirty = false;
            editedOrdersSource = null;
        }

        private void DisplayStandingOrdersTab()
        {
            if(selectedFleetId is not { } fleetId || selectedFleet == null)
                return;

            if(ImGui.BeginTabItem("Standing Orders"))
            {
                var orders = EditedOrders(selectedFleet);

                var size = ImGui.GetContentRegionAvail();
                var firstChildSize = new Vector2(size.X * 0.33f, size.Y);
                var secondChildSize = new Vector2(size.X * 0.67f - (size.X * 0.01f), size.Y);
                if(ImGui.BeginChild("StandingOrders-List", firstChildSize, ImGuiChildFlags.AlwaysUseWindowPadding))
                {
                    var sizeAvailable = ImGui.GetContentRegionAvail();
                    DisplayHelpers.Header("Order List");
                    if(orders.Count > 0)
                    {
                        for(int i = 0; i < orders.Count; i++)
                        {
                            ImGui.PushID("###" + i);
                            bool isSelected = selectedOrderIndex == i;
                            string name = Utils.StringFromBytes(orders[i].NameBuffer);
                            if(string.IsNullOrEmpty(name)) name = "<un-named>";
                            float rowButtons = ImGui.CalcTextSize("^v x").X + ImGui.GetStyle().FramePadding.X * 6 + ImGui.GetStyle().ItemSpacing.X * 2;
                            if(ImGui.Selectable((i + 1) + ". " + name, ref isSelected, ImGuiSelectableFlags.None, new Vector2(Math.Max(1f, ImGui.GetContentRegionAvail().X - rowButtons), 0)))
                            {
                                selectedOrderIndex = i;
                            }
                            ImGui.OpenPopupOnItemClick("##order-menu", ImGuiPopupFlags.MouseButtonRight);
                            ImGui.SameLine();
                            if(ImGui.SmallButton("^") && i > 0)
                            {
                                (orders[i - 1], orders[i]) = (orders[i], orders[i - 1]);
                                if(selectedOrderIndex == i) selectedOrderIndex = i - 1;
                                else if(selectedOrderIndex == i - 1) selectedOrderIndex = i;
                                standingOrdersDirty = true;
                            }
                            ImGui.SameLine();
                            if(ImGui.SmallButton("v") && i < orders.Count - 1)
                            {
                                (orders[i + 1], orders[i]) = (orders[i], orders[i + 1]);
                                if(selectedOrderIndex == i) selectedOrderIndex = i + 1;
                                else if(selectedOrderIndex == i + 1) selectedOrderIndex = i;
                                standingOrdersDirty = true;
                            }
                            ImGui.SameLine();
                            if(ImGui.SmallButton("x"))
                            {
                                orders.RemoveAt(i);
                                if(selectedOrderIndex == i) selectedOrderIndex = -1;
                                else if(selectedOrderIndex > i) selectedOrderIndex--;
                                standingOrdersDirty = true;
                                ImGui.PopID();
                                break;
                            }
                            if(ImGui.BeginPopup("##order-menu"))
                            {
                                if(i > 0 && ImGui.MenuItem("Move Up"))
                                {
                                    (orders[i - 1], orders[i]) = (orders[i], orders[i - 1]);
                                    if(selectedOrderIndex == i) selectedOrderIndex = i - 1;
                                    else if(selectedOrderIndex == i - 1) selectedOrderIndex = i;
                                    standingOrdersDirty = true;
                                }
                                if(i < orders.Count - 1 && ImGui.MenuItem("Move Down"))
                                {
                                    (orders[i + 1], orders[i]) = (orders[i], orders[i + 1]);
                                    if(selectedOrderIndex == i) selectedOrderIndex = i + 1;
                                    else if(selectedOrderIndex == i + 1) selectedOrderIndex = i;
                                    standingOrdersDirty = true;
                                }
                                if(ImGui.MenuItem("Delete Order"))
                                {
                                    orders.RemoveAt(i);
                                    if(selectedOrderIndex == i) selectedOrderIndex = -1;
                                    else if(selectedOrderIndex > i) selectedOrderIndex--;
                                    standingOrdersDirty = true;
                                }
                                ImGui.EndPopup();
                            }
                            ImGui.PopID();
                        }
                    }
                    else
                    {
                        ImGui.Text("No orders");
                    }

                    ImGui.SetCursorPosY(sizeAvailable.Y - 12f);
                    if(ImGui.Button("Create New Order", new Vector2(sizeAvailable.X, 0)))
                    {
                        orders.Add(new StandingOrderEdit());
                        standingOrdersDirty = true;

                        // if this is the first order, select it
                        if(orders.Count == 1)
                            selectedOrderIndex = 0;
                    }
                }
                ImGui.EndChild();
                ImGui.SameLine();
                if(ImGui.BeginChild("StandingOrders-edit", secondChildSize, ImGuiChildFlags.AlwaysUseWindowPadding)
                    && selectedOrderIndex >= 0 && selectedOrderIndex < orders.Count)
                {
                    var selectedOrder = orders[selectedOrderIndex];
                    var sizeAvailable = ImGui.GetContentRegionAvail();
                    DisplayHelpers.Header("Order Name");
                    if(ImGui.InputText("###order-name-input", selectedOrder.NameBuffer, 32))
                    {
                        standingOrdersDirty = true;
                    }
                    ImGui.NewLine();
                    DisplayHelpers.Header("Conditions", "If the conditions listed are true, the actions will execute.");

                    var conditions = selectedOrder.Conditions;
                    for(int i = 0; i < conditions.Count; i++)
                    {
                        var condition = conditions[i];
                        var conditionType = StandingOrderConditionTypes.FirstOrDefault(t => t.Id == condition.ConditionType);
                        ImGui.PushID(i);
                        ImGui.Button(conditionType.Label ?? condition.ConditionType, new Vector2(Math.Max(sizeAvailable.X * 0.4f, 128f), 0f));

                        int value = (int)condition.Threshold;
                        int comparisonIndex = (int)condition.Comparison;
                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(Math.Max(sizeAvailable.X * 0.075f, 16f));
                        if(ImGui.Combo("###orderComparison", ref comparisonIndex, orderComparisons, orderComparisons.Length))
                        {
                            condition.Comparison = (StandingOrderComparison)comparisonIndex;
                            standingOrdersDirty = true;
                        }
                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(Math.Max(sizeAvailable.X * 0.15f, 32f));
                        if(ImGui.InputInt(conditionType.Description + "###orderValue", ref value, 1, 5))
                        {
                            if(value < conditionType.Min) value = (int)conditionType.Min;
                            if(value > conditionType.Max) value = (int)conditionType.Max;

                            condition.Threshold = value;
                            standingOrdersDirty = true;
                        }

                        // Show the logical operators UI on all but the last item
                        ImGui.SameLine();
                        var position = ImGui.GetCursorPos();
                        if(i < conditions.Count - 1)
                        {
                            ImGui.SetCursorPosY(position.Y + 12f);
                            if(condition.Logic == StandingOrderLogic.And)
                            {
                                ImGui.SetCursorPosX(sizeAvailable.X - 82f);
                                if(ImGui.Button("AND"))
                                {
                                    condition.Logic = StandingOrderLogic.Or;
                                    standingOrdersDirty = true;
                                }
                            }
                            else
                            {
                                ImGui.SetCursorPosX(sizeAvailable.X - 48f);
                                if(ImGui.Button("OR"))
                                {
                                    condition.Logic = StandingOrderLogic.And;
                                    standingOrdersDirty = true;
                                }
                            }
                        }
                        ImGui.SameLine();
                        ImGui.SetCursorPos(position);
                        ImGui.SetCursorPosX(sizeAvailable.X - 12f);
                        if(ImGui.Button("x"))
                        {
                            conditions.RemoveAt(i);
                            standingOrdersDirty = true;
                            ImGui.PopID();
                            break;
                        }
                        ImGui.PopID();
                    }

                    if(ImGui.Button("Add Condition"))
                    {
                        if(orderConditionsIndex >= 0 && orderConditionsIndex < StandingOrderConditionTypes.Length)
                        {
                            var conditionType = StandingOrderConditionTypes[orderConditionsIndex];
                            conditions.Add(new StandingOrderConditionEdit
                            {
                                ConditionType = conditionType.Id,
                                Comparison = StandingOrderComparison.LessThan,
                                Threshold = 30f,
                            });
                            standingOrdersDirty = true;
                        }
                    }
                    ImGui.SameLine();
                    var conditionLabels = StandingOrderConditionTypes.Select(t => t.Label).ToArray();
                    if(ImGui.Combo("###order-add-condition-list", ref orderConditionsIndex, conditionLabels, conditionLabels.Length))
                    {
                    }

                    ImGui.NewLine();
                    DisplayHelpers.Header("Actions", "The actions listed will execute in the order in which they are listed.");

                    for(int i = 0; i < selectedOrder.Actions.Count; i++)
                    {
                        ImGui.PushID("action" + i);
                        var actionSize = ImGui.GetContentRegionAvail();
                        var actionLabel = StandingOrderActionTypes.FirstOrDefault(t => t.Id == selectedOrder.Actions[i]).Label;
                        ImGui.TextUnformatted(actionLabel ?? selectedOrder.Actions[i]);
                        ImGui.SameLine();
                        ImGui.SetCursorPosX(actionSize.X - 12f);
                        if(ImGui.Button("x"))
                        {
                            selectedOrder.Actions.RemoveAt(i);
                            standingOrdersDirty = true;
                            ImGui.PopID();
                            break;
                        }
                        ImGui.PopID();
                    }

                    if(ImGui.Button("Add Action"))
                    {
                        if(orderActionsIndex >= 0 && orderActionsIndex < StandingOrderActionTypes.Length)
                        {
                            selectedOrder.Actions.Add(StandingOrderActionTypes[orderActionsIndex].Id);
                            standingOrdersDirty = true;
                        }
                    }
                    ImGui.SameLine();
                    var actionLabels = StandingOrderActionTypes.Select(t => t.Label).ToArray();
                    if(ImGui.Combo("###order-add-action-list", ref orderActionsIndex, actionLabels, actionLabels.Length))
                    {
                    }

                    ImGui.SetCursorPosY(sizeAvailable.Y - 12f);
                    if(ImGui.Button(standingOrdersDirty ? "Save*" : "Save", new Vector2(sizeAvailable.X, 0)))
                    {
                        SaveStandingOrders(fleetId, orders);
                    }
                }
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
        }

        #endregion
    }
}
