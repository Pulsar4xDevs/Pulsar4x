using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
// Engine using: Stringify formatting helpers, plus the deferred Production/Construction tabs below.

namespace Pulsar4X.Client
{
    public class ColonyManagementWindow : UniquePulsarGuiWindow<ColonyManagementWindow>
    {
        private Dictionary<string, bool> isExpanded = new();

        // The colony is selected by entity id (+ its system) and re-resolved each frame: colonies are
        // entities in the system snapshots, which are replaced wholesale by server pushes.
        public int? SelectedColonyId { get; private set; } = null;
        private string? _selectedSystemId = null;

        private ColonyProductionDisplay? _productionDisplay;
        private ColonyConstructionDisplay? _constructionDisplay;
        private ColonyLayoutDisplay? _layoutDisplay;
        private int _logShownId = -1;
        private readonly ShipFireControlDisplay _defences = new();
        private int _logShownCount = -1;
        private readonly Dictionary<int, int> _academyRecruits = new();
        private readonly Dictionary<int, int> _academyCrewCount = new();
        private readonly Dictionary<int, int> _academyOfficer = new();
        // The colony whose administrator chair the assign modal is editing.
        private int? _administratorChooserColonyId = null;
        private string? _industrySeatRefusal;
        private string? _marketSeatRefusal;
        private string? _warehouseRefusal;

        internal static ColonyManagementWindow GetInstance()
        {
            if(_uiState.TryGetUniqueWindow<ColonyManagementWindow>(out var window))
            {
                return window;
            }

            return _uiState.AddUniqueWindow(new ColonyManagementWindow());
        }

        public void SelectColony(int colonyId, string systemId)
        {
            SelectedColonyId = colonyId;
            _selectedSystemId = systemId;
        }

        // Set by OpenRecruitment so the Staffing tab is brought forward once.
        private bool _focusStaffingTab;

        // ImGui.NET only exposes the flags overload together with p_open, which adds a close
        // button; call the native entry with a null p_open instead.
        private static unsafe bool BeginTabItem(string label, ImGuiTabItemFlags flags)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(label + "\0");
            fixed (byte* text = bytes)
                return ImGuiNative.igBeginTabItem(text, null, flags) != 0;
        }

        /// <summary>Open this window on a colony with its Staffing tab selected.</summary>
        /// <summary>A colony tab that a tutorial step can outline as <c>colony-tab:Label</c>.</summary>
        private static bool Tab(string label, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
        {
            bool open = BeginTabItem(label, flags);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("colony-tab:" + label);
            return open;
        }

        // Set by OpenLayout so the Layout tab is brought forward once.
        private bool _focusLayoutTab;

        /// <summary>Open this window on a colony with its Layout tab selected (the drop pod landing animation shows there).</summary>
        public void OpenLayout(int colonyId, string systemId)
        {
            SelectColony(colonyId, systemId);
            _focusLayoutTab = true;
            SetActive(true);
        }

        // Set by OpenConstruction so the Construction tab is brought forward once.
        private bool _focusConstructionTab;

        /// <summary>Open this window on a colony with its Construction tab selected.</summary>
        public void OpenConstruction(int colonyId, string systemId)
        {
            SelectColony(colonyId, systemId);
            _focusConstructionTab = true;
            SetActive(true);
        }

        public void OpenRecruitment(int colonyId, string systemId)
        {
            SelectColony(colonyId, systemId);
            _focusStaffingTab = true;
            SetActive(true);
        }

        internal override void Display()
        {
            if(!IsActive) return;

            var galaxy = _uiState.GameClient?.Galaxy;
            if(galaxy == null) return;

            // 1200 x 780, but no bigger than fits below ImGui's first position (60, 60): at 1280 x 720 the bottom of the window,
            // and the Production tab's Queue button with it, was below the screen, and the job pane had nothing to scroll.
            var screen = ImGui.GetMainViewport().Size;
            ImGui.SetNextWindowSize(new Vector2(Math.Min(1200, screen.X - 70), Math.Min(780, screen.Y - 70)), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Manage Colonies", ref IsActive))
            {
                if (w.Visible)
                {
                    // A missing selection, or one the latest push no longer has, opens on the first owned colony.
                    // A selection that resolves, owned or not, is left alone.
                    var resolved = ForeignEntities.ResolveColonySelection(
                        SelectedColonyId,
                        _selectedSystemId,
                        galaxy.KnownSystems.Select(s => (s.SystemId, (IEnumerable<EntitySnapshot>?)galaxy.GetSystem(s.SystemId)?.Entities)));
                    if (resolved is { } pick)
                    {
                        if (pick.ColonyId != SelectedColonyId || pick.SystemId != _selectedSystemId)
                            SelectColony(pick.ColonyId, pick.SystemId);
                    }
                    else
                    {
                        SelectedColonyId = null;
                        _selectedSystemId = null;
                    }

                    Vector2 windowContentSize = ImGui.GetContentRegionAvail();
                    if(ImGui.BeginChild("Colonies", new Vector2(Styles.LeftColumnWidthLg, windowContentSize.Y), ImGuiChildFlags.Borders))
                    {
                        var systems = new List<(string SystemId, string SystemName, IEnumerable<EntitySnapshot>? Entities)>();
                        foreach (var summary in galaxy.KnownSystems)
                        {
                            var system = galaxy.GetSystem(summary.SystemId);
                            systems.Add((summary.SystemId, summary.Name, system?.Entities));
                        }
                        DisplayColonySections(
                            ForeignEntities.OwnedBySystem(systems),
                            ForeignEntities.ForeignByFaction(systems, galaxy.Stances));
                    }
                    ImGui.EndChild();

                    // Re-resolve after the list so a click this frame opens that colony.
                    var selectedSystem = _selectedSystemId == null ? null : galaxy.GetSystem(_selectedSystemId);
                    var selectedColony = SelectedColonyId is { } id ? selectedSystem?.GetEntity(id) : null;

                    if (selectedColony != null && selectedSystem != null)
                    {
                        ImGui.SameLine();
                        DisplaySelectedColony(selectedSystem, selectedColony);
                    }

                    // Top-level appraisal window: raw Begin/End so it can nest inside Window.Scope.
                    // One call site so Production and the market share a single panel.
                    MarketAppraisalDisplay.DrawWindow();

                    DisplayAdministratorChooser(galaxy);
                    IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _industrySeatRefusal);
                    MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _marketSeatRefusal);
            
                }
            }
        }

