using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Components;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Extensions;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Damage;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;
using Pulsar4X.Storage;
using Pulsar4X.Movement;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using SDL3;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public class ShipDesignWindow : UniquePulsarGuiWindow<ShipDesignWindow>
    {
        private bool ShowNoDesigns = false;
        private byte[] SelectedDesignName = Utils.BytesFromString("foo", ShipDesignUi.NameBufferSize);
        private List<string> _existingShipDesignNames = new();
        private List<string> _existingShipDesignIDs = new();
        private string SelectedExistingDesignID = String.Empty;
        private ShipDesign _workingDesign = null!;
        private bool SelectedDesignObsolete;
        private bool SelectedDesignTanker;
        // Station mode (docs/plans/stations.md): the design is a station, so the parts on offer and the statistics are a station's.
        private bool SelectedDesignStation;

        private List<ComponentDesign> AvailableShipComponents = new();
        private List<ComponentDesign> AllShipComponents = new();
        // The faction's designs when the parts were last listed: a new snapshot comes with every part saved.
        private ComponentDesignsSnapshot? _partsSeen;
        private static string[]? _sortedComponentNames;
        private int _componentFilterIndex = 0;
        private string _componentSearch = "";
        // Hide obsolete ship designs in the Existing Designs list, and obsolete parts in Available Components.
        private bool _hideObsoleteDesigns = true;
        private bool _hideObsoleteComponents = true;

        List<(ComponentDesign design, int count)> SelectedComponents = new List<(ComponentDesign design, int count)>();

        // Drag-and-drop reorder of the installed rows: the payload carries nothing, the dragged row index lives here.
        private const string ComponentRowPayload = "SHIP_DESIGN_COMPONENT_ROW";
        private int _dragComponentRow = -1;

        // The top-down ShipLayout editor: the view in the middle of the window, its rules and check in the right-hand tabs.
        private readonly ShipLayoutEditor _layoutEditor = new();

        // The 3D Preview in the plan's place: the ship as the map draws it, textured and painted, over the livery editor.
        private bool _showLivery;

        // The 3D assembly view of a design built from hull sections (docs/plans/hull-sections.md).
        private readonly HullAssemblyEditor _hullEditor = new();
        // The way the player last chose to build: a new design starts so.
        private bool _newOnSections;
        // The hull of the open design when it was last taken off its sections, to go back to.
        private ShipHullSpec? _parkedHull;

        /// <summary>The open design is put together by hand from hull sections, not laid out by the rules.</summary>
        bool OnSections => _workingDesign?.Hull != null;

        ComponentDesign? PartById(string id)
            => SelectedComponents.Select(c => c.design).FirstOrDefault(d => d.UniqueID == id)
                ?? (_factionInfoDB.ComponentDesigns.TryGetValue(id, out var design) ? design : null);
        private readonly ShipLiveryPreview _liveryPreview = new();
        private readonly ShipLiveryPanel _liveryPanel = new();

        // ADA-339: the part the Inspect tab shows: the last one clicked in the parts list, the design list or on the plan.
        private ComponentDesign? _inspectDesign;
        private string? _inspectSlotSeen;

        //TODO: armor, temporary, maybe density should be an "equvelent" and have a different mass? (damage calcs use density for penetration)
        List<ArmorBlueprint> _armorSelection = new List<ArmorBlueprint>();
        private string[]? _armorNames;
        private int _armorIndex = 0;
        private float _armorThickness = 10;
        // The top and bottom's armour; _armorThickness is the sides' (the belt).
        private float _armorTopBottom = 10;
        private ArmorBlueprint? _armor;
        private double _armorMass = 0;
        // The structural supports' material (an index into the armour list) and their mass (ShipSupports).
        private int _supportIndex = 0;
        private double _supportMass = 0;
        // A station's own structure, and the draw of its orbital facilities with every line at work, kW.
        private double _structureMass = 0;
        private double _industryPower = 0;





        //energy
        private double _estor;
        private double _egen;
        private double _solarArea;
        // Item 7: solar output at 1 AU from the viewed system's main star (fallback: the capital's system).
        private readonly SolarAt1AU _solar = new();
        private double _lifeSupportPower;
        private int _lifeSupportCapacity;
        private double _lifeSupportPerCrew;
        private double _lifeSupportFactor;
        // Item 73: life support for the needed crew plus the captain, and at full load with every passenger berth.
        private long _lifeSupportCrewPeople;
        private double _lifeSupportCrewPower;
        private long _lifeSupportFullPeople;
        private double _lifeSupportFullPower;
        // Item 73: the warp power ledger (sustain, life support, plant, solar at 1 AU), or null with no warp drive.
        private (double sustainKW, double lifeSupportKW, double plantKW, double solarKW)? _warpLedger;
        private double _warpSolarKW;
        private double _auxPower;
        private List<string> _auxPowerLines = new();

        //mass
        private double _massDry;
        private double _massWet;
        private double _volume;
        //warp
        private double _wcc;
        private double _wsc;
        private double _wec;
        private double _wspd;
        private double _wpow;
        private List<string> _warpWarnings = new();
        private List<string> _crewWarnings = new();
        private int _designCrew;
        private int _crewBerths;
        private int _officerSlots;
        private bool _designAutomated;
        private List<string> _berthRows = new();
        private List<string> _slotRows = new();
        //newt
        private double _tn;
        private double _ttwr;
        private double _dv;
        //fuel
        private double _fuelStoreMass;
        private double _fuelStoreVolume;
        private ICargoable? _fuelType;
        //cargo
        private double _cvol = 0;
        private double _trnge = 0;
        private double _trate = 0;
        private IReadOnlyList<CargoTypeCapacity> _cargoByType = Array.Empty<CargoTypeCapacity>();
        private bool _hasWarpDrive;
        // Max hull mass, energy per tonne and energy per jump; empty with no jump drive fitted.
        private IReadOnlyList<JumpDriveStatRow> _jumpRows = Array.Empty<JumpDriveStatRow>();
        private bool _hasNewtonianEngine;
        private bool _hasFuelStorage;


        bool DesignChanged = false;
        // The list's rows were reordered: the next update lays the unpinned parts out in the new order.
        bool _listReordered;
        // DesignChanged only means "recalculate stats this frame". Unsaved user edits
        // are tracked separately so switching or creating a design can ask first.
        private bool _dirty;
        private Action? _pendingDiscard;
        // Set when the server rejects a save; shown so a failed save isn't silent.
        private string? _saveError;
        // True while editing a not-yet-saved design (it has no server-side id), so the per-tick
        // refresh doesn't clobber it by auto-selecting the first existing design.
        private bool _editingNewDesign;

        private FactionInfoDB _factionInfoDB;
        // The Name field follows the faction's ship naming rule for a new design until the player types a name.
        private readonly AutoNameField _autoName = new();
        private readonly NameRulePopup _nameRule = new(ship: true);

        private ShipDesignWindow()
        {
            //_flags = ImGuiWindowFlags.NoCollapse;
            // The interactive designer evaluates client-side against the faction's design-time data
            // (components, ship designs, armor) exposed by the adapter; writes go through commands.
            if (_uiState.Lifecycle is not IDesignDataProvider provider
                || !provider.TryGetDesignData(out _factionInfoDB!, out _))
                throw new NullReferenceException("The game client cannot provide design data");

            RefreshComponentDesigns();
            RefreshArmor();
            RefreshExistingClasses();
        }

        // ExecuteSynchronously: in-process the command completes inline, so the continuation (which
        // touches UI state) runs on the UI thread before the next frame.
        private void SubmitCommand(GameCommand command, Action<CommandResult>? onResult = null)
        {
            _uiState.GameClient?.SubmitCommandAsync(command).ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully && onResult != null)
                    onResult(task.Result);
            }, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
        }

        public override void OnSystemTickChange(DateTime newDateTime)
        {
            RefreshComponentDesigns();
            RefreshExistingClasses();
        }

        internal static ShipDesignWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<ShipDesignWindow>(out var window))
            {
                return window;
            }

            window = _uiState.WindowManager.AddUniqueWindow(new ShipDesignWindow());
            window.RefreshComponentDesigns();
            window.RefreshExistingClasses();
            return window;
        }

        /// <summary>Lists the parts again when one was saved (in another tab of the Design panel, say). The design being edited is not touched.</summary>
        internal void RefreshPartsIfChanged()
        {
            var snapshot = _uiState.GameClient?.Galaxy?.ComponentDesigns;
            if (AllShipComponents.Count == _factionInfoDB.ComponentDesigns.Values.Count(d => !d.IsDeleted) && ReferenceEquals(snapshot, _partsSeen))
                return;
            _partsSeen = snapshot;
            RefreshComponentDesigns();
        }

        void RefreshComponentDesigns()
        {
            string? shownType = _componentFilterIndex > 0 ? _sortedComponentNames?[_componentFilterIndex] : null;
            AllShipComponents = _factionInfoDB.ComponentDesigns.Values.Where(d => !d.IsDeleted).ToList();
            // The orbital facilities and the sectors' workshops first: only a station is offered them (Offers).
            AllShipComponents.Sort((a, b) => (Stations.IsStationFacility(b), a.Name).CompareTo((Stations.IsStationFacility(a), b.Name)));

            var templatesByGroup = AllShipComponents.GroupBy(t => t.ComponentType);
            var groupNames = templatesByGroup.Select(g => g.Key).ToList();
            var sortedTempGroupNames = groupNames.OrderBy(name => name).ToArray();
            _sortedComponentNames = new string[sortedTempGroupNames.Length + 1];
            _sortedComponentNames[0] = "All";
            Array.Copy(sortedTempGroupNames, 0, _sortedComponentNames, 1, sortedTempGroupNames.Length);
            // The first part of a new type moves the others' places in the list: the type picked stays picked.
            _componentFilterIndex = Math.Max(0, Array.IndexOf(_sortedComponentNames, shownType));

            if(_componentFilterIndex == 0)
            {
                AvailableShipComponents = new List<ComponentDesign>(AllShipComponents);
            }
            else
            {
                AvailableShipComponents = AllShipComponents.Where(t => t.ComponentType.Equals(_sortedComponentNames[_componentFilterIndex])).ToList();
            }
        }

        void RefreshExistingClasses()
        {
            var designs = ObsoleteDesignUi.Visible(_factionInfoDB.ShipDesigns.Values, d => d.IsObsolete, _hideObsoleteDesigns);
            designs.Sort((a, b) => a.Name.CompareTo(b.Name));
            _existingShipDesignNames = new List<string>();
            _existingShipDesignIDs = new List<string>();
            foreach (var design in designs)
            {
                _existingShipDesignIDs.Add(design.UniqueID);
                _existingShipDesignNames.Add(design.Name);
            }

            if(_existingShipDesignNames.Count == 0)
            {
                // A new design being drawn stays on screen.
                ShowNoDesigns = !_editingNewDesign;
                return;
            }
            if(SelectedExistingDesignID.IsNullOrEmpty() && !_editingNewDesign && _existingShipDesignNames.Count > 0)
            {
                // In the Stations tab only a station is picked, and in the Ships tab only a ship.
                string? first = _existingShipDesignIDs.FirstOrDefault(id => _scope == null || _factionInfoDB.ShipDesigns[id].Station == _scope);
                if (first != null)
                    Select(_factionInfoDB.ShipDesigns[first]);
                else if (_scope is { } kind)
                    StartNewDesign(kind);
            }

            ShowNoDesigns = false;
        }

        void RefreshArmor()
        {
            var factionData = _factionInfoDB.Data;
            _armorNames = new string[factionData.Armor.Count];
            _armorSelection.Clear();
            int i = 0;
            foreach (var kvp in factionData.Armor)
            {
                var armorMat = factionData.CargoGoods.GetAny(kvp.Value.ResourceID);
                _armorSelection.Add(kvp.Value);

                _armorNames[i] = !string.IsNullOrEmpty(kvp.Value.Name) ? kvp.Value.Name : armorMat?.Name ?? "Unknown";
                i++;
            }
            // The default armour, else the first one by id when a mod renamed or dropped it; null when the faction has none.
            _armor = ModDataReferences.PreferredOrFirst(factionData.Armor, CoreIds.DefaultArmor);
            _armorThickness = 3;
            _armorTopBottom = 3;
        }

        void Select(ShipDesign design)
        {
            // Edit a local clone; track the ORIGINAL id (the clone gets a fresh one) so the list
            // highlight matches and a save updates the right design server-side.
            _workingDesign = design.Clone(_factionInfoDB);
            SelectedExistingDesignID = design.UniqueID;
            _editingNewDesign = false;
            // An existing design keeps its name; the Auto button renames it by the rule.
            _autoName.KeepName();
            SelectedDesignName = Utils.BytesFromString(_workingDesign.Name, ShipDesignUi.NameBufferSize);
            SelectedComponents = _workingDesign.Components;
            // ADA-340: a design saved with a row of 0 shows without it (slot ids do not change: a row of 0 has no slots).
            ShipDesignUi.RemoveEmptyRows(SelectedComponents);
            ShipDesignLayout.HoldSavedPlan(_workingDesign, ShipDesignLayout.DataFor(_factionInfoDB));
            SelectedDesignObsolete = _workingDesign.IsObsolete;
            SelectedDesignTanker = _workingDesign.Tanker;
            OpenHull();
            // The plan is a hull's: a station opens in 3D.
            if (SelectedDesignStation != _workingDesign.Station || OnSections)
                _showLivery = _workingDesign.Station && !OnSections;
            SelectedDesignStation = _workingDesign.Station;
            _armor = _workingDesign.Armor.type;
            _armorIndex = _armorSelection.IndexOf(_armor);
            _armorThickness = _workingDesign.Armor.thickness;
            _armorTopBottom = _workingDesign.ArmorTopBottomMm;
            _supportIndex = Math.Max(0, _armorSelection.IndexOf(ShipSupports.MaterialOf(_workingDesign, _factionInfoDB.Data)!));
            DesignChanged = true;
            _dirty = false;
            _pendingDiscard = null;
            UpdateShipStats();
        }

        /// <summary>Opens the designer on the saved design <paramref name="designId"/>, or on a new design when it is null.
        /// Unsaved changes to the open design are asked about first.</summary>
        internal void Open(string? designId) => Open(designId, null);

        /// <summary>Opens the Design panel's Ships tab (<paramref name="station"/> false) or Stations tab (true) on the saved design
        /// <paramref name="designId"/>, or on a new design of that kind when it is null. Unsaved changes to the open design are asked about first.</summary>
        internal void Open(string? designId, bool? station)
        {
            UseScope(station);
            _used = true;
            if (_scope is { } opened)
                _scopeUsed.Add(opened);
            if (designId == null)
                RequestIfClean(() => StartNewDesign(station ?? false));
            else if (designId != SelectedExistingDesignID && _factionInfoDB.ShipDesigns.TryGetValue(designId, out var design))
                RequestIfClean(() => Select(design));
        }

        // Opened or drawn at least once, so there is something to come back to.
        bool _used;

        /// <summary>The Design panel's Ship tab: the design as it was left, or a new one the first time.</summary>
        internal void Resume() => Resume(null);

        /// <summary>The Design panel's Ships or Stations tab: its own draft as it was left, or a new design of that kind the first time.</summary>
        internal void Resume(bool? station)
        {
            UseScope(station);
            if (!_used)
                Open(null, station);
        }

        // ---- Ships and Stations tabs: one draft each -------------------------------------------------------------------

        /// <summary>
        /// Which Design panel tab draws the designer: false for Ships, true for Stations, null for the standalone window.
        /// The Ships and Stations tabs each keep their own draft, swapped in and out as the tabs change.
        /// </summary>
        bool? _scope;
        readonly Dictionary<bool, ShipDraft> _parked = new();
        // The first visit to each tab starts a new design of that kind.
        readonly HashSet<bool> _scopeUsed = new();

        /// <summary>The design being edited and everything about editing it, so a tab can put it aside and take it back later.</summary>
        sealed class ShipDraft
        {
            public bool ShowNoDesigns;
            public byte[] Name = Array.Empty<byte>();
            public string ExistingId = string.Empty;
            public ShipDesign Working = null!;
            public bool Obsolete, Tanker, Station;
            public List<(ComponentDesign design, int count)> Components = new();
            public bool ShowLivery;
            public ShipHullSpec? ParkedHull;
            public ComponentDesign? Inspect;
            public string? InspectSlotSeen;
            public int ArmorIndex;
            public float ArmorThickness, ArmorTopBottom;
            public ArmorBlueprint? Armor;
            public int SupportIndex;
            public bool Dirty, EditingNew;
            public Action? PendingDiscard;
            public string? SaveError;
            public bool AutoName;
        }

        ShipDraft Capture()
        {
            // The name field is the one being edited; keep the working design in step with it.
            return new ShipDraft
            {
                ShowNoDesigns = ShowNoDesigns,
                Name = SelectedDesignName,
                ExistingId = SelectedExistingDesignID,
                Working = _workingDesign,
                Obsolete = SelectedDesignObsolete,
                Tanker = SelectedDesignTanker,
                Station = SelectedDesignStation,
                Components = SelectedComponents,
                ShowLivery = _showLivery,
                ParkedHull = _parkedHull,
                Inspect = _inspectDesign,
                InspectSlotSeen = _inspectSlotSeen,
                ArmorIndex = _armorIndex,
                ArmorThickness = _armorThickness,
                ArmorTopBottom = _armorTopBottom,
                Armor = _armor,
                SupportIndex = _supportIndex,
                Dirty = _dirty,
                EditingNew = _editingNewDesign,
                PendingDiscard = _pendingDiscard,
                SaveError = _saveError,
                AutoName = _autoName.Auto,
            };
        }

        void Restore(ShipDraft d)
        {
            ShowNoDesigns = d.ShowNoDesigns;
            SelectedDesignName = d.Name;
            SelectedExistingDesignID = d.ExistingId;
            _workingDesign = d.Working;
            SelectedDesignObsolete = d.Obsolete;
            SelectedDesignTanker = d.Tanker;
            SelectedDesignStation = d.Station;
            SelectedComponents = d.Components;
            _showLivery = d.ShowLivery;
            _inspectDesign = d.Inspect;
            _inspectSlotSeen = d.InspectSlotSeen;
            _armorIndex = d.ArmorIndex;
            _armorThickness = d.ArmorThickness;
            _armorTopBottom = d.ArmorTopBottom;
            _armor = d.Armor;
            _supportIndex = d.SupportIndex;
            _dirty = d.Dirty;
            _editingNewDesign = d.EditingNew;
            _pendingDiscard = d.PendingDiscard;
            _saveError = d.SaveError;
            if (d.AutoName) _autoName.StartNew(); else _autoName.KeepName();
            OpenHull();
            _parkedHull = d.ParkedHull;
            DesignChanged = true;
        }

        /// <summary>Puts aside the draft of the tab drawn last and brings back the draft of <paramref name="scope"/>.</summary>
        void UseScope(bool? scope)
        {
            if (scope == _scope)
                return;
            if (_scope is { } previous && _workingDesign != null)
                _parked[previous] = Capture();
            else if (_scope == null && _workingDesign != null)
            {
                // Leaving the standalone window: what it shows becomes the draft of the tab of its kind.
                bool kind = SelectedDesignStation;
                _parked[kind] = Capture();
                _scopeUsed.Add(kind);
            }
            _scope = scope;
            if (scope is not { } next)
                return;
            _used = _scopeUsed.Contains(next);
            if (_parked.Remove(next, out var draft))
                Restore(draft);
            else if (_workingDesign != null && SelectedDesignStation != next)
            {
                // Nothing kept for this tab yet, and what is open is the other kind: start afresh.
                _used = false;
                SelectedExistingDesignID = string.Empty;
                _editingNewDesign = false;
                _dirty = false;
            }
            else if (_workingDesign != null && !_used)
            {
                // What is open is already of this kind (from the standalone window): keep it as this tab's draft.
                _used = true;
            }
            if (_used)
                _scopeUsed.Add(next);
        }

        /// <summary>The tab's kind, or null in the standalone window.</summary>
        bool? ScopeStation => _scope;

        /// <summary>Test hook: the Design panel tab the designer last drew for (false Ships, true Stations, null standalone).</summary>
        internal bool? ScopeForTest => _scope;

        /// <summary>Test hook: the parts on offer.</summary>
        internal IReadOnlyList<ComponentDesign> PartsForTest => AvailableShipComponents;

        /// <summary>Developer-only (perf autotest): opens <paramref name="design"/> for editing, its layout band expanded and in 3D.</summary>
        internal Model3DView AutotestOpen3D(ShipDesign design)
        {
            Select(design);
            _layoutEditor.AutotestShow3D();
            return _layoutEditor.AutotestView3D;
        }

        /// <summary>Developer-only (designer play test): the design being edited, and its layout editor.</summary>
        internal ShipDesign? AutotestWorkingDesign => _workingDesign;

        internal ShipLayoutEditor AutotestLayoutEditor => _layoutEditor;

        internal HullAssemblyEditor AutotestHullEditor => _hullEditor;

        /// <summary>Developer-only (layout autotest): opens <paramref name="design"/> for editing.</summary>
        internal void AutotestSelect(ShipDesign design) => Select(design);

        /// <summary>Developer-only (autotests, while <see cref="DesignerUiHooks.Recording"/>): the window's position and size on the
        /// last frame, and whether it was collapsed (its size is then the title bar's).</summary>
        internal (Vector2 Pos, Vector2 Size, bool Collapsed) AutotestFrame;

        /// <summary>Developer-only (designer play test): the next frame places the window at this spot and size.</summary>
        internal (Vector2 Pos, Vector2 Size)? AutotestPlaceNext;

        internal override void Display()
        {
            if(!IsActive) return;
            long stage = System.Diagnostics.Stopwatch.GetTimestamp();
            DisplayWindow();
            FrameStages.Add("designer.window", stage);
        }

        void DisplayWindow()
        {
            // Fit the viewport left of the 256 px selector (Systems / Celestial Bodies tree), so at 1280 px the
            // tree doesn't cover the Statistics column and its warnings.
            var viewport = ImGui.GetMainViewport();
            // While the app is minimised the viewport is 0x0: no fit to it (the first-use size would be the 320x240 floor).
            var fit = WindowSizeKeeper.IsDegenerate(viewport.WorkSize) ? PreferredDesignerSize : FitDesignerSize(viewport.WorkSize, SelectorWidth);
            ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(DesignerMargin, DesignerTop), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(fit, ImGuiCond.FirstUseEver);
            // The size constraints come from the viewport, so they are left out while it is 0x0 (minimised), and the keeper puts
            // the player's size back when it has been clamped (see WindowSizeKeeper).
            var plan = AutotestOldSizing
                ? new WindowSizeKeeper.Plan(true, MinDesignerSize(FitDesignerSize(viewport.WorkSize, SelectorWidth)), viewport.WorkSize, null, null)
                : _sizeKeeper.Before(viewport.WorkPos, viewport.WorkSize, MinDesignerSize(fit));
            if (plan.Constrain)
                ImGui.SetNextWindowSizeConstraints(plan.Min, plan.Max);
            if (plan.Size is { } keptSize)
                ImGui.SetNextWindowSize(keptSize, ImGuiCond.Always);
            if (plan.Pos is { } keptPos)
                ImGui.SetNextWindowPos(keptPos, ImGuiCond.Always);
            if (AutotestPlaceNext is { } place)
            {
                ImGui.SetNextWindowPos(place.Pos, ImGuiCond.Always);
                ImGui.SetNextWindowSize(place.Size, ImGuiCond.Always);
                AutotestPlaceNext = null;
            }

            using (var w = Window.Scope("Ship Design", ref IsActive, _flags))
            {
                if (DesignerUiHooks.Recording)
                    AutotestFrame = (ImGui.GetWindowPos(), ImGui.GetWindowSize(), ImGui.IsWindowCollapsed());
                if (w.Visible)
                {
                    // Drawn, so not collapsed: the size is the window's own, not just its title bar.
                    _sizeKeeper.After(ImGui.GetWindowPos(), ImGui.GetWindowSize());
                    UseScope(null);
                    _embedded = false;
                    DrawContent();
                }
            }
        }

        // Drawn inside the Design panel: the panel's list stands in for the designer's own list of designs.
        bool _embedded;

        /// <summary>The designer inside another window (the Design panel), without its own list of designs.</summary>
        internal void DrawEmbedded() => DrawEmbedded(null);

        /// <summary>The designer inside the Design panel's Ships tab (<paramref name="station"/> false) or Stations tab (true).</summary>
        internal void DrawEmbedded(bool? station)
        {
            UseScope(station);
            _embedded = true;
            DrawContent();
        }

        void DrawContent()
        {
            _used = true;
            DesignerUiHooks.Box("window", ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
            if(_existingShipDesignNames.Count != ObsoleteDesignUi.Visible(_factionInfoDB.ShipDesigns.Values, d => d.IsObsolete, _hideObsoleteDesigns).Count)
            {
                RefreshExistingClasses();
            }
            RefreshPartsIfChanged();

            float top = ImGui.GetCursorPosY();

            if(ShowNoDesigns)
            {
                DrawDesignSidebar();
                ImGui.SameLine();
                ImGui.SetCursorPosY(top);
                if (!_embedded)
                {
                    DisplayExistingDesigns();
                    ImGui.SameLine();
                    ImGui.SetCursorPosY(top);
                }
                ImGui.Text("Create a new design to begin editing.");
                DrawUnsavedPopup();
                return;
            }

            UpdateShipStats();
            DesignBar();
            // A station goes nowhere, so nothing is said of how it would.
            bool ship = !SelectedDesignStation;
            var statSections = ShipDesignUi.StatSections(ship && _hasNewtonianEngine, _hasFuelStorage, ship && _hasWarpDrive,
                ShipDesignUi.HasPowerStats(_egen, _estor, _lifeSupportFullPower, _auxPower, _solarArea), _cargoByType.Count,
                ship && _jumpRows.Count > 0, SelectedDesignStation);

            DisplayViewFirst(statSections);

            DrawUnsavedPopup();
        }

        /// <summary>
        /// The bar over the designer: the design's state in words (can't fly and why, layout issues, unsaved changes), Copy, and the
        /// name beside Save, so saving and what is wrong are in view whichever tab is open.
        /// </summary>
        const string PreviewLabel = "  3D Preview  ";

        void DesignBar()
        {
            float saveW = Kit.Measure(ShipDesignSaveUi.CopyLabel, Kit.BodyPx).X + Kit.BodyPx + 32;
            float copyW = Kit.Measure("Copy", Kit.BodyPx).X + 26;
            float previewW = Kit.Measure(PreviewLabel, Kit.BodyPx).X + 26;
            float h = Kit.BodyPx + 14;
            float top = ImGui.GetCursorPosY();
            // What the buttons and the gaps leave is for the name and the state.
            float room = ImGui.GetContentRegionAvail().X - saveW - copyW - previewW - 34;
            float nameW = Math.Clamp(room * 0.6f, 160, 420);

            // The state, in words, with its colour.
            var reasons = InvalidReasons();
            int issues = OnSections ? _hullEditor.Warnings.Count : _layoutEditor.CheckCount;
            var (state, colour, tip) = reasons.Count > 0
                ? SelectedDesignStation
                    ? ($"Not ready: {reasons[0].TrimEnd('.')}", Kit.Danger, "No station can be built from it yet:\n" + string.Join("\n", reasons))
                    : ($"Can't fly: {reasons[0].TrimEnd('.')}", Kit.Danger, "No ship can be built from it until it can fly:\n" + string.Join("\n", reasons))
                : _saveError != null ? ($"Not saved: {_saveError}", Kit.Danger, _saveError)
                : issues > 0 ? (issues == 1 ? "1 layout issue: see Check" : $"{issues} layout issues: see Check", Kit.Warning, OnSections ? "The Check tab lists them. The design can be built all the same." : "The Check tab lists them, each with a fix.")
                : _dirty || _editingNewDesign ? ("Unsaved changes", Kit.Muted, "Save to keep them. Ships already built keep their design.")
                : ("Saved, ready to build", Kit.Muted, SelectedDesignStation
                    ? "Build it under Production: at an Orbital Drydock, which releases it straight into orbit, or at a ground yard when the slip and the pad take its mass."
                    : "Build it at a shipyard under Production.");
            float stateW = MathF.Max(40, room - nameW);
            var p = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(stateW, h));
            Kit.Tip(tip);
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(p + new Vector2(5, h * 0.5f), 4, Kit.U32(colour));
            Kit.TextFit(p + new Vector2(16, (h - Kit.BodyPx) * 0.5f), state, stateW - 16, colour);

            ImGui.SameLine(0, 10);
            if (Kit.Button((_showLivery ? (OnSections ? "Back to assembly" : "Back to plan") : PreviewLabel) + "###ship-3d-preview", Kit.Tone.Secondary, null, previewW, h))
                _showLivery = !_showLivery;
            DesignerUiHooks.Item("ship-3d-preview");
            Kit.Tip(_showLivery ? (OnSections ? "Back to putting it together." : "Back to the layout plan.") : "See the ship as the map draws it, and paint it: this class's livery, or your whole faction's.");
            ImGui.SameLine(0, 8);
            bool canCopy = !_editingNewDesign && !SelectedExistingDesignID.IsNullOrEmpty() && _armor != null;
            if (Kit.Button("Copy##copy-ship-design", Kit.Tone.Secondary, null, copyW, h, enabled: canCopy))
                CopySelectedDesign();
            Kit.Tip(canCopy ? "Start a new design from this one. The original stays as it is." : "Save the design first, then copy it.");
            ImGui.SameLine(0, 8);
            if (ImGui.BeginChild("##design-name", new Vector2(nameW, h + 2), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground))
            {
                ImGui.SetCursorPosY(MathF.Max(0, (h - ImGui.GetFrameHeight()) * 0.5f));
                DisplayNameField();
            }
            ImGui.EndChild();
            DesignerUiHooks.Item("design-name");
            Kit.Tip("The design's name. Aa and Auto name it by your naming rules.");
            ImGui.SameLine(0, 8);
            NewShipButton();
            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), top + h + 10));
        }

        /// <summary>The designer's layout: a slim parts list (and the designs) on the left, the view in the middle with the selected
        /// part's controls under it, and Design / Stats / Rules / Check tabs on the right.</summary>
        void DisplayViewFirst(IReadOnlyList<StatSectionRows> statSections)
        {
            var content = ImGui.GetContentRegionAvail();
            var style = ImGui.GetStyle();
            float rightWidth = Math.Clamp(content.X * 0.3f, 300f, 480f);
            float sidebarWidth = SidebarWidth(content.X);
            float middleWidth = Math.Max(120f, content.X - sidebarWidth - rightWidth - 2 * style.ItemSpacing.X);

            DrawDesignSidebar();
            ImGui.SameLine();
            if (ImGui.BeginChild("designer-middle", new Vector2(middleWidth, content.Y)))
                ViewWithSelected();
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("designer-right", new Vector2(rightWidth, content.Y), ImGuiChildFlags.Borders))
                RightTabs(statSections);
            ImGui.EndChild();
        }

        readonly DesignFilterWidget _shipListFilter = new(), _stationListFilter = new();

        /// <summary>
        /// The one left column of the Ships and Stations designers: the parts on offer and the inspected part (Parts | Inspect) on
        /// top, and every saved design of this kind under them, down to the bottom of the window. A click on a saved design loads
        /// it, asking first if the open design has unsaved changes.
        /// </summary>
        void DrawDesignSidebar()
        {
            var room = ImGui.GetContentRegionAvail();
            DesignerSidebar.Draw("ship-sidebar", new Vector2(SidebarWidth(room.X), room.Y), DesignerSidebar.PartsTopShare, LeftTabs, DrawAllShips);
        }

        /// <summary>The shared sidebar width, widened when needed so "Create New Design" and "Copy Design" fit side by side.</summary>
        static float SidebarWidth(float roomX)
        {
            var style = ImGui.GetStyle();
            float buttons = ImGui.CalcTextSize("Create New Design").X + ImGui.CalcTextSize("Copy Design").X
                + 4 * style.FramePadding.X + style.ItemSpacing.X + 2 * style.WindowPadding.X + 2 * style.ChildBorderSize + 4f;
            return MathF.Max(DesignerSidebar.Width(roomX), buttons);
        }

        /// <summary>A new design, as a ship or as a station. A fresh design is not marked as changed by being made a station.</summary>
        void StartNewDesign(bool station)
        {
            CreateNewDesign();
            if (station && _workingDesign != null)
            {
                SelectedDesignStation = true;
                SelectedDesignTanker = false;
                _workingDesign.Station = true;
                _showLivery = !OnSections;
                DesignChanged = true;
            }
        }

        DesignFilterEntry DescribeShipDesign(ShipDesign design)
        {
            string kind = design.Station ? "Station" : "Ship";
            string own = DesignerSidebar.IsCustomDesign(design.UniqueID) ? "Your own" : "Stock design";
            // Scoped to ships or to stations, the Ship/Station category would only repeat the tab.
            var categories = _scope == null ? new[] { kind, own } : new[] { own };
            return new DesignFilterEntry(design.Name, categories, kind)
            {
                IsObsolete = design.IsObsolete,
            };
        }

        void DrawAllShips()
        {
            bool stations = _scope == true;
            if (_scope == null)
                DisplayHelpers.Header("All Ships & Stations",
                    "Every saved ship and station design. Click one to edit it.\n" +
                    "Designs of your own are green; designs that came with the game data are white.\n" +
                    "Right-click a design to delete it, or to mark it obsolete or current. An obsolete design\n" +
                    "is not offered for new production; ships already built keep working.");
            else
                DisplayHelpers.Header(stations ? "All Stations" : "All Ships",
                    (stations ? "Every saved station design. Click one to edit it.\n" : "Every saved ship design. Click one to edit it.\n") +
                    "Designs of your own are green; designs that came with the game data are white.\n" +
                    "Right-click a design to delete it, or to mark it obsolete or current. An obsolete design\n" +
                    "is not offered for new production; ships already built keep working.");
            var all = _factionInfoDB.ShipDesigns.Values.Where(d => _scope == null || d.Station == stations).ToList();
            var filter = stations ? _stationListFilter : _shipListFilter;
            filter.Draw(_scope == null ? "##ship-list-filter" : stations ? "##station-list-filter" : "##ship-list-filter", all, DescribeShipDesign, out var filtered);
            filtered.Sort((a, b) =>
            {
                int c = DesignerSidebar.IsCustomDesign(b.UniqueID).CompareTo(DesignerSidebar.IsCustomDesign(a.UniqueID));
                if (c == 0) c = a.Station.CompareTo(b.Station);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            // Keep the buttons in view under the list.
            float buttonsHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
            if (ImGui.BeginChild("##ship-sidebar-list", new Vector2(0, MathF.Max(1f, ImGui.GetContentRegionAvail().Y - buttonsHeight))))
            {
                foreach (var design in filtered)
                    DrawShipDesignRow(design);
            }
            ImGui.EndChild();

            ImGui.Separator();
            if (ImGui.Button("Create New Design###sidebar-create-new"))
                RequestIfClean(() => StartNewDesign(_scope ?? SelectedDesignStation));
            bool canCopy = !_editingNewDesign && !SelectedExistingDesignID.IsNullOrEmpty() && _armor != null;
            if (!canCopy) ImGui.BeginDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Copy Design###sidebar-copy") && canCopy)
                CopySelectedDesign();
            if (!canCopy) ImGui.EndDisabled();
        }

        void DrawShipDesignRow(ShipDesign design)
        {
            {
                string designID = design.UniqueID;
                bool isSelected = designID.Equals(SelectedExistingDesignID);
                bool obsolete = design.IsObsolete;
                bool prototype = design.DesignVersion == 0;
                string label = ObsoleteDesignUi.Label(isSelected ? ShipDesignUi.DirtyName(design.Name, _dirty) : design.Name, obsolete);
                string versionText = prototype ? "P" : design.DesignVersion.ToString();
                bool custom = DesignerSidebar.IsCustomDesign(designID);
                bool tint = obsolete || custom;
                if (tint)
                    ImGui.PushStyleColor(ImGuiCol.Text, obsolete ? Styles.DescriptiveColor : Styles.GoodColor);
                if (ImGui.Selectable(label + "###ship-sidebar-design-" + designID, isSelected) && !isSelected)
                {
                    string id = designID;
                    RequestIfClean(() => Select(_factionInfoDB.ShipDesigns[id]));
                }
                if (tint)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip((design.Station ? "Station" : "Ship") + ", version " + versionText + (custom ? ", your own design" : ", from the game data"));

                if (ImGui.BeginPopupContextItem())
                {
                    if (ImGui.MenuItem("Delete###sidebar-delete-" + designID))
                    {
                        SubmitCommand(new DeleteShipDesignCommand(_uiState.GameClient!.Session.FactionId, designID),
                            _ =>
                            {
                                SelectedExistingDesignID = String.Empty;
                                RefreshExistingClasses();
                            });
                    }
                    if (ImGui.MenuItem(ObsoleteDesignUi.ToggleLabel(obsolete) + "###sidebar-obsolete-" + designID))
                    {
                        string id = designID;
                        bool nowObsolete = !obsolete;
                        SubmitCommand(ObsoleteDesignUi.ToggleShip(_uiState.GameClient!.Session.FactionId, id, obsolete),
                            result =>
                            {
                                if (!result.Accepted)
                                    return;
                                if (id.Equals(SelectedExistingDesignID))
                                {
                                    if (nowObsolete && _hideObsoleteDesigns)
                                        SelectedExistingDesignID = String.Empty;
                                    else
                                        SelectedDesignObsolete = nowObsolete;
                                }
                                RefreshExistingClasses();
                            });
                    }
                    ImGui.EndPopup();
                }
            }
        }

        /// <summary>The parts on offer and the existing designs, as two tabs.</summary>
        void LeftTabs()
        {
            FollowPlanSelection();
            // The Ships and Stations tabs each design one kind; only the standalone window switches between them.
            if (!_embedded)
            {
                int mode = SelectedDesignStation ? 1 : 0;
                if (Kit.Segmented("designer-mode", ref mode, new[] { "Ship", "Station" }))
                    SetStation(mode == 1);
                DesignerUiHooks.Item("designer-mode");
                ImGui.Spacing();
            }
            if (!ImGui.BeginTabBar("##designer-left-tabs"))
                return;
            bool parts = ImGui.BeginTabItem("Parts##tab-parts");
            DesignerUiHooks.Item("tab-parts");
            if (parts)
            {
                DisplayComponentSelection(slim: true);
                ImGui.EndTabItem();
            }
            bool inspect = ImGui.BeginTabItem("Inspect##tab-inspect");
            DesignerUiHooks.Item("tab-inspect");
            if (inspect)
            {
                DisplayInspector();
                ImGui.EndTabItem();
            }
            // The saved designs are listed under this panel, in the sidebar.
            ImGui.EndTabBar();
        }

        /// <summary>Makes the open design a station or a ship. Its parts stay; one that has no place in the other is named as a problem.</summary>
        void SetStation(bool station)
        {
            SelectedDesignStation = station;
            SelectedDesignTanker &= !station;
            _workingDesign.Station = station;
            _showLivery = station && !OnSections;
            MarkEdited();
        }

        /// <summary>
        /// Whether the parts list offers <paramref name="part"/>. A station is offered the orbital facilities, the sectors' workshops
        /// and every ship part but the ones that move a ship.
        /// </summary>
        bool Offers(ComponentDesign part)
            => (OnSections || !HullParts.IsSection(part)) && (SelectedDesignStation
                ? !Stations.IsPropulsion(part) && Stations.MountRefusal(part, true) == null
                    && (part.ComponentMountType.HasFlag(ComponentMountType.ShipComponent) || Stations.IsStationFacility(part))
                : part.ComponentMountType.HasFlag(ComponentMountType.ShipComponent));

        /// <summary>A design just opened: the assembly view starts afresh on it.</summary>
        void OpenHull()
        {
            _parkedHull = null;
            _hullEditor.Open();
            LoadHull(false);
        }

        void LoadHull(bool undoable)
        {
            if (_workingDesign?.Hull is { } hull)
                _hullEditor.Load(hull, PartById, ShipDesignLayout.DataFor(_factionInfoDB), undoable);
        }

        /// <summary>
        /// Builds the open design from hull sections, or gives it back to the layout rules. Parts already in it get a first hull round them
        /// (<see cref="HullEdits.Enclose"/>); the sections leave the list with the hull. Going back finds the hull as it was
        /// left, unless other parts have come since.
        /// </summary>
        void SetOnSections(bool onSections)
        {
            if (_workingDesign == null || onSections == OnSections)
                return;
            var data = ShipDesignLayout.DataFor(_factionInfoDB);
            _newOnSections = onSections;
            _showLivery = SelectedDesignStation && !onSections;
            if (onSections)
            {
                Dictionary<string, int> Counts(IEnumerable<(ComponentDesign design, int count)> rows)
                    => rows.Where(r => !HullParts.IsSection(r.design)).GroupBy(r => r.design.UniqueID).ToDictionary(g => g.Key, g => g.Sum(r => r.count));
                bool Same(Dictionary<string, int> a, Dictionary<string, int> b) => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out int n) && n == kv.Value);
                var parked = _parkedHull == null ? null : HullAssembly.Build(_parkedHull, PartById, data, out _);
                if (parked != null && Same(Counts(SelectedComponents), Counts(parked.Parts.Select(p => (p.Design, 1)))))
                    _workingDesign.Hull = _parkedHull;
                else
                {
                    var sections = AllShipComponents.Where(p => HullParts.IsSection(p) && !p.IsObsolete && !DesignerWidgetHelper.IsPrototype(_factionInfoDB.Data, p)).ToList();
                    _workingDesign.Hull = HullEdits.Enclose(SelectedComponents, sections, data);
                }
                // The list has what the hull was built with. A part it has no place for is put loose beside it (UpdateShipStats).
                if (HullAssembly.Build(_workingDesign.Hull!, PartById, data, out _) is { } assembly)
                {
                    SelectedComponents.RemoveAll(c => HullParts.IsSection(c.design));
                    SelectedComponents.AddRange(assembly.Sections.GroupBy(p => p.Design.UniqueID).Select(g => (g.First().Design, g.Count())));
                }
                _hullEditor.Open();
            }
            else
            {
                _parkedHull = _workingDesign.Hull;
                _workingDesign.Hull = null;
                SelectedComponents.RemoveAll(c => HullParts.IsSection(c.design));
            }
            _workingDesign.Layout = null;
            MarkEdited();
        }

        /// <summary>Keeps the hull and the parts list naming the same parts, after a change to the list.</summary>
        void FitHullToList()
        {
            if (_workingDesign?.Hull is not { } hull)
                return;
            int looseBefore = _hullEditor.Problems.Count;
            _workingDesign.Hull = HullEdits.Fitted(hull, SelectedComponents, ShipDesignLayout.DataFor(_factionInfoDB));
            if (ReferenceEquals(hull, _workingDesign.Hull) && _hullEditor.Assembly != null)
                return;
            LoadHull(true);
            if (_hullEditor.Problems.Count > looseBefore)
                _hullEditor.SetStatus(_hullEditor.Assembly!.Sections.Any()
                    ? "It has no free place on the hull, or no room in it. Add a hull section, or drag it where you want it."
                    : "Add a hull section to hold it.", true);
        }

        /// <summary>
        /// ADA-339: every stat of one part. It shows the part last clicked in the parts list or the design's list, or selected on the
        /// plan; the combo picks any part on offer.
        /// </summary>
        void DisplayInspector()
        {
            var parts = AllShipComponents.Where(Offers).ToList();
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (ImGui.BeginCombo("##inspect-part", _inspectDesign?.Name ?? "Pick a part"))
            {
                foreach (var part in parts)
                    if (ImGui.Selectable(part.Name + "##inspect-" + part.UniqueID, part == _inspectDesign))
                        _inspectDesign = part;
                ImGui.EndCombo();
            }
            if (_inspectDesign == null)
            {
                ImGui.TextWrapped("Click a part in the Parts list or the design's list, or select one on the plan, to see all its stats here.");
                return;
            }
            if (ImGui.BeginChild("inspect-stats", Vector2.Zero))
                PartInspector.Display(_inspectDesign, _factionInfoDB);
            ImGui.EndChild();
        }

        /// <summary>ADA-339: a newly selected part on the plan becomes the inspected part.</summary>
        void FollowPlanSelection()
        {
            string? slot = OnSections ? _hullEditor.SelectedSlotId : _layoutEditor.SelectedSlotId;
            if (slot == _inspectSlotSeen)
                return;
            _inspectSlotSeen = slot;
            string? designId = _workingDesign?.Layout?.Slots.FirstOrDefault(s => s.SlotId == slot)?.ComponentDesignId;
            if (designId != null && _factionInfoDB.ComponentDesigns.TryGetValue(designId, out var picked))
                _inspectDesign = picked;
        }

        /// <summary>The design's list and details, its statistics, the layout rules and the layout check, as tabs.</summary>
        void RightTabs(IReadOnlyList<StatSectionRows> statSections)
        {
            if (!ImGui.BeginTabBar("##designer-right-tabs"))
                return;
            bool design = ImGui.BeginTabItem("Design##tab-design");
            DesignerUiHooks.Item("tab-design");
            if (design)
            {
                DisplayComponents();
                ImGui.NewLine();
                DisplayDetails();
                ImGui.EndTabItem();
            }
            bool stats = ImGui.BeginTabItem("Stats##tab-stats");
            DesignerUiHooks.Item("tab-stats");
            if (stats)
            {
                DisplayStats(statSections);
                ImGui.EndTabItem();
            }
            // The rules lay a ship out; one of hull sections is put together by hand.
            bool rules = !OnSections && ImGui.BeginTabItem("Rules##tab-rules");
            if (!OnSections)
                DesignerUiHooks.Item("tab-rules");
            if (rules)
            {
                if (_workingDesign != null && _layoutEditor.DisplayRules(_workingDesign, ShipDesignLayout.DataFor(_factionInfoDB), _factionInfoDB,
                        _uiState.GameClient?.Session.FactionId ?? 0, (command, onResult) => SubmitCommand(command, onResult)))
                    _dirty = true;
                ImGui.EndTabItem();
            }
            int issues = OnSections ? _hullEditor.Problems.Count + _hullEditor.Warnings.Count : _layoutEditor.CheckCount;
            bool check = ImGui.BeginTabItem((issues > 0 ? $"Check ({issues})" : "Check") + "###tab-check");
            DesignerUiHooks.Item("tab-check");
            if (check)
            {
                if (OnSections)
                    DisplayHullCheck();
                else if (_workingDesign != null && _layoutEditor.DisplayCheck(_workingDesign, ShipDesignLayout.DataFor(_factionInfoDB)))
                    _dirty = true;
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }

        void DisplayHullCheck()
        {
            foreach (string problem in _hullEditor.Problems)
                Kit.Wrapped(problem, Kit.Danger);
            foreach (string warning in _hullEditor.Warnings)
                Kit.Wrapped(warning, Kit.Warning);
            if (_hullEditor.Problems.Count + _hullEditor.Warnings.Count == 0)
                ImGui.TextWrapped("Every part is attached, everything inside fits, and nothing runs into anything else.");
        }

        /// <summary>The view's toolbar, the view, and under it a strip for the selected part.</summary>
        void ViewWithSelected()
        {
            if (_workingDesign == null)
                return;
            var data = ShipDesignLayout.DataFor(_factionInfoDB);
            int way = OnSections ? 1 : 0;
            if (Kit.Segmented("designer-hull", ref way, new[] { "Auto layout", "Hull sections" }))
            {
                SetOnSections(way == 1);
                UpdateShipStats();
            }
            DesignerUiHooks.Item("designer-hull");
            Kit.Tip("Auto layout: the ship is laid out by rules from its parts list.\nHull sections: put it together yourself in 3D. Drag hull sections together, then parts into them and onto their skin.");
            if (_showLivery)
            {
                PreviewWithLivery(data);
                return;
            }
            if (OnSections)
            {
                LoadHull(false);
                if (_hullEditor.Display(ImGui.GetContentRegionAvail()))
                {
                    _workingDesign.Hull = _hullEditor.Spec;
                    HullEdits.ListParts(_hullEditor.Assembly!, SelectedComponents);
                    MarkEdited();
                }
                return;
            }
            if (_layoutEditor.DisplayToolbar(_workingDesign, data, _factionInfoDB, compact: true))
                _dirty = true;
            if (_workingDesign.Layout == null)
                return;
            var avail = ImGui.GetContentRegionAvail();
            // Room for the selected part's name, its three lines of controls and its message.
            float stripHeight = ImGui.GetFrameHeightWithSpacing() * 5 + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2;
            var viewSize = new Vector2(avail.X, Math.Max(80f, avail.Y - stripHeight - ImGui.GetStyle().ItemSpacing.Y));
            if (_layoutEditor.DisplayView(_workingDesign, data, viewSize))
                _dirty = true;
            if (ImGui.BeginChild("designer-selected", new Vector2(avail.X, 0), ImGuiChildFlags.Borders))
            {
                if (_layoutEditor.HasSelection)
                {
                    if (_layoutEditor.DisplaySelected(_workingDesign, data))
                        _dirty = true;
                }
                else
                    ImGui.TextDisabled("Click a part on the plan or in the 3D view to move, turn or pin it.");
            }
            ImGui.EndChild();
        }

        /// <summary>The 3D Preview: the painted ship, and under it the livery editor.</summary>
        void PreviewWithLivery(ModDataStore? data)
        {
            int factionId = _uiState.GameClient?.Session.FactionId ?? 0;
            var avail = ImGui.GetContentRegionAvail();
            float editorHeight = ImGui.GetFrameHeightWithSpacing() * 5 + ImGui.GetStyle().WindowPadding.Y * 2;
            var viewSize = new Vector2(avail.X, Math.Max(80f, avail.Y - editorHeight - ImGui.GetStyle().ItemSpacing.Y));
            _liveryPreview.Display(_workingDesign, data, _liveryPanel.Shown(_workingDesign, _factionInfoDB, factionId), viewSize);
            // No recalculation: paint changes no stat.
            if (ImGui.BeginChild("designer-livery", new Vector2(avail.X, 0), ImGuiChildFlags.Borders)
                && _liveryPanel.Display(_workingDesign, _factionInfoDB, factionId, (command, onResult) => SubmitCommand(command, onResult)))
                _dirty = true;
            ImGui.EndChild();
        }

        // Keeps the window's size over an app minimise and restore, and puts it back after a smaller app window (see DisplayWindow).
        readonly WindowSizeKeeper _sizeKeeper = new();

        /// <summary>Developer-only (layout autotest): size the window as before the fix (constraints from the viewport every frame, even
        /// 0x0 while minimised), to show the shrink.</summary>
        internal static bool AutotestOldSizing;

        /// <summary>Developer-only (layout autotest): the size the window keeps, and its size and position on the last drawn frame.</summary>
        internal WindowSizeKeeper AutotestSizeKeeper => _sizeKeeper;

        /// <summary>The smallest the player may make the designer: 640x400, or the first-use size when the viewport is smaller.</summary>
        internal static Vector2 MinDesignerSize(Vector2 fit) => new(Math.Min(640f, fit.X), Math.Min(400f, fit.Y));

        internal const float SelectorWidth = 256f;
        internal const float DesignerMargin = 8f;
        internal const float DesignerTop = 48f;
        internal static readonly Vector2 PreferredDesignerSize = new(1350, 825);

        /// <summary>
        /// The designer's first-use size: its preferred 1350x825, shrunk to fit the viewport left of the right-hand
        /// selector and below the top bar.
        /// </summary>
        internal static Vector2 FitDesignerSize(Vector2 workSize, float selectorWidth)
        {
            float w = Math.Min(PreferredDesignerSize.X, workSize.X - selectorWidth - 2 * DesignerMargin);
            float h = Math.Min(PreferredDesignerSize.Y, workSize.Y - DesignerTop - DesignerMargin);
            return new Vector2(Math.Max(320f, w), Math.Max(240f, h));
        }

        internal void NewShipButton()
        {
            var name = Utils.StringFromBytes(SelectedDesignName);
            // The server keeps a design that has been built (not a prototype, DesignVersion above 0) and saves an
            // edit to it as a new design; the label previews that with the engine's own rule.
            ShipDesign? stored = null;
            bool savesAsCopy = !_editingNewDesign && _armor != null
                && _factionInfoDB.ShipDesigns.TryGetValue(SelectedExistingDesignID, out stored)
                && ShipDesignEdit.SavesAsCopy(stored, name, SelectedComponents,
                    _armor, _armorThickness, SelectedDesignTanker, SelectedDesignStation, _workingDesign?.Hull, _armorTopBottom);
            bool clicked = Kit.Button(ShipDesignSaveUi.Label(savesAsCopy) + "###save-ship-design", Kit.Tone.Primary, Kit.Glyph.Check,
                enabled: Utils.StringFromBytes(SelectedDesignName).IsNotNullOrEmpty());
            TutorialHighlight.Item("shipdesign-save");
            DesignerUiHooks.Item("save-ship-design");
            if (savesAsCopy && ImGui.IsItemHovered())
                ImGui.SetTooltip(ShipDesignSaveUi.CopyTooltip(stored!.DesignVersion));
            if (clicked)
            {
                if(name.IsNotNullOrEmpty() && _armor != null)
                {
                    // The working design is a local edit buffer; the server resolves the referenced
                    // component/armor ids, recalculates, validates and registers the design.
                    _saveError = null;
                    bool wasObsolete = SelectedDesignObsolete;
                    string? designId = SelectedExistingDesignID.IsNullOrEmpty() ? null : SelectedExistingDesignID;
                    var components = SelectedComponents
                        .Select(c => new ShipComponentCount(c.design.UniqueID, c.count))
                        .ToList();
                    var idsBefore = _factionInfoDB.ShipDesigns.Keys.ToList();
                    // The working layout is refreshed every recalculation, so its pins name the saved component rows.
                    // Held slots (left where they were while others moved) go too, so the saved layout is the one on screen.
                    var pins = (_workingDesign?.Layout?.Slots ?? Array.Empty<Pulsar4X.Ships.Layout.SlotPlacement>())
                        .Where(s => s.Pinned || s.Held || s.SideBySide)
                        .Select(s => new ShipLayoutPin(s.SlotId, s.RectM.Centre.X, s.RectM.Centre.Y, s.RotationDeg, s.TiltDeg, !s.Pinned, s.ZM, s.SideBySide))
                        .ToList();
                    // Job solar-mounts-layout-1219: the solar panels mounted on the sides (always sent: empty puts every panel on the spine).
                    var solarDesigns = (_workingDesign?.Components ?? new List<(ComponentDesign design, int count)>())
                        .Where(c => ShipDesignLayout.CategoryOf(c.design) == Pulsar4X.Ships.Layout.CoreCategory.Solar)
                        .Select(c => c.design.UniqueID)
                        .ToHashSet(StringComparer.Ordinal);
                    var sideMounted = (_workingDesign?.Layout?.Slots ?? Array.Empty<Pulsar4X.Ships.Layout.SlotPlacement>())
                        .Where(s => !s.SpineMounted && solarDesigns.Contains(s.ComponentDesignId))
                        .Select(s => s.SlotId)
                        .ToList();
                    // Job dorsal-ventral-sensors-1219: the sensors and scanners mounted dorsal or ventral (always sent: empty puts
                    // every one back at its usual mount).
                    var spineMounted = (_workingDesign?.Layout?.Slots ?? Array.Empty<Pulsar4X.Ships.Layout.SlotPlacement>())
                        .Where(s => s.OnSpine && !solarDesigns.Contains(s.ComponentDesignId))
                        .Select(s => new ShipSpineMount(s.SlotId, s.Spine == Pulsar4X.Ships.Layout.SpineMount.Ventral))
                        .ToList();
                    string layoutStyleId = ShipDesignLayout.StyleFor(_workingDesign).Id;
                    // Always sent: rules with nothing set clear the design's overrides.
                    var layoutRules = _workingDesign?.LayoutStyleOverrides is { } overrides
                        ? Pulsar4X.Ships.Layout.LayoutStyleRules.ToRules(overrides)
                        : new ShipLayoutRules();

                    SubmitCommand(new SaveShipDesignCommand(
                        _uiState.GameClient!.Session.FactionId,
                        designId,
                        name,
                        components,
                        _armor.UniqueID,
                        _armorThickness,
                        SelectedDesignObsolete,
                        SelectedDesignTanker,
                        layoutStyleId,
                        pins,
                        layoutRules,
                        _workingDesign?.SupportMaterialId,
                        sideMounted,
                        spineMounted,
                        // Always sent: one with nothing chosen clears the class's own livery.
                        _workingDesign?.Livery ?? new ShipLiverySpec(),
                        SelectedDesignStation,
                        // Always sent: an empty one takes the design off its hull sections.
                        _workingDesign?.Hull ?? HullEdits.Empty,
                        ArmorTopBottom: _armorTopBottom),
                        result =>
                        {
                            if (!result.Accepted)
                            {
                                _saveError = result.RejectionReason ?? "The server rejected the design.";
                                return;
                            }

                            _editingNewDesign = false;
                            _dirty = false;
                            // A new design, or the copy of a design that has been built, gets its id
                            // server-side. Pick it up by id: the server may have renamed a copy.
                            string? savedId = ShipDesignSaveUi.SelectAfterSave(designId, idsBefore, _factionInfoDB.ShipDesigns.Keys);
                            if (wasObsolete && _hideObsoleteDesigns)
                                SelectedExistingDesignID = String.Empty;
                            else if (savedId != designId && savedId != null)
                                Select(_factionInfoDB.ShipDesigns[savedId]);

                            RefreshExistingClasses();
                        });
                }
            }
        }

        internal void DisplayExistingDesigns()
        {
            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            // Leave room for "Create New Design" and "Copy Design" plus the gap between them.
            float buttonsHeight = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y;
            float childHeight = Math.Max(1f, windowContentSize.Y - buttonsHeight);
            if(ImGui.BeginChild("ComponentDesignSelection", new Vector2(Styles.LeftColumnWidth, childHeight), ImGuiChildFlags.Borders, ImGuiWindowFlags.ChildWindow))
            {
                DisplayHelpers.Header("Existing Designs", "Select an existing ship design to edit it.\n" +
                                                          "Right-click a design to mark it obsolete or current. An obsolete design\n" +
                                                          "is not offered for new production; ships already built keep working.");
                if (ObsoleteDesignUi.AnyObsolete(_factionInfoDB.ShipDesigns.Values, d => d.IsObsolete)
                    && ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-ships", ref _hideObsoleteDesigns))
                    RefreshExistingClasses();
                ImGui.Columns(2, "##existing-designs", true);
                ImGui.SetColumnWidth(0, Styles.LeftColumnWidth - 24);
                ImGui.SetColumnWidth(1, 24);
                for (int index = 0; index < _existingShipDesignNames.Count; index++)
                {
                    string? designID = _existingShipDesignIDs[index];
                    string designName = _existingShipDesignNames[index];
                    bool isSelected = designID.Equals(SelectedExistingDesignID);
                    // Read live: a flag change does not change the list count, so the cached names would not refresh.
                    bool obsolete = _factionInfoDB.ShipDesigns[designID].IsObsolete;
                    string label = ObsoleteDesignUi.Label(isSelected ? ShipDesignUi.DirtyName(designName, _dirty) : designName, obsolete);
                    if (obsolete)
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    if (ImGui.Selectable(label + "###existing-design-" + designID, isSelected) && !isSelected)
                    {
                        string id = designID;
                        RequestIfClean(() => Select(_factionInfoDB.ShipDesigns[id]));
                    }
                    if (obsolete)
                        ImGui.PopStyleColor();

                    if (ImGui.BeginPopupContextItem())
                    {
                        if (ImGui.MenuItem("Delete###delete-" + designID))
                        {
                            SubmitCommand(new DeleteShipDesignCommand(_uiState.GameClient!.Session.FactionId, designID),
                                _ =>
                                {
                                    SelectedExistingDesignID = String.Empty;
                                    RefreshExistingClasses();
                                });
                        }
                        if (ImGui.MenuItem(ObsoleteDesignUi.ToggleLabel(obsolete) + "###obsolete-" + designID))
                        {
                            string id = designID;
                            bool nowObsolete = !obsolete;
                            SubmitCommand(ObsoleteDesignUi.ToggleShip(_uiState.GameClient!.Session.FactionId, id, obsolete),
                                result =>
                                {
                                    if (!result.Accepted)
                                        return;
                                    if (id.Equals(SelectedExistingDesignID))
                                    {
                                        // A hidden design leaves the editor; a shown one keeps the editor's checkbox in step so a save does not undo the toggle.
                                        if (nowObsolete && _hideObsoleteDesigns)
                                            SelectedExistingDesignID = String.Empty;
                                        else
                                            SelectedDesignObsolete = nowObsolete;
                                    }
                                    RefreshExistingClasses();
                                });
                        }

                        ImGui.EndPopup();
                    }
                    ImGui.NextColumn();
                    string versionText = "P";
                    if(_factionInfoDB.ShipDesigns[designID].DesignVersion > 0)
                        versionText = _factionInfoDB.ShipDesigns[designID].DesignVersion.ToString();
                    ImGui.Text(versionText);
                    ImGui.NextColumn();
                }
                ImGui.Columns(1);
            }
            ImGui.EndChild();

            if(ImGui.Button("Create New Design", new Vector2(204f, 0f)))
                RequestIfClean(CreateNewDesign);
            DesignerUiHooks.Item("create-new");

            CopyButton(new Vector2(204f, 0f));
        }

        void CopyButton(Vector2 size)
        {
            // Copy the selected design (as currently shown in the editor) into an unsaved draft.
            // Clearing SelectedExistingDesignID makes Save take the no-id create path, so the
            // original design is never overwritten.
            bool canCopy = !_editingNewDesign && !SelectedExistingDesignID.IsNullOrEmpty() && _armor != null;
            if(!canCopy) ImGui.BeginDisabled();
            if(ImGui.Button("Copy Design", size) && canCopy)
                CopySelectedDesign();
            if(!canCopy) ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(canCopy
                    ? "Start a new, unsaved design from this one. Saving creates a separate design."
                    : "Select an existing design to copy it.");
        }

        void CreateNewDesign()
        {
            string originalName = NameFactory.GetShipName(GameLifecycle.Instance!.Game!), name = originalName;
            int counter = 1;
            while(_factionInfoDB.ShipDesigns.Values.Any(d => d.Name.Equals(name)))
            {
                name = originalName + " " + counter.ToString();
                counter++;
            }
            SelectedDesignName = Utils.BytesFromString(name, ShipDesignUi.NameBufferSize);
            SelectedComponents = new List<(ComponentDesign design, int count)>();
            RefreshArmor();
            DesignChanged = true;
            _dirty = false;
            _pendingDiscard = null;

            if(_armor == null)
                throw new NullReferenceException();

            // A new design stays a local working copy until it's saved — the server assigns
            // its real id then, so nothing is selected in the existing list yet.
            _workingDesign = new ShipDesign(_factionInfoDB, name, SelectedComponents, (_armor, _armorThickness), armorTopBottom: _armorTopBottom)
            {
                IsValid = false,
                Hull = _newOnSections ? HullEdits.Empty : null,
            };
            OpenHull();
            _supportIndex = Math.Max(0, _armorSelection.IndexOf(ShipSupports.MaterialOf(_workingDesign, _factionInfoDB.Data)!));
            SelectedDesignObsolete = false;
            SelectedDesignTanker = false;
            _showLivery &= !SelectedDesignStation;
            SelectedDesignStation = false;
            SelectedExistingDesignID = String.Empty;
            _editingNewDesign = true;
            // The generated name stands until the parts give the naming rule something to name.
            _autoName.StartNew();
            ShowNoDesigns = false;
            _saveError = null;
        }

        void CopySelectedDesign()
        {
            string sourceName = Utils.StringFromBytes(SelectedDesignName);
            if(sourceName.IsNullOrEmpty())
                sourceName = _workingDesign?.Name ?? "Design";
            string baseName = sourceName + " copy", name = baseName;
            int counter = 2;
            while(_factionInfoDB.ShipDesigns.Values.Any(d => d.Name.Equals(name)))
            {
                name = baseName + " " + counter.ToString();
                counter++;
            }

            // Fresh lists so edits to the draft never touch the source design.
            SelectedComponents = new List<(ComponentDesign design, int count)>(SelectedComponents);
            var source = _workingDesign;
            _workingDesign = new ShipDesign(_factionInfoDB, name, SelectedComponents, (_armor!, _armorThickness), station: SelectedDesignStation, armorTopBottom: _armorTopBottom)
            {
                Tanker = SelectedDesignTanker,
                IsValid = false,
                // Same component rows, so the same slot ids: the copy keeps the layout, its pins, style and rules.
                Layout = source?.Layout,
                LayoutStyleId = source?.LayoutStyleId,
                LayoutStyleOverrides = source?.LayoutStyleOverrides,
                HullDiameterM = source?.HullDiameterM,
                SupportMaterialId = source?.SupportMaterialId,
                Livery = source?.Livery,
                Hull = source?.Hull,
            };
            SelectedDesignName = Utils.BytesFromString(name, Math.Max(ShipDesignUi.NameBufferSize, name.Length * 2));
            _autoName.KeepName();
            SelectedDesignObsolete = false;
            SelectedExistingDesignID = String.Empty;
            _editingNewDesign = true;
            ShowNoDesigns = false;
            _saveError = null;
            DesignChanged = true;
            // A copy is an unsaved draft; leaving it would throw the work away.
            _dirty = true;
            UpdateShipStats();
        }

        internal void DisplayComponents()
        {
            DisplayHelpers.Header("Current Design", "Drag a part by its name to change the order; the line shows where it goes.");

            if(SelectedComponents.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                ImGui.Text("Add components from the available components list");
                ImGui.PopStyleColor();
            }
            else
            {
                DisplayComponentsTable();
            }

            ImGui.NewLine();
            DisplayHelpers.Header("Armor");
            if(ImGui.BeginTable("CurrentShipDesignTable", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Attribute", ImGuiTableColumnFlags.None, 0.6f);
                ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableHeadersRow();

                ImGui.TableNextColumn();
                ImGui.Text("Type");
                ImGui.TableNextColumn();

                if(_armorNames == null)
                    throw new NullReferenceException();

                if (ImGui.Combo("##Armor Selection", ref _armorIndex, _armorNames, _armorNames.Length))
                {
                    _armor = _armorSelection[_armorIndex];
                    MarkEdited();
                }

                ImGui.TableNextColumn();
                ImGui.Text("Density");
                ImGui.TableNextColumn();
                // The armour's PartMat density: what its mass is charged at and what the 3D model uses (one source of truth).
                ImGui.Text($"{ShipDesign.ArmorDensity(_armorSelection[_armorIndex], _factionInfoDB.Data.CargoGoods, ShipDesignLayout.DataFor(_factionInfoDB)):0} kg/m³");

                ImGui.TableNextColumn();
                ImGui.Text("Side thickness");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The armour belt: every side panel, the bow and stern, and the closed bay doors in them. mm.");
                ImGui.TableNextColumn();
                ArmorThicknessButtons("armor", ref _armorThickness);

                ImGui.TableNextColumn();
                ImGui.Text("Top/bottom thickness");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The panels that face more up or down than sideways, of the same armour. mm.");
                ImGui.TableNextColumn();
                ArmorThicknessButtons("armor-top-bottom", ref _armorTopBottom);
                if (!(_armorThickness > 0) && !(_armorTopBottom > 0))
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("bare truss");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("No armour, so no hull: the parts stand open on a truss, and the livery goes on the fuel tanks and cargo bays.\nNothing stops a hit before it reaches them.");
                }

                ImGui.TableNextColumn();
                ImGui.Text("Mass");
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Mass(_armorMass));

                // The structural supports between the parts: their material (any armour material) and mass.
                ImGui.TableNextColumn();
                ImGui.Text("Supports");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Struts between the parts, sized to hold them at 3 g. Made of an armour material; they take damage like armour.");
                ImGui.TableNextColumn();
                if (ImGui.Combo("##Support Selection", ref _supportIndex, _armorNames, _armorNames.Length) && _workingDesign != null)
                {
                    _workingDesign.SupportMaterialId = _armorSelection[_supportIndex].UniqueID;
                    MarkEdited();
                }

                ImGui.TableNextColumn();
                ImGui.Text("Support mass");
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Mass(_supportMass));

                ImGui.SameLine();
                ImGui.EndTable();
            }
        }

        /// <summary>A thickness of the armour, mm, with its + and - buttons.</summary>
        void ArmorThicknessButtons(string id, ref float thickness)
        {
            ImGui.Text(thickness.ToString());

            ImGui.SameLine();
            var armorDelta = DesignerModifierStep.Amount(1, ImGui.GetIO().KeyShift, ImGui.GetIO().KeyCtrl);
            if (ImGui.SmallButton("+##" + id)) //todo: imagebutton
            {
                thickness += armorDelta;
                MarkEdited();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(DesignerModifierStep.Tooltip);
            ImGui.SameLine();
            if (ImGui.SmallButton("-##" + id) && thickness > 0) //todo: imagebutton
            {
                thickness = Math.Max(0, thickness - armorDelta);
                MarkEdited();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(DesignerModifierStep.Tooltip);
        }

        internal void DisplayComponentsTable()
        {
            // Not the id it had with the buttons last: ImGui keeps a player's column widths by id and column number.
            if(ImGui.BeginTable("CurrentShipDesignParts", 6, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable))
            {
                var style = ImGui.GetStyle();
                float button = ImGui.CalcTextSize("+").X + style.FramePadding.X * 2f;
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.30f);
                // Wide enough for a three-digit count and its + and - buttons, so they are never cut off (phase 0 review). ImGui adds the cell padding itself.
                ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed,
                    ImGui.CalcTextSize("999").X + 2 * button + 2 * style.ItemSpacing.X);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, button);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Crew", ImGuiTableColumnFlags.None, 0.10f);
                ImGui.TableHeadersRow();

                int selectedItem = -1;
                var io = ImGui.GetIO();
                // Designer overhaul point 2: the list and the plan are linked. The row of the part selected on the plan shows
                // selected; clicking a row selects its first part on the plan; hovering a row outlines its parts there.
                _layoutEditor.ListHover.Clear();
                var listHover = OnSections ? _hullEditor.ListHover : _layoutEditor.ListHover;
                string? selectedSlot = OnSections ? _hullEditor.SelectedSlotId : _layoutEditor.SelectedSlotId;
                int selectedRow = -1;
                for (int row = 0; row < SelectedComponents.Count && selectedSlot != null && selectedRow < 0; row++)
                    for (int n = 0; n < SelectedComponents[row].count; n++)
                        if (ShipFactory.SlotIdFor(SelectedComponents, row, n) == selectedSlot)
                            selectedRow = row;
                int delta = DesignerModifierStep.Amount(1, io.KeyShift, io.KeyCtrl);
                for (int i = 0; i < SelectedComponents.Count; i++)
                {
                    var design = SelectedComponents[i].design;
                    int number = SelectedComponents[i].count;

                    ImGui.TableNextColumn();
                    bool prototype = DesignerWidgetHelper.IsPrototype(_factionInfoDB.Data, design);
                    // A selectable (not plain text) so the name has an id to drag from and drop onto.
                    if (prototype)
                        ImGui.PushStyleColor(ImGuiCol.Text, PrototypeDesignUi.Colour);
                    if (ImGui.Selectable(PrototypeDesignUi.Label(design.Name, prototype) + "##componentRow" + i, i == selectedRow))
                    {
                        _inspectDesign = design;
                        if (number > 0 && OnSections)
                            _hullEditor.SelectSlot(ShipFactory.SlotIdFor(SelectedComponents, i, 0));
                        else if (number > 0)
                            _layoutEditor.SelectedSlotId = ShipFactory.SlotIdFor(SelectedComponents, i, 0);
                    }
                    DesignerUiHooks.Item("row-name:" + i);
                    if (prototype)
                        ImGui.PopStyleColor();

                    bool hovered = ImGui.IsItemHovered();
                    if (hovered)
                        for (int n = 0; n < number; n++)
                            listHover.Add(ShipFactory.SlotIdFor(SelectedComponents, i, n));
                    if (hovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    {
                        selectedItem = i;
                        if (prototype)
                            DisplayHelpers.DescriptiveTooltip(design.Name, design.TemplateName, design.Description, () =>
                            {
                                ImGui.PushStyleColor(ImGuiCol.Text, PrototypeDesignUi.Colour);
                                ImGui.TextWrapped(PrototypeDesignUi.Tooltip);
                                ImGui.PopStyleColor();
                            });
                        else
                            DisplayHelpers.DescriptiveTooltip(design.Name, design.TemplateName, design.Description);
                    }

                    if (ImGui.BeginDragDropSource())
                    {
                        _dragComponentRow = i;
                        ImGui.SetDragDropPayload(ComponentRowPayload, IntPtr.Zero, 0);
                        ImGui.Text(design.Name);
                        ImGui.EndDragDropSource();
                    }
                    // A line in the gap shows where the row lands, instead of a box around this row.
                    int dropTo = ReorderDrop.Target(ComponentRowPayload, _dragComponentRow, i);
                    if (dropTo >= 0)
                    {
                        if (ShipDesignUi.MoveItem(SelectedComponents, _dragComponentRow, dropTo))
                        {
                            _listReordered = true;
                            MarkEdited();
                        }
                        _dragComponentRow = -1;
                    }

                    ImGui.TableNextColumn();
                    ImGui.Text(number.ToString(Styles.IntFormat));

                    ImGui.SameLine();
                    if (ImGui.SmallButton("+##" + i)) //todo: imagebutton
                    {
                        SelectedComponents[i] = (design, number + delta);
                        MarkEdited();
                    }
                    DesignerUiHooks.Item("row-plus:" + i);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(DesignerModifierStep.Tooltip);
                    ImGui.SameLine();
                    if (ImGui.SmallButton("-##" + i) && number > 0) //todo: imagebutton
                    {
                        // ADA-340: down to 0 takes the row out, as x does, rather than leaving a ghost row of 0.
                        ShipDesignUi.LowerCount(SelectedComponents, i, delta);
                        MarkEdited();
                    }
                    DesignerUiHooks.Item("row-minus:" + i);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(DesignerModifierStep.Tooltip);

                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("x##" + i)) //todo: imagebutton
                    {
                        SelectedComponents.RemoveAt(i);
                        MarkEdited();
                    }
                    DesignerUiHooks.Item("row-remove:" + i);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Takes all of them out");

                    ImGui.TableNextColumn();
                    ImGui.Text(Stringify.Mass(design.MassPerUnit * (long)number));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(Stringify.Mass(design.MassPerUnit) + " each");
                    ImGui.TableNextColumn();
                    ImGui.Text(Stringify.Volume(design.VolumePerUnit * number));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(Stringify.Volume(design.VolumePerUnit) + " each");
                    ImGui.TableNextColumn();
                    ImGui.Text((design.CrewReq * number).ToString(Styles.IntFormat));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(design.CrewReq.ToString(Styles.IntFormat) + " each");
                }

                ImGui.EndTable();
            }
        }

        /// <summary>The parts on offer. <paramref name="slim"/> leaves out the Type column, for a narrow list.</summary>
        internal void DisplayComponentSelection(bool slim = false)
        {
            if(_sortedComponentNames == null)
                throw new NullReferenceException();

            DisplayHelpers.Header("Available Components", SelectedDesignStation
                ? "Parts for a station: orbital facilities and sector workshops first. Engines and jump drives are left out, as a station does not move."
                : "");

            var availableSize = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(availableSize.X);
            if(ImGui.Combo("###component-filter", ref _componentFilterIndex, _sortedComponentNames, _sortedComponentNames.Length))
            {
                if(_componentFilterIndex == 0)
                {
                    AvailableShipComponents = new List<ComponentDesign>(AllShipComponents);
                }
                else
                {
                    AvailableShipComponents = AllShipComponents.Where(t => t.ComponentType.Equals(_sortedComponentNames[_componentFilterIndex])).ToList();
                }
                ImGui.EndCombo();
            }

            ImGui.SetNextItemWidth(availableSize.X);
            ImGui.InputTextWithHint("###component-search", "Search name...", ref _componentSearch, (uint)ShipDesignUi.NameBufferSize);
            DesignerUiHooks.Item("component-search");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Filter by name, case-insensitive.");
            if (ObsoleteDesignUi.AnyObsolete(AvailableShipComponents, d => d.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-parts", ref _hideObsoleteComponents);

            if(ImGui.BeginTable("DesignStatsTables", slim ? 2 : 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.5f);
                if (!slim)
                    ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableHeadersRow();

                // With hull sections those come first: nothing goes on without them.
                foreach (int i in Enumerable.Range(0, AvailableShipComponents.Count).OrderBy(n => OnSections && HullParts.IsSection(AvailableShipComponents[n]) ? 0 : 1).ToList())
                {
                    if (!Offers(AvailableShipComponents[i]))
                        continue;

                    var design = AvailableShipComponents[i];
                    if (!ShipDesignUi.NameMatches(design.Name, _componentSearch))
                        continue;
                    // Checked per frame: the flag can change without the component count changing.
                    if (_hideObsoleteComponents && design.IsObsolete)
                        continue;
                    bool prototype = DesignerWidgetHelper.IsPrototype(_factionInfoDB.Data, design);
                    string name = ObsoleteDesignUi.Label(PrototypeDesignUi.Label(design.Name, prototype), design.IsObsolete);

                    ImGui.TableNextColumn();
                    // A prototype keeps its colour when also obsolete: not being buildable matters more.
                    if (prototype)
                        ImGui.TextColored(PrototypeDesignUi.Colour, name);
                    else if (design.IsObsolete)
                        ImGui.TextColored(Styles.DescriptiveColor, name);
                    else
                        ImGui.Text(name);
                    DesignerUiHooks.Item("part:" + design.Name);
                    if (ImGui.IsItemClicked())
                        _inspectDesign = design;
                    // Onto the assembly view. A text has no id of its own, so it is given one for the drag.
                    if (OnSections && !_showLivery && ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullID))
                    {
                        HullAssemblyEditor.DraggedPart = design;
                        ImGui.SetDragDropPayload(HullAssemblyEditor.PartPayload, IntPtr.Zero, 0);
                        ImGui.Text(design.Name);
                        ImGui.EndDragDropSource();
                    }
                    else if(ImGui.IsItemHovered())
                    {
                        void TooltipExtension()
                        {
                            if (prototype)
                            {
                                ImGui.PushStyleColor(ImGuiCol.Text, PrototypeDesignUi.Colour);
                                ImGui.TextWrapped(PrototypeDesignUi.Tooltip);
                                ImGui.PopStyleColor();
                            }
                            ImGui.Text("Mass: " + Stringify.Mass(AvailableShipComponents[i].MassPerUnit));
                            ImGui.Text("Volume: " + Stringify.Volume(AvailableShipComponents[i].VolumePerUnit));
                            ImGui.Text("Crew Required: " + AvailableShipComponents[i].CrewReq);
                            int bunksPerCopy = ShipCrew.BerthsPer(AvailableShipComponents[i]);
                            int slotsPerCopy = ShipCrew.SlotsPer(AvailableShipComponents[i]);
                            if (bunksPerCopy > 0)
                                ImGui.Text("Bunks: " + bunksPerCopy);
                            if (slotsPerCopy > 0)
                                ImGui.Text("Officer slots: " + slotsPerCopy);
                            if (ShipCrew.IsBridge(AvailableShipComponents[i]))
                                ImGui.Text("Bridge");
                            ImGui.TextDisabled(OnSections ? "Drag it onto the ship. Click to see all its stats in the Inspect tab." : "Click to see all its stats in the Inspect tab.");
                        }

                        DisplayHelpers.DescriptiveTooltip(AvailableShipComponents[i].Name, AvailableShipComponents[i].TemplateName, AvailableShipComponents[i].Description, TooltipExtension);
                    }
                    if (!slim)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text(design.ComponentType);
                    }
                    ImGui.TableNextColumn();
                    ImGui.InvisibleButton($"{i}", new Vector2(4, 8));
                    ImGui.SameLine();
                    if(ImGui.SmallButton("+ Add###add-component-" + i))
                    {
                        // Ship designer 1224: the layout style suggests its place in the list; the player may move it anywhere after.
                        if (_workingDesign != null && !OnSections && ReferenceEquals(_workingDesign.Components, SelectedComponents))
                            ShipDesignLayout.AddRowByStyle(_workingDesign, AvailableShipComponents[i], 1, ShipDesignLayout.DataFor(_factionInfoDB));
                        else
                            ShipDesignUi.AddRow(SelectedComponents, AvailableShipComponents[i]);
                        MarkEdited();
                    }
                    DesignerUiHooks.Item("add:" + design.Name);
                }

                ImGui.EndTable();
            }
        }

        /// <summary>The statistics, one table of sections at the top of the right column.</summary>
        internal void DisplayStats(IReadOnlyList<StatSectionRows> sections)
        {
            DisplayHelpers.Header("Statistics", "The attributes of the ship are calculated based on the components you have added to the design.");
            DisplayStatsTable("DesignStatsTables", sections, 0, sections.Count);
            ImGui.NewLine();
        }

        void DisplayStatsTable(string id, IReadOnlyList<StatSectionRows> sections, int from, int to)
        {
            if (from >= to)
                return;
            if (!ImGui.BeginTable(id, 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableSetupColumn("Attribute", ImGuiTableColumnFlags.WidthStretch, 0.55f);
            ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.45f);
            for (int i = from; i < to; i++)
            {
                // Each draws the number of rows StatSections counts for it.
                switch (sections[i].Section)
                {
                    case StatSection.Mass: DisplayMassStats(); break;
                    case StatSection.Crew: DisplayCrewStats(); break;
                    case StatSection.Propulsion: DisplayPropulsionStats(); break;
                    case StatSection.Warp: DisplayWarpStats(); break;
                    case StatSection.Jump: DisplayJumpStats(); break;
                    case StatSection.Power: DisplayPowerStats(); break;
                    case StatSection.Cargo: DisplayCargoStats(); break;
                    case StatSection.Station: DisplayStationStats(); break;
                }
            }
            ImGui.EndTable();
        }

        void DisplayMassStats()
        {
            StatSectionHeader("Mass");

            ImGui.TableNextColumn();
            ImGui.Text("Mass");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Mass(_massDry));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Dry. Wet: " + Stringify.Mass(_massWet) + "\nVolume: " + Stringify.Volume(_volume));
        }

        void DisplayStationStats()
        {
            StatSectionHeader("Station");
            void Row(string label, string value, string tip)
            {
                ImGui.TableNextColumn();
                ImGui.Text(label);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(tip);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(value);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(tip);
            }
            var fitted = SelectedComponents.Where(c => c.count > 0).ToList();
            var slips = fitted.Where(c => Stations.SlipKg(c.design) > 0).ToList();
            var zeroGLines = fitted.Where(c => Stations.IsZeroGFacility(c.design)).ToList();
            int zeroG = zeroGLines.Sum(c => c.count);
            int bays = fitted.Where(c => c.design.HasAttribute<CargoTransferAtb>()).Sum(c => c.count);
            Row("Structure", Stringify.Mass(_structureMass), "Trusses, joints and the docking spine, in the mass above: "
                + Stringify.Mass(Stations.BaseStructure_kg) + $" and {Stations.StructureShare:P0} of the mass of the parts.");
            Row("Industry load", Stringify.Power(_industryPower), "What its facilities draw with every line at work, in the draw under Power. An idle line draws a fifth.");
            Row("Drydock slip", slips.Count == 0 ? "none" : Stringify.Mass(slips.Max(c => Stations.SlipKg(c.design))) + (slips.Sum(c => c.count) > 1 ? $" x{slips.Sum(c => c.count)}" : ""),
                "The heaviest hull it can build. Finished hulls go straight into its orbit: no launch pad and no launch fuel.");
            Row("Zero-G lines", zeroG == 0 ? "none" : zeroG.ToString(Styles.IntFormat), "Lines for work that needs free fall, or gains from it. A sector's workshop keeps its sector's speed and does ordinary work too."
                + string.Concat(zeroGLines.Select(c => $"\n{c.count} x {c.design.Name}")));
            Row("Transfer bays", bays == 0 ? "none" : bays.ToString(Styles.IntFormat), "Shuttlebays that trade cargo with the colony below and with ships. With none, the other side does the handling.");
        }

        void DisplayCrewStats()
        {
            StatSectionHeader("Crew");

            ImGui.TableNextColumn();
            bool bunkShort = !_designAutomated && _crewBerths < _designCrew;
            StatRowText("Crew / Bunks", bunkShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Part crew when the design has a bridge; 0 when it is automated (no bridge).\nBunks come from crew quarters only. Bridge cabins are officer slots, not bunks.");
            ImGui.TableNextColumn();
            if (_designAutomated)
            {
                ImGui.TextUnformatted("0  " + CrewRules.AutomatedLabel);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("No bridge: this design is automated. It needs no crew, bunks or officer slots, and a finished ship takes no orders of its own.");
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Text, bunkShort ? CrewBars.ShortColour : Styles.GoodColor);
                ImGui.TextUnformatted(_designCrew.ToString(Styles.IntFormat) + " / " + _crewBerths.ToString(Styles.IntFormat));
                ImGui.PopStyleColor();
                if (ImGui.IsItemHovered() && _berthRows.Count + _slotRows.Count > 0)
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(string.Join("\n", SelectedComponents.Where(c => c.count > 0 && c.design != null && c.design.CrewReq != 0)
                        .Select(c => $"{c.design.Name}: {c.design.CrewReq} crew x {c.count} = {c.design.CrewReq * c.count}")
                        .Concat(_berthRows)));
                    ImGui.EndTooltip();
                }
                ImGui.SameLine();
                PowerBars.InlineBar(CrewBars.Fill(_crewBerths, _designCrew), bunkShort ? CrewBars.ShortColour : PowerRing.FullColour, 48f);
            }

            ImGui.TableNextColumn();
            bool noSlot = !_designAutomated && _officerSlots < 1;
            StatRowText("Officer slots", noSlot);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Officer slots on the bridge, including the captain's. A bridge with no slot cannot take a captain.");
            ImGui.TableNextColumn();
            ImGui.PushStyleColor(ImGuiCol.Text, noSlot ? CrewBars.ShortColour : Styles.GoodColor);
            ImGui.TextUnformatted(_officerSlots.ToString(Styles.IntFormat));
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered() && _slotRows.Count > 0)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(string.Join("\n", _slotRows));
                ImGui.EndTooltip();
            }
        }

        void DisplayPropulsionStats()
        {
            StatSectionHeader("Propulsion");

            string ttmTip = "Acceleration in metres per second squared (m/s²).\nTotal thrust: " + Stringify.Thrust(_tn);
            ImGui.TableNextColumn();
            ImGui.Text("Thrust to Mass Ratio");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(ttmTip);
            ImGui.TableNextColumn();
            ImGui.Text(ThrustToMassFormat.Format(_ttwr) + " m/s²");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(ttmTip);

            ImGui.TableNextColumn();
            ImGui.Text("Delta V");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Velocity(_dv));

            if (ShipDesignUi.ShowFuel(_hasFuelStorage))
            {
                ImGui.TableNextColumn();
                ImGui.Text("Fuel (" + (_fuelType?.Name ?? "Unknown") + ")");
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Mass(_fuelStoreMass));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(Stringify.Volume(_fuelStoreVolume) + " of tankage");
            }
        }

        void DisplayWarpStats()
        {
            StatSectionHeader("Warp");
            RefreshWarpPowerIfSolarChanged();

            string speedTip = "Drive speed with empty holds and tanks.\nFalling toward a star it is capped by the drive's bleed.\nClimbing away from a star it is limited by plant output and the loaded mass.\nWarp power " + _wpow.ToString("N0") + ".";
            ImGui.TableNextColumn();
            ImGui.Text("Max warp speed (empty)");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(speedTip);
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Velocity(_wspd));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(speedTip);

            string bubbleTip = "Power while the bubble is held.\nCreation: " + Stringify.Power(_wcc) + "\nCollapse: " + Stringify.Power(_wec);
            bool warpShort = _warpLedger is { } wl && wl.sustainKW + wl.lifeSupportKW > wl.plantKW + wl.solarKW;
            ImGui.TableNextColumn();
            StatRowText("Bubble Sustain", warpShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(bubbleTip);
            ImGui.TableNextColumn();
            StatRowText(Stringify.Power(_wsc), warpShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(bubbleTip);
        }

        void DisplayJumpStats()
        {
            StatSectionHeader("Jump");

            foreach (var row in _jumpRows)
            {
                ImGui.TableNextColumn();
                StatRowText(row.Label, row.Short);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Tooltip);
                ImGui.TableNextColumn();
                StatRowText(row.Value, row.Short);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Tooltip);
            }
        }

        /// <summary>Item 73: a Stats row. A row with a problem has its label and value in the warning colour.</summary>
        static void StatRowText(string text, bool problem)
        {
            if (problem)
                ImGui.PushStyleColor(ImGuiCol.Text, Kit.Warning);
            ImGui.Text(text);
            if (problem)
                ImGui.PopStyleColor();
        }

        void DisplayPowerStats()
        {
            StatSectionHeader("Power");

            RefreshWarpPowerIfSolarChanged();
            var power = ShipDesignUi.SummarisePower(_egen, _solarArea, _solar.Output, _lifeSupportPower, _auxPower);
            double solarKW = double.IsFinite(_solar.Output) ? Math.Max(0, _solar.Output) : 0;
            double supply = _egen + solarKW;
            bool crewShort = _lifeSupportCrewPeople > 0 && _lifeSupportCrewPower > supply && !power.SolarUnknown;
            bool fullShort = _lifeSupportFullPeople > 0 && _lifeSupportFullPower + _auxPower > supply && !power.SolarUnknown;

            string outputTip = "Generators: " + Stringify.Power(_egen);
            if (double.IsNaN(_solarArea))
                outputTip += "\nSolar: invalid collector data or area overflow.";
            else if (_solarArea > 0)
            {
                outputTip += "\nSolar collectors: " + Stringify.Quantity(_solarArea) + " m²";
                outputTip += double.IsFinite(_solar.Output)
                    ? "\n" + _solar.Label + ": " + Stringify.Power(_solar.Output) + "\n" + _solar.Tooltip("What the fitted collectors absorb")
                    : "\nSolar output depends on local illumination and spectrum (no star to measure against).";
            }
            ImGui.TableNextColumn();
            ImGui.Text("Output");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(outputTip);
            ImGui.TableNextColumn();
            ImGui.Text(power.SolarUnknown ? Stringify.Power(power.Output) + " + solar" : Stringify.Power(power.Output));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(outputTip);

            string crewTip = "Life support for the crew the design needs: " + Stringify.Power(_lifeSupportCrewPower)
                + "\n  " + _lifeSupportCrewPeople.ToString(Styles.IntFormat) + " people (the crew the parts require, plus the captain when a slot exists),"
                + "\n  " + Stringify.Power(_lifeSupportPerCrew) + " per person × "
                + _lifeSupportFactor.ToString(Styles.DecimalFormat) + " life-support factor."
                + "\nSupply: plant " + Stringify.Power(_egen) + " plus solar " + Stringify.Power(solarKW) + " at 1 AU.";
            if (crewShort)
                crewTip += "\nShort by " + Stringify.Power(_lifeSupportCrewPower - supply) + ".";
            ImGui.TableNextColumn();
            StatRowText("Life support (crew)", crewShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(crewTip);
            ImGui.TableNextColumn();
            StatRowText(Stringify.Power(_lifeSupportCrewPower) + " (" + _lifeSupportCrewPeople.ToString(Styles.IntFormat) + " people)", crewShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(crewTip);

            string fullTip = "Life support at full load: " + Stringify.Power(_lifeSupportFullPower)
                + "\n  " + _lifeSupportCrewPeople.ToString(Styles.IntFormat) + " crew (needed crew, plus the captain)"
                + "\n  " + (_lifeSupportFullPeople - _lifeSupportCrewPeople).ToString(Styles.IntFormat) + " passengers (every passenger berth full)"
                + "\n  " + Stringify.Power(_lifeSupportPerCrew * _lifeSupportFactor) + " per person."
                + "\nComponent loads: " + Stringify.Power(_auxPower);
            foreach (var line in _auxPowerLines)
                fullTip += "\n  " + line;
            fullTip += "\nSupply: plant " + Stringify.Power(_egen) + " plus solar " + Stringify.Power(solarKW) + " at 1 AU."
                + "\nThe warp check uses this full load.";
            if (fullShort)
                fullTip += "\nShort by " + Stringify.Power(_lifeSupportFullPower + _auxPower - supply) + " with the component loads.";
            ImGui.TableNextColumn();
            StatRowText("Life support (full)", fullShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(fullTip);
            ImGui.TableNextColumn();
            StatRowText(Stringify.Power(_lifeSupportFullPower) + " (" + _lifeSupportFullPeople.ToString(Styles.IntFormat) + " people)", fullShort);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(fullTip);

            ImGui.TableNextColumn();
            ImGui.Text("Storage");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Energy(_estor));
        }

        void DisplayCargoStats()
        {
            StatSectionHeader("Cargo");

            foreach (var store in _cargoByType)
            {
                ImGui.TableNextColumn();
                ImGui.Text(store.TypeName + " Storage");
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Volume(store.Volume));
            }

            string transferTip = "How quickly this design can move cargo when it is doing the handling (all its shuttlebays, per second).\nRange: " + Stringify.Velocity(_trnge) + " (its longest-range shuttlebay; a bay only works transfers within its own range)";
            bool noHandling = _trate == 0 || _trnge == 0;
            ImGui.TableNextColumn();
            StatRowText("Cargo Transfer Rate", noHandling);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(transferTip);
            ImGui.TableNextColumn();
            StatRowText(Stringify.Mass(_trate) + "/s", noHandling);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(transferTip);
        }

        /// <summary>Item 73: the warp power warning as a ledger: needed, supply, then the shortfall.</summary>
        static void DisplayWarpLedger((double sustainKW, double lifeSupportKW, double plantKW, double solarKW) w)
        {
            double needed = w.sustainKW + w.lifeSupportKW;
            double supply = w.plantKW + w.solarKW;
            float left = ImGui.GetCursorPosX();
            float valueX = left + MathF.Max(ImGui.CalcTextSize("    Life support (full)").X, ImGui.CalcTextSize("Shortfall").X) + 16f;
            void Row(string label, double? kw, bool indent)
            {
                if (indent)
                    ImGui.SetCursorPosX(left + 14f);
                ImGui.Text(label);
                if (kw is { } v)
                {
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(valueX);
                    ImGui.Text(Stringify.Power(v));
                }
            }
            ImGui.Text("Can't warp: power shortfall");
            Row("Needed", null, false);
            Row("Warp sustain", w.sustainKW, true);
            Row("Life support (full)", w.lifeSupportKW, true);
            Row("Total", needed, true);
            Row("Supply", null, false);
            Row("Plant", w.plantKW, true);
            Row("Solar (1 AU)", w.solarKW, true);
            Row("Total", supply, true);
            ImGui.Separator();
            if (needed > supply)
                Row("Shortfall", needed - supply, false);
            else
                Row("Margin", supply - needed, false);
        }

        /// <summary>Warnings, the design's name and flags, why it is invalid, and Save.</summary>
        internal void DisplayDetails()
        {
            RefreshWarpPowerIfSolarChanged();
            // Warp / fuel warnings (red) and crew warnings (amber), wrapped to the panel's full width.
            if (_warpWarnings.Count > 0 || _crewWarnings.Count > 0)
            {
                ImGui.PushTextWrapPos(0f);
                foreach (var warning in _warpWarnings)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                    if (warning.StartsWith("Can't warp: power shortfall", StringComparison.Ordinal) && _warpLedger is { } ledger)
                        DisplayWarpLedger(ledger);
                    else
                        ImGui.TextWrapped(warning.Replace("%", "%%"));
                    ImGui.PopStyleColor();
                }
                // An under-berthed ship still launches, under-crewed.
                foreach (var warning in _crewWarnings)
                    CrewBars.Warning(warning);
                ImGui.PopTextWrapPos();
                ImGui.NewLine();
            }

            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text("Details");
            ImGui.PopStyleColor();
            ImGui.Separator();

            if (Kit.Toggle("##IsObsolete", "Obsolete", ref SelectedDesignObsolete))
                _dirty = true;
            Kit.Tip("Hidden from build lists. Ships already built keep flying.");
            if (!SelectedDesignStation && Kit.Toggle("##Tanker", "Tanker", ref SelectedDesignTanker))
                _dirty = true;
            if (!SelectedDesignStation && ImGui.IsItemHovered())
            {
                string hint = "Fleet role: park at a survey parent, do not take survey jobs.";
                double hullVol = _workingDesign?.VolumePerUnit ?? 0;
                if (hullVol > 0 && _fuelStoreVolume > 0)
                    hint += $" Fuel tanks are {_fuelStoreVolume / hullVol:P0} of hull volume.";
                ImGui.SetTooltip(hint);
            }

            var invalidReasons = InvalidReasons();
            if (!SelectedDesignStation && !_hasNewtonianEngine && _massDry > 0)
            {
                ImGui.NewLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextWrapped(NoEnginesInfo);
                ImGui.PopStyleColor();
            }
            if (invalidReasons.Count > 0)
            {
                ImGui.NewLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                ImGui.Text("Current design is invalid!");
                if(ImGui.IsItemHovered())
                    ImGui.SetTooltip("You will not be able to construct ships with an invalid design.");
                foreach (var reason in invalidReasons)
                    ImGui.TextWrapped(reason);
                ImGui.PopStyleColor();
            }

            // Advisory only: the design still saves and builds. Checked per frame, since a part can be
            // marked obsolete without the design changing.
            var obsoleteParts = ObsoleteDesignUi.PartsWarning(
                SelectedComponents.Where(c => c.count > 0 && c.design != null),
                c => c.design.Name, c => c.design.IsObsolete);
            if (obsoleteParts != null)
            {
                ImGui.NewLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
                ImGui.TextWrapped(obsoleteParts);
                ImGui.PopStyleColor();
            }

            // Advisory only, like the obsolete line: prototypes save on a design but cannot be built until researched.
            var prototypeParts = PrototypeDesignUi.PartsWarning(
                SelectedComponents.Where(c => c.count > 0 && c.design != null),
                c => c.design.UniqueID, c => DesignerWidgetHelper.IsPrototype(_factionInfoDB.Data, c.design));
            if (prototypeParts != null)
            {
                ImGui.NewLine();
                ImGui.PushStyleColor(ImGuiCol.Text, PrototypeDesignUi.Colour);
                ImGui.TextWrapped(prototypeParts);
                ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(PrototypeDesignUi.Tooltip);
            }

            // Advisory only: a transfer sums both ends' handling (CargoTransferProcessor.CalcTransferRate),
            // so a hold without its own handling still loads and unloads where the other side has some.
            if (_cvol > 0 && (_trate == 0 || _trnge == 0))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
                ImGui.TextWrapped("No onboard cargo handling. Transfers require cargo-handling capability at the other location.");
                ImGui.PopStyleColor();
            }

            if (_saveError != null)
            {
                ImGui.NewLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                ImGui.TextWrapped("Save failed: " + _saveError);
                ImGui.PopStyleColor();
            }

        }

        /// <summary>Recomputes <see cref="_solar"/> when the design changed (<paramref name="force"/>) or the viewed system changed.</summary>
        /// <summary>
        /// Item 73: the warp warnings and ledger, with the fitted solar panels counted at 1 AU. Also called when the
        /// Stats or Design tab draws, because the reference star can change with the viewed system while the design does not.
        /// </summary>
        void RefreshWarpPower()
        {
            RefreshSolarAt1AU(force: true);
            double solarKW = double.IsFinite(_solar.Output) ? Math.Max(0, _solar.Output) : 0;
            _warpSolarKW = solarKW;
            var parts = SelectedComponents.Where(c => c.count > 0 && c.design != null).Select(c => (c.design, c.count)).ToList();
            // The warp check counts life support at the same per-crew rate and closed-loop tech factor as the rows,
            // and warns when a Newtonian engine has no tank for its fuel.
            _warpWarnings = SelectedDesignStation ? new List<string>()
                : WarpMath.DesignWarpWarnings(SelectedComponents, _lifeSupportFactor, _lifeSupportPerCrew, _factionInfoDB.Data.CargoGoods, solarKW);
            var warpPower = WarpMath.DesignWarpPower(parts, _lifeSupportFactor, _lifeSupportPerCrew);
            _warpLedger = !SelectedDesignStation && warpPower.hasDrive
                ? (warpPower.sustainKW, warpPower.lifeSupportKW, warpPower.plantKW, solarKW)
                : null;
        }

        void RefreshWarpPowerIfSolarChanged()
        {
            RefreshSolarAt1AU(force: false);
            double solarKW = double.IsFinite(_solar.Output) ? Math.Max(0, _solar.Output) : 0;
            if (solarKW != _warpSolarKW)
                RefreshWarpPower();
        }

        void RefreshSolarAt1AU(bool force)
        {
            var lifecycle = GameLifecycle.Instance;
            _solar.Refresh(lifecycle?.SelectedSystem, _factionInfoDB, lifecycle?.Faction?.Id ?? -1, SelectedComponents, force);
        }

        private void UpdateShipStats()
        {
            if(!DesignChanged) return;

            if(_armor == null)
                throw new NullReferenceException();

            // The working design shares SelectedComponents; keep its armour in step and lay it out again (pins stay).
            if (_workingDesign != null)
            {
                _workingDesign.Components = SelectedComponents;
                _workingDesign.Armor = (_armor, _armorThickness);
                _workingDesign.ArmorTopBottom = _armorTopBottom;
                FitHullToList();
                // The list's order places nothing on a ship put together by hand.
                _listReordered &= !OnSections;
                // Designer overhaul phase 4 (list to plan, Q2): a reordered list lays the parts that are not pinned out again in
                // its order (the parts held by earlier moves are let go). Ship designer 1222b: list order alone owns the spine, so the
                // parts inside the hull and the engines are let go too; pins outside the hull stay where the new order lets them.
                if (_listReordered)
                {
                    var data = ShipDesignLayout.DataFor(_factionInfoDB);
                    _workingDesign.RelayoutInListOrder(data);
                    // Ship designer 1224: say so when a part cannot stand where the list has it (a sensor off the nose, three engines ahead of the hull's parts).
                    var (before, after) = Pulsar4X.Ships.Layout.LayoutRules.OutOfListOrder(_workingDesign.Layout!, ShipDesignLayout.SlotInputs(_workingDesign, data)).FirstOrDefault();
                    if (before != null)
                    {
                        var names = ShipDesignLayout.SlotNames(_workingDesign);
                        _layoutEditor.SetStatus($"{names[before]} is listed ahead of {names[after]} but cannot stand there: it stays aft of it.", true);
                    }
                }
                else
                    _workingDesign.RefreshLayout(ShipDesignLayout.DataFor(_factionInfoDB));
                _listReordered = false;
            }

            long mass = 0;
            double fu = 0;
            double tn = 0;
            double ev = 0;

            double wp = 0;
            double wcc = 0;
            double wsc = 0;
            double wec = 0;
            double egen = 0;
            double estor = 0;
            string thrusterFuel = String.Empty;
            Dictionary<string, double> cstore = new Dictionary<string, double>();

            double volume = 0;
            bool hasWarpDrive = false;
            bool hasEngine = false;

            foreach (var component in SelectedComponents)
            {
                if (component.count <= 0 || component.design == null)
                    continue;
                mass += component.design.MassPerUnit * component.count;
                volume += component.design.VolumePerUnit * component.count;
                if (component.design.HasAttribute<NewtonionThrustAtb>())
                {
                    hasEngine = true;
                    var atb = component.design.GetAttribute<NewtonionThrustAtb>();
                    ev = atb.ExhaustVelocity;
                    fu += atb.FuelBurnRate * component.count;
                    tn += ev * atb.FuelBurnRate * component.count;
                    thrusterFuel = atb.FuelType;
                }

                if (component.design.HasAttribute<WarpDriveAtb>())
                {
                    hasWarpDrive = true;
                    var atb = component.design.GetAttribute<WarpDriveAtb>();
                    wp += atb.WarpPower * component.count;
                    wcc += atb.BubbleCreationCost * component.count;
                    wsc += atb.BubbleSustainCost * component.count;
                    wec += atb.BubbleCollapseCost * component.count;

                }

                if (component.design.HasAttribute<EnergyGenerationAtb>())
                {
                    var atb = component.design.GetAttribute<EnergyGenerationAtb>();
                    egen += atb.PowerOutputMax * component.count;

                }

                if (component.design.HasAttribute<EnergyStoreAtb>())
                {
                    var atb = component.design.GetAttribute<EnergyStoreAtb>();
                    estor += atb.MaxStore * component.count;
                }

                /*
                if (component.design.HasAttribute<CargoStorageAtb>())
                {
                    var atb = component.design.GetAttribute<CargoStorageAtb>();
                    var typeid = atb.StoreTypeID;
                    var amount = atb.MaxVolume * component.count;
                    if (!cstore.ContainsKey(typeid))
                        cstore.Add(typeid, amount);
                    else
                        cstore[typeid] += amount;
                }

                if (component.design.HasAttribute<CargoTransferAtb>())
                {
                    var atb = component.design.GetAttribute<CargoTransferAtb>();
                    //atb.TransferRange_ms

                }*/
            }

            cstore = StorageSpaceProcessor.CalculatedMaxStorage(_workingDesign!);
            var cargoTransfer = StorageSpaceProcessor.CalcRateAndRange(_workingDesign!);




            // Overlap audit M3: the armour mass of the working design's layout skin, as Recalculate works it out.
            _armorMass = _workingDesign?.LayoutArmorMass(_factionInfoDB.Data.CargoGoods, ShipDesignLayout.DataFor(_factionInfoDB)) ?? 0;
            mass += (long)Math.Round(_armorMass);
            _supportMass = _workingDesign != null
                ? ShipSupports.Of(_workingDesign, _workingDesign.Layout, _factionInfoDB.Data, ShipDesignLayout.DataFor(_factionInfoDB)).Sum(st => st.MassKg)
                : 0;
            mass += (long)Math.Round(_supportMass);
            _structureMass = SelectedDesignStation ? Stations.StructureKg(SelectedComponents) : 0;
            mass += (long)Math.Round(_structureMass);

            _volume = volume;
            _massDry = mass;
            _tn = tn;
            _ttwr = (tn / mass) * 0.01;
            _wcc = wcc;
            _wec = wec;
            _wsc = wsc;
            _wspd = WarpMath.MaxSpeedCalc(wp, mass);
            _wpow = wp;
            var designParts = SelectedComponents
                .Where(c => c.count > 0 && c.design != null)
                .Select(c => new CrewRules.DesignPart(
                    c.design.CrewReq,
                    ShipCrew.BerthsPer(c.design),
                    ShipCrew.SlotsPer(c.design),
                    ShipCrew.IsBridge(c.design),
                    c.count,
                    GameEngine.People.OfficerSeatsDB.HasCaptainSeat(c.design)));
            var crewTotals = CrewRules.Totals(designParts);
            _designCrew = crewTotals.Crew;
            _crewBerths = crewTotals.Bunks;
            _officerSlots = crewTotals.OfficerSlots;
            _designAutomated = crewTotals.Automated;
            _crewWarnings = CrewRules.DesignWarnings(crewTotals).ToList();
            _berthRows = SelectedComponents
                .Where(c => c.count > 0 && c.design != null)
                .Select(c => (c.design.Name, c.count, per: ShipCrew.BerthsPer(c.design)))
                .Where(r => r.per > 0)
                .Select(r => $"{r.Name}: {r.per} bunks x {r.count} = {r.per * r.count}")
                .ToList();
            _slotRows = SelectedComponents
                .Where(c => c.count > 0 && c.design != null)
                .Select(c => (c.design.Name, c.count, per: ShipCrew.SlotsPer(c.design)))
                .Where(r => r.per > 0)
                .Select(r => $"{r.Name}: {r.per} officer slots x {r.count} = {r.per * r.count}")
                .ToList();
            _egen = egen;
            _solarArea = ShipDesign.GetSolarCollectionArea(SelectedComponents);

            var factionEntity = GameLifecycle.Instance?.Faction;
            _lifeSupportPerCrew = factionEntity?.Manager?.Game?.Settings?.ShipLifeSupport_kWPerCrew
                ?? GameLifecycle.Instance?.Game?.Settings?.ShipLifeSupport_kWPerCrew
                ?? Pulsar4X.Engine.GameSettings.DefaultShipLifeSupport_kWPerCrew;
            _lifeSupportFactor = CrewTech.LifeSupportFactor(_factionInfoDB.Data);
            var lifeSupportParts = SelectedComponents
                .Where(c => c.count > 0 && c.design != null)
                .Select(c => (c.design, c.count)).ToList();
            // Item 73: two lines. Crew is the needed crew plus the captain; full adds every passenger berth.
            _lifeSupportCrewPeople = ShipCrew.DesignCrewLifeSupportPeople(lifeSupportParts);
            _lifeSupportFullPeople = ShipCrew.DesignFullLifeSupportPeople(lifeSupportParts);
            _lifeSupportCapacity = (int)_lifeSupportFullPeople;
            double perPerson = _lifeSupportPerCrew * _lifeSupportFactor;
            _lifeSupportCrewPower = _lifeSupportCrewPeople * perPerson;
            _lifeSupportFullPower = _lifeSupportFullPeople * perPerson;
            _lifeSupportPower = _lifeSupportFullPower;
            RefreshWarpPower();

            _auxPower = 0;
            _industryPower = 0;
            _auxPowerLines = new List<string>();
            foreach (var c in SelectedComponents)
            {
                if (c.count <= 0 || c.design == null)
                    continue;
                if (!c.design.TryGetAttribute<PowerConsumerAtb>(out var consumer) || !(consumer.Draw_kW > 0))
                    continue;
                double draw = consumer.Draw_kW * c.count;
                _auxPower += draw;
                if (c.design.HasAttribute<Pulsar4X.Industry.IndustryAtb>())
                    _industryPower += draw;
                _auxPowerLines.Add($"{c.design.Name} x{c.count}: {Stringify.Power(draw)}");
            }

            _estor = estor;
            // No shuttlebay: no handling of its own (a built ship falls back to CargoStorageDB's 1 kg/s at 100 m/s).
            bool hasBay = _workingDesign != null && StorageSpaceProcessor.DesignBays(_workingDesign).Count > 0;
            _trate = hasBay ? cargoTransfer.rate : 0;
            _trnge = hasBay ? cargoTransfer.range : 0;
            //double fuelMass = 0;
            // Reset first, so removing the last tank (or engine) doesn't leave the old capacity showing.
            _fuelType = null;
            _fuelStoreVolume = 0;
            _fuelStoreMass = 0;
            if (thrusterFuel.IsNotNullOrEmpty())
            {
                _fuelType = DesignerWidgetHelper.FindGood(_factionInfoDB, thrusterFuel);
                if (_fuelType != null && cstore.ContainsKey(_fuelType.CargoTypeID))
                {
                    _fuelStoreVolume = cstore[_fuelType.CargoTypeID];
                    var fuelDensity = _fuelType.MassPerUnit / _fuelType.VolumePerUnit;
                    _fuelStoreMass = _fuelStoreVolume * fuelDensity;

                }
            }

            _cvol = 0;
            foreach (var store in cstore)
            {
                if (_fuelType == null || store.Key != _fuelType.CargoTypeID)
                    _cvol += store.Value;
            }

            _hasWarpDrive = hasWarpDrive;
            _jumpRows = JumpDriveStats.ForShipDesign(SelectedComponents, _massDry);
            _hasNewtonianEngine = hasEngine;
            _hasFuelStorage = _fuelStoreVolume > 0;
            // The fuel's store is the Propulsion fuel row, so it is not listed again under Cargo.
            _cargoByType = ShipDesignUi.CapacitiesByType(ShipDesignUi.WithoutFuelStore(cstore, _fuelType?.CargoTypeID), id =>
            {
                if (_factionInfoDB.Data.CargoTypes.TryGetValue(id, out var type))
                    return type.Name;
                return id;
            });

            _massWet = _massDry + _fuelStoreMass;
            _dv = OrbitMath.TsiolkovskyRocketEquation(_massWet, _massDry, ev);

            DesignChanged = false;
        }

        /// <summary>
        /// The Name field, the naming rule button and the Auto button. While auto-naming, the name follows the faction's ship
        /// rule as parts are added; typing a name pauses that, Auto resumes it.
        /// </summary>
        void DisplayNameField()
        {
            var rules = _factionInfoDB.NamingRules;
            var facts = Pulsar4X.Naming.DesignNaming.ShipFacts(SelectedComponents, SelectedDesignTanker, _massDry, _dv,
                _workingDesign?.IndustryPointCosts ?? 0);
            // The design being edited does not count against its own name.
            var existing = _factionInfoDB.ShipDesigns.Values
                .Where(d => _editingNewDesign || d.UniqueID != SelectedExistingDesignID)
                .Select(d => d.Name)
                .ToList();
            string AutoName(string pattern) => Pulsar4X.Naming.AutoNaming.ShipName(pattern, facts, existing);

            void SetName(string name)
                => SelectedDesignName = Utils.BytesFromString(name, Math.Max(ShipDesignUi.NameBufferSize, name.Length * 2));

            if (_autoName.NameToShow(Utils.StringFromBytes(SelectedDesignName), AutoName(rules.ShipRule)) is { } autoName)
                SetName(autoName);

            float buttons = ImGui.CalcTextSize("Aa").X + ImGui.CalcTextSize("Auto").X + ImGui.GetStyle().FramePadding.X * 4
                            + ImGui.GetStyle().ItemSpacing.X * 2;
            ImGui.SetNextItemWidth(Math.Max(80f, ImGui.GetContentRegionAvail().X - buttons));
            if (ImGui.InputText("###Design Name", SelectedDesignName, (uint)SelectedDesignName.Length))
            {
                _dirty = true;
                _autoName.Typed();
            }
            ImGui.SameLine();
            // Applying a rule renames the design by it: an existing design then has an unsaved change.
            void Resume()
            {
                string before = Utils.StringFromBytes(SelectedDesignName);
                _autoName.Resume();
                if (_autoName.NameToShow(before, AutoName(_factionInfoDB.NamingRules.ShipRule)) is { } name)
                {
                    SetName(name);
                    if (!_editingNewDesign)
                        _dirty = true;
                }
            }
            _nameRule.Draw(rules, null, null, Array.Empty<string>(), AutoName, null,
                _uiState.GameClient?.Session.FactionId ?? 0, _uiState.GameClient != null ? SubmitCommand : null, Resume);
            ImGui.SameLine();
            bool auto = _autoName.Auto;
            if (auto)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button("Auto###ship-auto-name"))
                Resume();
            if (auto)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(auto
                    ? "Auto-naming: the name follows the ship naming rule as the design changes. Type a name to stop."
                    : "Name this design by the ship naming rule again, and keep following it.");
        }

        void MarkEdited()
        {
            DesignChanged = true;
            _dirty = true;
        }

        void RequestIfClean(Action action)
        {
            if (!_dirty)
            {
                action();
                return;
            }
            _pendingDiscard = action;
        }

        void DrawUnsavedPopup()
        {
            if (_pendingDiscard != null)
                ImGui.OpenPopup("###unsaved-ship-design");

            bool open = true;
            if (ImGui.BeginPopupModal("Unsaved Changes###unsaved-ship-design", ref open, ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.Text("This design has unsaved changes.");
                ImGui.Text("Discard them and continue?");
                ImGui.Spacing();
                if (ImGui.Button("Discard", new Vector2(120, 0)))
                {
                    var action = _pendingDiscard;
                    _pendingDiscard = null;
                    _dirty = false;
                    ImGui.CloseCurrentPopup();
                    action?.Invoke();
                }
                DesignerUiHooks.Item("discard");
                ImGui.SameLine();
                if (ImGui.Button("Cancel", new Vector2(120, 0)))
                {
                    _pendingDiscard = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            else if (!open)
            {
                _pendingDiscard = null;
            }
        }

        void StatSectionHeader(string title)
        {
            ImGui.TableNextColumn();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text(title);
            ImGui.PopStyleColor();
            ImGui.TableNextColumn();
            ImGui.Dummy(Vector2.Zero);
        }

        /// <summary>The neutral line shown for a design with no engine components: a satellite or station, not an error.</summary>
        public const string NoEnginesInfo = "No engines: stationary (satellite or station).";

        /// <summary>Why the open design is not valid, as the server would find it: the parts that have no place in it, then what it lacks.</summary>
        List<string> InvalidReasons()
        {
            var reasons = SelectedComponents.Where(c => c.count > 0)
                .Select(c => Stations.MountRefusal(c.design, SelectedDesignStation)).OfType<string>().ToList();
            reasons.AddRange(GetInvalidDesignReasons(_massDry, _tn, _ttwr, _egen, _estor, _solarArea, !SelectedDesignStation && _hasNewtonianEngine));
            if (SelectedDesignStation)
                reasons.AddRange(Stations.Problems(SelectedComponents));
            if (OnSections)
                reasons.AddRange(_hullEditor.Problems);
            return reasons;
        }

        // The invalid banner and its explanations share the same predicates. Keep strict > 0:
        // !(value > 0) also explains NaN (for example 0 / 0 thrust-to-mass on an empty design).
        // Warp and cargo handling are not validity requirements. A design with no engine at all is a
        // satellite or station: thrust is not required (see NoEnginesInfo); one with engines needs thrust.
        public static List<string> GetInvalidDesignReasons(double mass, double thrust, double thrustToMass,
            double energyGeneration, double energyStorage, double solarCollectionArea = 0, bool hasEngines = true)
        {
            var reasons = new List<string>();
            if (!(mass > 0))
                reasons.Add("Design mass must be greater than zero.");
            if (hasEngines && !(thrust > 0))
                reasons.Add("Newtonian thrust must be greater than zero.");
            if (hasEngines && !(thrustToMass > 0))
                reasons.Add("Thrust-to-mass ratio must be greater than zero.");
            if (!(energyGeneration > 0) && !(solarCollectionArea > 0))
                reasons.Add(double.IsNaN(solarCollectionArea)
                    ? "Solar collector data is invalid or its total area overflows. Check the panel designs."
                    : "Add a working generator or solar collector to generate energy.");
            if (!(energyStorage > 0))
                reasons.Add("Energy storage must be greater than zero.");
            return reasons;
        }
    }
}