        private void DisplayColonySections(
            IReadOnlyList<ForeignEntities.SystemColonies> owned,
            IReadOnlyList<ForeignEntities.ForeignFactionGroup> foreign)
        {
            if (owned.Count > 0 && ImGui.CollapsingHeader("Your colonies###your-colonies", ImGuiTreeNodeFlags.DefaultOpen))
            {
                foreach (var system in owned)
                {
                    if (!isExpanded.ContainsKey(system.SystemId))
                        isExpanded.Add(system.SystemId, true);
                    ImGui.SetNextItemOpen(isExpanded[system.SystemId], ImGuiCond.Appearing);
                    if (ImGui.TreeNode(system.SystemName + "###" + system.SystemId))
                    {
                        foreach (var colony in system.Colonies)
                            DisplayColonyLeaf(colony, system.SystemId);
                        ImGui.TreePop();
                    }
                }
            }

            if (foreign.Count > 0 && ImGui.CollapsingHeader("Other factions###other-factions", ImGuiTreeNodeFlags.DefaultOpen))
            {
                foreach (var faction in foreign)
                {
                    if (ForeignEntities.IsSingleNamedColony(faction))
                    {
                        var only = faction.Systems[0];
                        DisplayColonyLeaf(only.Colonies[0], only.SystemId);
                        continue;
                    }
                    ImGui.SetNextItemOpen(true, ImGuiCond.Appearing);
                    if (ImGui.TreeNode(faction.FactionName + "###faction-" + faction.FactionId))
                    {
                        if (faction.Systems.Count == 1)
                        {
                            var only = faction.Systems[0];
                            foreach (var colony in only.Colonies)
                                DisplayColonyLeaf(colony, only.SystemId);
                        }
                        else
                        {
                            foreach (var system in faction.Systems)
                            {
                                string key = "faction-" + faction.FactionId + "-sys-" + system.SystemId;
                                if (!isExpanded.ContainsKey(key))
                                    isExpanded.Add(key, true);
                                ImGui.SetNextItemOpen(isExpanded[key], ImGuiCond.Appearing);
                                if (ImGui.TreeNode(system.SystemName + "###" + key))
                                {
                                    foreach (var colony in system.Colonies)
                                        DisplayColonyLeaf(colony, system.SystemId);
                                    ImGui.TreePop();
                                }
                            }
                        }
                        ImGui.TreePop();
                    }
                }
            }
        }

        private void DisplayColonyLeaf(EntitySnapshot colony, string systemId)
        {
            var population = colony.GetView<ColonyView>()?.Population ?? 0;
            var name = colony.GetView<NameView>()?.Name ?? "Unknown";
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
            if (SelectedColonyId == colony.Id)
                flags |= ImGuiTreeNodeFlags.Selected;

            ImGui.TreeNodeEx(name + " (" + Stringify.Quantity(population) + ")###colony-" + colony.Id, flags);
            if (ImGui.IsItemClicked())
                SelectColony(colony.Id, systemId);
        }

        private void DisplaySelectedColony(IClientSystem selectedSystem, EntitySnapshot selectedColony)
        {
            var tabs = ForeignEntities.ColonyTabsFor(selectedColony);
            if (ImGui.BeginChild("ColoniesTabs"))
            {
                ImGui.BeginTabBar("EconomicsTabBar", ImGuiTabBarFlags.None);

                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Summary) && Tab("Summary"))
                {
                    DisplaySummary(selectedColony, selectedSystem);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Workforce)
                    && selectedColony.GetView<WorkforceView>() is { } workforce && ImGui.BeginTabItem("Workforce"))
                {
                    ColonyWorkforceDisplay.Display(selectedColony.Id, workforce, _uiState,
                        selectedColony.GetView<ColonyNeedsView>(), selectedSystem.DateTime, selectedColony.GetView<MigrationView>());
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Production) && Tab("Production"))
                {
                    _productionDisplay ??= new ColonyProductionDisplay();
                    _productionDisplay.Display(selectedColony.Id, selectedColony.GetView<IndustryView>(), _uiState,
                        selectedColony.GetView<CargoStorageView>(), _uiState.GameClient?.Galaxy, ref _industrySeatRefusal);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Construction) && Tab("Construction", _focusConstructionTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                {
                    _focusConstructionTab = false;
                    _constructionDisplay ??= new ColonyConstructionDisplay();
                    _constructionDisplay.Display(selectedColony.Id, selectedColony.GetView<ConstructionView>(), _uiState);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Warehouse) && Tab("Warehouse"))
                {
                    if (ImGui.BeginChild("ColonyWarehouseTab"))
                    {
                        // The faction's production lines (IndustryView is owner-only) name each good's producing sector.
                        var industries = new List<IndustryView?>();
                        if (_uiState.GameClient?.Galaxy is { } galaxy)
                        {
                            foreach (var summary in galaxy.KnownSystems)
                            {
                                foreach (var entity in galaxy.GetSystem(summary.SystemId)?.Entities ?? Enumerable.Empty<EntitySnapshot>())
                                    industries.Add(entity.GetView<IndustryView>());
                            }
                        }
                        WarehouseTabDisplay.Display(
                            selectedColony.Id,
                            selectedColony.GetView<CargoStorageView>(),
                            selectedColony.GetView<MarketView>()?.Addable,
                            industries,
                            _uiState,
                            ref _warehouseRefusal);
                    }
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Market) && Tab("Market"))
                {
                    var marketView = selectedColony.GetView<MarketView>();
                    float bottomReserve = 0f;
                    if (ForeignEntities.IsReadOnly(selectedColony))
                        bottomReserve = MarketBarsDisplay.BottomReserve(marketView, selectedSystem);
                    if (selectedColony.GetView<ColonyView>() is { } marketColony
                        && _uiState.GameClient?.Galaxy is { } marketGalaxy)
                    {
                        MarketSeatDisplay.DrawMarket(
                            selectedColony.Id, marketColony, marketGalaxy, _uiState, ref _marketSeatRefusal);
                    }
                    if (!ForeignEntities.IsReadOnly(selectedColony))
                    {
                        PriceIntelDisplay.Draw(selectedColony.Id, _uiState.GameClient,
                            DateDisplay.FormatDateTime(selectedSystem.DateTime));
                        ProfitHintsDisplay.Draw(selectedColony.Id, _uiState.GameClient,
                            DateDisplay.FormatDateTime(selectedSystem.DateTime));
                    }
                    MarketTabDisplay.Display(
                        selectedColony,
                        marketView,
                        selectedColony.GetView<MarketHistoryView>(),
                        selectedColony.GetView<IntelBookView>(),
                        selectedSystem.SystemId,
                        selectedSystem.DateTime,
                        _uiState,
                        false,
                        bottomReserve);
                    if (ForeignEntities.IsReadOnly(selectedColony))
                        MarketBarsDisplay.DisplayBuyAndShip(selectedColony, marketView, selectedSystem, _uiState);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Shipping) && Tab("Shipping"))
                {
                    ShippingDisplay.Display(
                        selectedColony,
                        selectedColony.GetView<MarketView>(),
                        selectedColony.GetView<IntelBookView>(),
                        selectedSystem,
                        _uiState);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Mining)
                    && selectedColony.GetView<ColonyMiningView>() is { } mining && ImGui.BeginTabItem("Mining"))
                {
                    var miningPlanetId = selectedColony.GetView<ColonyView>()?.PlanetEntityId;
                    var miningGeo = miningPlanetId is { } miningPlanet
                        ? selectedSystem.GetEntity(miningPlanet)?.GetView<GeoSurveyView>()
                        : null;
                    mining.Display(miningGeo);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Staffing)
                    && Tab("Staffing", _focusStaffingTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                {
                    _focusStaffingTab = false;
                    DisplayStaffingTab(selectedColony);
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Power)
                    && selectedColony.GetView<ColonyPowerView>() is { } power && ImGui.BeginTabItem("Power"))
                {
                    ColonyPowerDisplay.Display(power, selectedColony.Id,
                        ForeignEntities.IsReadOnly(selectedColony) ? null : command => _uiState.GameClient?.SubmitCommandAsync(command));
                    ImGui.EndTabItem();
                }
                // Planetary defences: owner-only (the projector sends FireControlView only to the owner), once the colony has a fire control installation.
                if (!ForeignEntities.IsReadOnly(selectedColony)
                    && selectedColony.GetView<FireControlView>() is { FireControls.Count: > 0 } defences && ImGui.BeginTabItem("Defences"))
                {
                    ImGui.TextColored(Styles.DescriptiveColor,
                        "The colony's fire controls engage hostile ships in reach on their own; a target set here is kept while it stays in reach.");
                    _defences.Display(selectedSystem, selectedColony, defences, command => _uiState.GameClient?.SubmitCommandAsync(command));
                    ImGui.EndTabItem();
                }
                // Only the owner is sent the layout, so the tab shows for own colonies only.
                if (selectedColony.GetView<ColonyLayoutView>() is { } layout
                    && Tab("Layout", _focusLayoutTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                {
                    _focusLayoutTab = false;
                    _layoutDisplay ??= new ColonyLayoutDisplay();
                    _layoutDisplay.Display(selectedColony.Id, layout, _uiState.Lifecycle as IColonySite3DView, selectedColony.GetView<DropPodLandingsView>());
                    ImGui.EndTabItem();
                }
                if (tabs.HasFlag(ForeignEntities.ColonyTabs.Log))
                {
                    if (ImGui.BeginTabItem("Log"))
                    {
                        ShipLogDisplay.Draw(selectedColony, _uiState.GameSettings.ShipLogFilter, ref _logShownId, ref _logShownCount);
                        ImGui.EndTabItem();
                    }
                    else
                    {
                        _logShownId = -1;
                    }
                }
                else
                {
                    _logShownId = -1;
                }
                ImGui.EndTabBar();
            }
            ImGui.EndChild();
        }


        private void DisplaySummary(EntitySnapshot colony, IClientSystem system)
        {
            var colonyView = colony.GetView<ColonyView>();
            bool readOnly = ForeignEntities.IsReadOnly(colony);
            var planet = colonyView?.PlanetEntityId is { } planetId ? system.GetEntity(planetId) : null;

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            var firstChildSize = new Vector2(windowContentSize.X * 0.33f, windowContentSize.Y);
            var secondChildSize = new Vector2(windowContentSize.X * 0.33f, windowContentSize.Y);
            var thirdChildSize = new Vector2(windowContentSize.X * 0.33f - (windowContentSize.X * 0.01f), windowContentSize.Y);
            if(ImGui.BeginChild("ColonySummary1", firstChildSize, ImGuiChildFlags.Borders))
            {
                var colonyName = colony.GetView<NameView>()?.Name ?? "Unknown";
                if(ImGui.CollapsingHeader("Colony", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ImGui.Columns(2, "##colony-summary", true);
                    DisplayHelpers.PrintRow("Name", colonyName);
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.Text("Administrator");
                    ImGui.PopStyleColor();
                    ImGui.NextColumn();
                    if (readOnly)
                    {
                        if (colonyView != null)
                        {
                            PortraitRenderer.For(_uiState).Draw(PortraitIdentity.Administrator(colonyView), PortraitRenderer.SmallSize);
                            ImGui.SameLine();
                        }
                        ImGui.TextUnformatted(string.IsNullOrEmpty(colonyView?.AdministratorName) ? "Unknown" : colonyView!.AdministratorName!);
                    }
                    else
                        DisplayAdministratorButton(colonyView, colony.Id);
                    ImGui.NextColumn();
                    ImGui.Separator();
                    ImGui.Columns(1);
                }

                colonyView?.Display(colony.Id);

                // Owner-only: the projector only sends ColonyPowerView to the owner.
                if(colony.GetView<ColonyPowerView>() is { } power
                    && ImGui.CollapsingHeader("Power", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    PowerRing.Draw("##summaryPowerRing", power, Styles.DescriptiveColor);
                    ImGui.SameLine();
                    ImGui.BeginGroup();
                    ImGui.TextUnformatted($"Available {Stringify.Power(power.Delivered_kW)}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("After grid loss");
                    ImGui.TextUnformatted($"Demand {Stringify.Power(power.Demand_kW)}");
                    ImGui.PushStyleColor(ImGuiCol.Text, PowerRing.ColourFor(PowerRing.Share(power), PowerRing.BatteryCovers(power)));
                    ImGui.TextUnformatted(PowerRing.WordsFor(PowerRing.Share(power)));
                    ImGui.PopStyleColor();
                    ImGui.EndGroup();
                    if (LifeSupportRows.ColonyLine(power) is { Length: > 0 } lifeLine)
                    {
                        ImGui.PushTextWrapPos(0f);
                        Finances.ColouredText(Styles.DescriptiveColor, lifeLine);
                        ImGui.PopTextWrapPos();
                    }
                }

                if(colony.GetView<InfrastructureView>() is { } infrastructure
                    && ImGui.CollapsingHeader("Infrastructure", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    bool overCapacity = infrastructure.CapacityAvailable < 0;

                    ImGui.Columns(2, "##colony-infrastructure", true);
                    DisplayHelpers.PrintRow("Provided", infrastructure.CapacityProvided.ToString("N0"));
                    DisplayHelpers.PrintRow("Used", infrastructure.CapacityRequired.ToString("N0"));
                    DisplayHelpers.PrintRow("Available", infrastructure.CapacityAvailable.ToString("N0"));
                    ImGui.Columns(1);

                    // Use TextUnformatted: ImGui.Text/TextColored treat the string as a printf
                    // format, so a literal '%' would be parsed as a format specifier.
                    if(overCapacity)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
                        ImGui.TextUnformatted($"Over capacity - all output reduced to {infrastructure.Efficiency * 100:0}%");
                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                        ImGui.TextUnformatted($"Output at {infrastructure.Efficiency * 100:0}% of capacity");
                        ImGui.PopStyleColor();
                    }
                }

                var planetName = planet?.GetView<NameView>()?.Name ?? "Unknown";
                var body = planet?.GetView<BodyView>();

                if(ImGui.CollapsingHeader(planetName + " Information", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ImGui.Columns(2, "##colony-planet-info", true);
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.Text("Name");
                    ImGui.PopStyleColor();
                    ImGui.NextColumn();
                    if(ImGui.SmallButton(planetName) && planet != null)
                    {
                        _uiState.EntityClicked(planet.Id, _uiState.SelectedStarSystemId, MouseButtons.Primary);
                    }
                    ImGui.NextColumn();
                    ImGui.Separator();
                    if(body != null)
                    {
                        DisplayHelpers.PrintRow("Type", body.BodyType);
                        DisplayHelpers.PrintRow("Tectonic Activity", body.Tectonics);
                        DisplayHelpers.PrintRow("Gravity", Stringify.Velocity(body.GravityMetresPerSec2));
                        DisplayHelpers.PrintRow("Temperature", body.SurfaceTemperatureC.ToString("#.#") + " C");
                        DisplayHelpers.PrintRow("Length of Day", body.DayLength.TotalHours + " hours");
                        DisplayHelpers.PrintRow("Tilt", body.AxialTiltDegrees.ToString("#") + "°");
                        DisplayHelpers.PrintRow("Magnetic Field", body.MagneticFieldMicroTesla.ToString("#") + " μT");
                        DisplayHelpers.PrintRow("Radiation Level", body.RadiationLevel.ToString("#"));
                        DisplayHelpers.PrintRow("Atmospheric Dust", body.AtmosphericDust.ToString("#"), separator: false);
                    }
                    ImGui.Columns(1);
                }
                if(planet?.GetView<AtmosphereView>() is { } atmosphere)
                {
                    atmosphere.Display();
                }
                else
                {
                    if(ImGui.CollapsingHeader("Atmosphere", ImGuiTreeNodeFlags.DefaultOpen))
                    {
                        ImGui.Text("No Atmosphere");
                    }
                }
            }
            ImGui.EndChild();

            ImGui.SameLine();
            if(ImGui.BeginChild("ColonySummary2", secondChildSize, ImGuiChildFlags.Borders))
            {
                if(ImGui.CollapsingHeader("Installations", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if(colony.GetView<InstallationsView>() is { } installations)
                    {
                        installations.Display(colony.Id, _uiState, readOnly: readOnly);
                    }
                    else if(readOnly)
                    {
                        ImGui.TextDisabled("Not visible.");
                    }
                }
            }
            ImGui.EndChild();

            ImGui.SameLine();
            if(ImGui.BeginChild("ColonySummary3", thirdChildSize, ImGuiChildFlags.Borders))
            {
                if(ImGui.CollapsingHeader("Stockpile", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if(colony.GetView<CargoStorageView>() is { } storage)
                    {
                        if(!readOnly)
                        {
                            var size = ImGui.GetContentRegionAvail();
                            ImGui.PushStyleColor(ImGuiCol.Button, Styles.Theme.Button.ToImVector4());
                            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Styles.Theme.ButtonHovered.ToImVector4());
                            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Styles.Theme.ButtonActive.ToImVector4());
                            if(ImGui.Button("Initiate Transfer", new Vector2(size.X - 8, 18)) && _selectedSystemId != null)
                            {
                                CreateTransferWindow.GetInstance().SetLeft(colony.Id, _selectedSystemId);
                                CreateTransferWindow.GetInstance().SetActive(true);
                            }
                            ImGui.PopStyleColor(3);
                        }

                        ImGui.Columns(2, "##colony-stockpile", true);
                        DisplayHelpers.PrintRow("Total Mass in Storage", Stringify.Mass(storage.TotalStoredMassKg));
                        DisplayHelpers.PrintRow("Transfer Rate", storage.TransferRateKgPerSec.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " kg/s");
                        DisplayHelpers.PrintRow("Transfer Range", storage.TransferRangeDvMps.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " dV m/s", tooltipOne: "This is confusing as hell :D", separator: false);
                        ImGui.Columns(1);
                        storage.Display(colony.Id, _uiState, ImGuiTreeNodeFlags.None, readOnly: readOnly);
                    }
                    else if(readOnly)
                    {
                        ImGui.TextDisabled("Not visible.");
                    }
                }
            }
            ImGui.EndChild();
        }

        private void DisplayAdministratorButton(ColonyView? colonyView, int colonyId)
        {
            bool hasPost = colonyView?.HasAdministrativePost == true;
            string label = string.IsNullOrEmpty(colonyView?.AdministratorName) ? "None" : colonyView!.AdministratorName!;
            if (colonyView != null)
            {
                PortraitRenderer.For(_uiState).Draw(PortraitIdentity.Administrator(colonyView), PortraitRenderer.SmallSize);
                HeadCardWindow.PortraitClick(colonyId, colonyView.AdministratorId, HeadSeat.Administrator);
                ImGui.SameLine();
            }
            if (!hasPost)
                ImGui.BeginDisabled();
            if (ImGui.SmallButton(label + "###admin-" + colonyId) && hasPost)
                _administratorChooserColonyId = colonyId;
            if (!hasPost)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(hasPost ? ImGuiHoveredFlags.None : ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(hasPost
                    ? "Seats a civilian as this colony's administrator."
                    : "This colony has no administrative post.");
        }

        private void DisplayAdministratorChooser(IClientGalaxy galaxy)
        {
            if (_administratorChooserColonyId is not int colonyId)
                return;

            var system = _selectedSystemId == null ? null : galaxy.GetSystem(_selectedSystemId);
            var colony = system?.GetEntity(colonyId);
            var view = colony?.GetView<ColonyView>();
            if (colony == null || view is not { HasAdministrativePost: true })
            {
                _administratorChooserColonyId = null;
                return;
            }

            var civilians = galaxy.Commanders
                .Where(commander => commander.Kind == CommanderKind.Civilian)
                .OrderBy(commander => commander.Name, StringComparer.Ordinal)
                .ToList();
            int current = view.AdministratorId;
            PersonAssignmentWindow.GetInstance().Present(
                "Assign Administrator",
                "City-hall chair",
                () => civilians,
                current,
                selected => _uiState.GameClient?.SubmitCommandAsync(new AssignAdministratorCommand(colonyId, selected)),
                () => _uiState.GameClient?.SubmitCommandAsync(new AssignAdministratorCommand(colonyId, -1)),
                () => _administratorChooserColonyId = null,
                CivilianRow,
                () =>
                {
                    var candidates = colony.GetView<RecruitmentView>()?.FactionCandidates;
                    if (candidates == null)
                        return;
                    ImGui.SeparatorText("Or hire a candidate");
                    if (candidates.Count == 0)
                    {
                        ImGui.TextDisabled("No candidates anywhere right now.");
                        return;
                    }
                    if (!ImGui.BeginTable("##admin-candidates", 5, Styles.TableFlags))
                        return;
                    ImGui.TableSetupColumn("##portrait", ImGuiTableColumnFlags.WidthFixed, PortraitRenderer.SmallSize);
                    ImGui.TableSetupColumn("Candidate", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                    ImGui.TableSetupColumn("Location", ImGuiTableColumnFlags.WidthStretch, 1f);
                    ImGui.TableSetupColumn("Wage", ImGuiTableColumnFlags.WidthStretch, 0.8f);
                    ImGui.TableSetupColumn("##hire", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Hire").X + ImGui.GetStyle().FramePadding.X * 2);
                    ImGui.TableHeadersRow();
                    foreach (var candidate in candidates)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        PortraitRenderer.For(_uiState).DrawCandidate(candidate, PortraitRenderer.SmallSize);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(ColonyStaffingUi.CandidateNameText(candidate));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(candidate.Location);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(CandidateWageText(candidate));
                        ImGui.TableNextColumn();
                        if (ImGui.Button("Hire###hire-admin-" + candidate.Id))
                        {
                            _uiState.GameClient?.SubmitCommandAsync(new HireCandidateCommand(
                                candidate.ColonyId, candidate.Id, HireRole.Administrator, colonyId));
                            PersonAssignmentWindow.GetInstance().Dismiss();
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Hire " + candidate.Name + " and seat them as this colony's administrator.");
                    }
                    ImGui.EndTable();
                });
        }

        /// <summary>"3,000 a month" (the month's wage); falls back to "100 a day" from an older server.</summary>
        public static string CandidateWageText(CandidateView candidate)
            => ColonyStaffingUi.WageText(candidate);

        /// <summary>
        /// Staffing tab: the department heads and the crew pool are always shown at the top as a compact summary;
        /// recruitment, the naval academy and the crew market follow as collapsing sections, each with a count in its header.
        /// Population figures live on the Workforce tab.
        /// </summary>
        private void DisplayStaffingTab(EntitySnapshot colony)
        {
            if (ImGui.BeginChild("ColonyStaffingTab"))
            {
                var colonyView = colony.GetView<ColonyView>();
                if (colonyView != null)
                {
                    ImGui.SeparatorText("Department heads");
                    if (_uiState.GameClient?.Galaxy is { } galaxy
                        && ImGui.BeginTable("##staffing-heads", 3,
                            ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                    {
                        ImGui.TableSetupColumn("Seat", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableSetupColumn("Holder", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
                        IndustrySeatDisplay.DrawStaffing(
                            colony.Id, colonyView, galaxy, _uiState, ref _industrySeatRefusal);
                        MarketSeatDisplay.DrawStaffing(
                            colony.Id, colonyView, galaxy, _uiState, ref _marketSeatRefusal);
                        ImGui.EndTable();
                    }

                    ImGui.Spacing();
                    ImGui.SeparatorText("Crew pool");
                    DisplayCrewPool(colonyView);
                }

                ImGui.Spacing();
                var recruitment = colony.GetView<RecruitmentView>();
                if (ImGui.CollapsingHeader(ColonyStaffingUi.RecruitmentHeader(recruitment), ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if (recruitment != null)
                        DisplayRecruitment(colony.Id, recruitment);
                    else
                        ImGui.TextDisabled("Recruitment is not available at this colony.");
                    ImGui.Spacing();
                }

                var academy = colony.GetView<NavalAcademyView>();
                if (ImGui.CollapsingHeader(ColonyStaffingUi.AcademyHeader(academy), ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if (academy != null)
                        DisplayNavalAcademy(colony.Id, academy);
                    else
                        ImGui.TextDisabled("This colony has no naval academy.");
                    ImGui.Spacing();
                }

                var crewMarket = colony.GetView<CrewMarketView>();
                if (ImGui.CollapsingHeader(ColonyStaffingUi.CrewMarketHeader(crewMarket), ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if (crewMarket != null)
                        ColonyCrewMarketDisplay.Display(colony.Id, crewMarket, _uiState);
                    else
                        ImGui.TextDisabled("No crew market at this colony.");
                }
            }
            ImGui.EndChild();
        }

        /// <summary>One row per candidate: portrait, name and age, lab skill, wage, then the two hire buttons.</summary>
        private void DisplayRecruitment(int colonyId, RecruitmentView view)
        {
            if (view.Candidates.Count == 0)
            {
                ImGui.TextDisabled(view.EmptyReason ?? "No candidates right now.");
                return;
            }
            if (!ImGui.BeginTable("##staffing-candidates", 5, Styles.TableFlags))
                return;
            float spacing = ImGui.GetStyle().ItemSpacing.X;
            float pad = ImGui.GetStyle().FramePadding.X * 2;
            float hireWidth = ImGui.CalcTextSize("Administrator").X + ImGui.CalcTextSize("Lab technician").X + pad * 2 + spacing;
            ImGui.TableSetupColumn("##portrait", ImGuiTableColumnFlags.WidthFixed, PortraitRenderer.SmallSize);
            ImGui.TableSetupColumn("Candidate", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Lab skill", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Wage", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Hire as", ImGuiTableColumnFlags.WidthFixed, hireWidth);
            ImGui.TableHeadersRow();
            foreach (var candidate in view.Candidates)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                PortraitRenderer.For(_uiState).DrawCandidate(candidate, PortraitRenderer.SmallSize);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(ColonyStaffingUi.CandidateNameText(candidate));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(ColonyStaffingUi.LabSkillText(candidate));
                if (!string.IsNullOrEmpty(candidate.LabCategory) && ImGui.IsItemHovered())
                    ImGui.SetTooltip("As a lab technician this person can run up to " + candidate.MaxLabs + " " + candidate.LabCategory + " labs.");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(CandidateWageText(candidate));
                ImGui.TableNextColumn();
                if (ImGui.Button("Administrator###recruit-admin-" + candidate.Id))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new HireCandidateCommand(colonyId, candidate.Id, HireRole.Administrator));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Hire as a civilian administrator. They can then take a city-hall chair or a department seat.");
                ImGui.SameLine();
                if (ImGui.Button("Lab technician###recruit-lab-" + candidate.Id))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new HireCandidateCommand(colonyId, candidate.Id, HireRole.LabTechnician));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Hire as a lab technician.");
            }
            ImGui.EndTable();
        }

        private static string CivilianRow(CommanderSnapshot person)
        {
            string post = string.IsNullOrEmpty(person.AssignmentName) ? "" : ", " + person.AssignmentName;
            return person.Name + post;
        }

        /// <summary>Trained crew waiting at this colony: a stacked bar by species, then one row per species.</summary>
        private static void DisplayCrewPool(ColonyView colonyView)
        {
            ImGui.TextUnformatted(ColonyStaffingUi.CrewPoolText(colonyView.CrewPool));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Academy crew courses graduate into this pool. Launches here draw crew from it,\nand ships scrapped here return theirs.");
            if (colonyView.CrewPool <= 0 || colonyView.CrewPoolBySpecies.Count == 0)
            {
                ImGui.TextDisabled("Train crew at a naval academy.");
                return;
            }
            PowerBars.StackedBar("##crewPoolBar", CrewBars.PoolSegments(colonyView.CrewPoolBySpecies), colonyView.CrewPool, 12f);
            CrewBars.CompactRows("##crewPoolRows", CrewBars.PoolRows(colonyView.CrewPoolBySpecies));
        }

        private void DisplayNavalAcademy(int colonyId, NavalAcademyView academy)
        {
            var enrolled = new HashSet<int>();
            foreach (var row in academy.Academies)
            {
                foreach (var cohort in row.Cohorts)
                {
                    if (cohort.Course == AcademyCourseKind.Command && cohort.OfficerId >= 0)
                        enrolled.Add(cohort.OfficerId);
                }
            }

            var galaxy = _uiState.GameClient?.Galaxy;
            if (academy.Academies.Count == 0)
            {
                CrewBars.Warning(CrewActions.NoAcademies);
                return;
            }
            for (int i = 0; i < academy.Academies.Count; i++)
                DisplayAcademy(colonyId, academy, academy.Academies[i], i, galaxy, enrolled);
        }

        private void DisplayAcademy(int colonyId, NavalAcademyView academy, NavalAcademyClassView row, int index, IClientGalaxy? galaxy, HashSet<int> enrolled)
        {
            if (index > 0)
            {
                ImGui.Spacing();
                ImGui.Separator();
            }
            ImGui.TextUnformatted("Academy " + (index + 1));
            ImGui.SameLine();
            ImGui.TextColored(Styles.DescriptiveColor, ColonyStaffingUi.AcademySummary(row));

            foreach (var cohort in row.Cohorts)
            {
                string date = DateDisplay.FormatDate(cohort.Graduation);
                if (cohort.Course == AcademyCourseKind.Crew)
                    continue; // Listed under the crew course below.
                // Button first so the buttons line up whatever the counts and dates (as in the crew course below).
                if (ImGui.SmallButton("Cancel###cancel-" + row.ComponentId + "-" + cohort.CohortId))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new CancelAcademyCourseCommand(colonyId, row.ComponentId, cohort.CohortId));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Stop this course.");
                ImGui.SameLine();
                if (cohort.Course == AcademyCourseKind.Class)
                {
                    ImGui.TextUnformatted(ColonyStaffingUi.ClassCohortText(cohort.Count, date));
                }
                else
                {
                    string who = "an officer";
                    var person = galaxy?.Commanders.FirstOrDefault(officer => officer.Id == cohort.OfficerId);
                    if (person != null)
                        who = OfficerLine(person);
                    ImGui.TextUnformatted(ColonyStaffingUi.CommandCohortText(who, date));
                }
            }

            int free = row.ClassSize - row.SeatsInUse;
            if (free < 0)
                free = 0;
            int max = academy.PeoplePerEnsign <= 0
                ? 0
                : (int)Math.Min((long)free, academy.Population / academy.PeoplePerEnsign);

            if (!_academyRecruits.TryGetValue(row.ComponentId, out int recruits))
                recruits = max >= 1 ? 1 : 0;
            if (recruits > max)
                recruits = max;
            if (recruits < 0)
                recruits = 0;

            if (!_academyOfficer.TryGetValue(row.ComponentId, out int selected))
                selected = -1;
            var ready = new List<CommanderSnapshot>();
            if (galaxy != null)
            {
                foreach (var officer in galaxy.Commanders)
                {
                    if (officer.Kind != CommanderKind.Navy)
                        continue;
                    if (CommandCourseRefusal(officer, row.MeanCap, enrolled) != null)
                        continue;
                    ready.Add(officer);
                }
            }
            if (selected >= 0 && ready.All(officer => officer.Id != selected))
                selected = -1;

            ImGui.SeparatorText("Officer training");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A class of recruits graduates as ensigns; a command course raises one officer's cap.\nPick recruits or an officer, then press Run class / Run command course.");
            if (max == 0)
                ImGui.BeginDisabled();
            if (DotSlider.SliderInt("Recruits###recruits-" + row.ComponentId, ref recruits, 0, Math.Max(max, 0)) && recruits > 0)
                selected = -1;
            if (max == 0)
            {
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    string why = free <= 0
                        ? "This academy has no free seats."
                        : "The colony has " + Stringify.Quantity(academy.Population) + " people. A recruit needs " + Stringify.Quantity(academy.PeoplePerEnsign) + ".";
                    ImGui.SetTooltip(why);
                }
            }

            long need = (long)recruits * academy.PeoplePerEnsign;
            ImGui.TextColored(Styles.DescriptiveColor,
                "Uses " + Stringify.Quantity(academy.PeoplePerEnsign) + " people per recruit. This run needs " + Stringify.Quantity(need) + ".");

            if (ready.Count == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "No officers are ready for a command course.");
            foreach (var officer in ready)
            {
                bool isSelected = selected == officer.Id;
                string label = OfficerLine(officer) + ". " + CommandCourseLabel(officer, row.MeanCap)
                    + "###officer-" + row.ComponentId + "-" + officer.Id;
                if (ImGui.Selectable(label, isSelected))
                {
                    if (isSelected)
                        selected = -1;
                    else
                    {
                        selected = officer.Id;
                        recruits = 0;
                    }
                }
            }

            bool command = selected >= 0 && recruits == 0;
            // Always shown as an ordinary auto-sized button (not full width, so it no longer reads as a header);
            // disabled with the reason inline and on hover when it can't run (item 10).
            string? runRefusal = CrewActions.RunCourseRefusal(free, recruits, command, row.FundsReason, academy.Population, academy.PeoplePerEnsign);
            string caption = command ? "Run command course" : "Run class (" + recruits.ToString("N0") + " recruits)";
            string runTip = command
                ? "Start a command course for the picked officer."
                : "Enrol " + recruits.ToString("N0") + " recruits. They graduate as ensigns in " + row.TrainingPeriodMonths + " months.";
            if (CrewBars.GatedButton(caption + "###run-" + row.ComponentId, runRefusal, runTip))
            {
                if (command)
                    _uiState.GameClient?.SubmitCommandAsync(
                        new AcademyCommandCourseCommand(colonyId, row.ComponentId, selected));
                else
                    _uiState.GameClient?.SubmitCommandAsync(
                        new TrainAcademyClassCommand(colonyId, row.ComponentId, recruits));
            }
            if (runRefusal != null)
                CrewBars.Warning(runRefusal);

            ImGui.Spacing();
            ImGui.SeparatorText("Crew training");
            DisplayCrewCourse(colonyId, row, academy.Population);

            _academyRecruits[row.ComponentId] = recruits;
            _academyOfficer[row.ComponentId] = selected;
        }

        /// <summary>
        /// The crew (ratings) course of one academy: a seats row in the Power tab look, the running crew cohorts
        /// with Cancel (the shared cancel command takes any cohort), then a trainee count (free crew seats by default)
        /// and Train crew, which sends TrainAcademyCrewCommand. Both are disabled with the reason when no course fits.
        /// </summary>
        private void DisplayCrewCourse(int colonyId, NavalAcademyClassView row, long population)
        {
            PowerBars.Rows("##crewCourse-" + row.ComponentId, new[] { CrewBars.CourseRow(row) }, 56f);

            foreach (var cohort in row.Cohorts)
            {
                if (cohort.Course != AcademyCourseKind.Crew)
                    continue;
                // Button first so the buttons line up whatever the counts and dates.
                if (ImGui.SmallButton("Cancel###cancel-crew-" + row.ComponentId + "-" + cohort.CohortId))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new CancelAcademyCourseCommand(colonyId, row.ComponentId, cohort.CohortId));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Stop this course. The trainees go back to the colony.");
                ImGui.SameLine();
                ImGui.TextUnformatted(cohort.Count.ToString("N0") + " crew in training, graduating " + DateDisplay.FormatDate(cohort.Graduation) + " into the pool.");
            }

            if (row.FundsReason.Length > 0)
                CrewBars.Warning(row.FundsReason);
            else if (row.CrewCourseReason.Length > 0)
                CrewBars.Warning(row.CrewCourseReason);

            string? refusal = CrewActions.TrainRefusal(row, population);
            int max = refusal == null ? CrewActions.TrainMax(row, population) : 0;
            if (max <= 0)
                refusal ??= "This academy has no free crew seats.";
            int count = CrewActions.ClampTrain(_academyCrewCount.TryGetValue(row.ComponentId, out int kept) ? kept : null, max);

            if (refusal != null)
                ImGui.BeginDisabled();
            ImGui.SetNextItemWidth(Math.Min(110f, ImGui.GetContentRegionAvail().X * 0.35f));
            if (ImGui.InputInt("###train-crew-count-" + row.ComponentId, ref count, 1, 10) && refusal == null)
            {
                count = CrewActions.ClampTrain(count, max);
                _academyCrewCount[row.ComponentId] = count;
            }
            if (refusal != null)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip((refusal ?? "Trainees, 1 to " + max.ToString("N0") + ". One colonist per seat.").Replace("%", "%%"));
            ImGui.SameLine();
            string tip = "Enrol " + count.ToString("N0") + " colonists. They graduate into the crew pool in "
                + row.CrewCourseLengthMonths.ToString("N0") + " months.";
            if (CrewBars.GatedButton("Train crew###train-crew-" + row.ComponentId, refusal, tip))
            {
                _uiState.GameClient?.SubmitCommandAsync(new TrainAcademyCrewCommand(colonyId, row.ComponentId, count));
                _academyCrewCount.Remove(row.ComponentId);
            }
            // The funds / course reasons are already shown above; any other refusal goes inline too.
            if (refusal != null && row.FundsReason.Length == 0 && row.CrewCourseReason.Length == 0)
                CrewBars.Warning(refusal);
        }

        private static string OfficerLine(CommanderSnapshot officer)
        {
            string rank = string.IsNullOrEmpty(officer.RankName) ? "Rank " + officer.Rank : officer.RankName;
            return rank + " " + officer.Name;
        }

        /// <summary>Null when the button may order the course. The sentence matches the server refusal.</summary>
        private static string? CommandCourseRefusal(CommanderSnapshot officer, int mean, HashSet<int> enrolled)
        {
            if (officer.IsAssigned)
                return "This officer is assigned.";
            if (enrolled.Contains(officer.Id))
                return "This officer is already on a course.";
            if (officer.ExperienceCap < mean)
                return null;
            if (officer.Rank < 4)
                return officer.Experience >= 8 ? null : "Experience " + officer.Experience + ". This course needs 8.";
            if (officer.Rank <= 5)
                return officer.Experience >= 16 ? null : "Experience " + officer.Experience + ". This course needs 16.";
            return "Rank is already 6. This course cannot raise it further.";
        }

        private static string CommandCourseLabel(CommanderSnapshot officer, int mean)
        {
            if (officer.ExperienceCap < mean)
                return "Raise the experience cap to " + mean + ".";
            if (officer.Rank < 4)
                return "Promote to rank 4.";
            return "Promote to rank 6.";
        }

    }
}
