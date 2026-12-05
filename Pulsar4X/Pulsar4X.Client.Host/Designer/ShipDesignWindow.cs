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
using Pulsar4X.Storage;
using Pulsar4X.Movement;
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
        private ShipDesign _workingDesign;
        private bool SelectedDesignObsolete;
        private bool SelectedDesignTanker;
        bool _imagecreated = false;

        private List<ComponentDesign> AvailableShipComponents = new();
        private List<ComponentDesign> AllShipComponents = new();
        private static string[]? _sortedComponentNames;
        private int _componentFilterIndex = 0;
        private string _componentSearch = "";

        List<(ComponentDesign design, int count)> SelectedComponents = new List<(ComponentDesign design, int count)>();

        // Drag-and-drop reorder of the installed rows: the payload carries nothing, the dragged row index lives here.
        private const string ComponentRowPayload = "SHIP_DESIGN_COMPONENT_ROW";
        private int _dragComponentRow = -1;

        private IntPtr _shipImgPtr;

        //TODO: armor, temporary, maybe density should be an "equvelent" and have a different mass? (damage calcs use density for penetration)
        List<ArmorBlueprint> _armorSelection = new List<ArmorBlueprint>();
        private string[]? _armorNames;
        private int _armorIndex = 0;
        private float _armorThickness = 10;
        private ArmorBlueprint? _armor;
        private double _armorMass = 0;

        private int rawimagewidth;
        private int rawimageheight;




        //energy
        private double _estor;
        private double _egen;
        private double _solarArea;
        // Item 7: solar output at 1 AU from the viewed system's main star (fallback: the capital's system).
        private double _solarAt1AU = double.NaN;
        private string _solarStarName = "";
        private string _solarStarSystemName = "";
        private double _solarStarLuminosity;
        private string? _solarSystemKey;
        private bool _solarFromCapital;
        private double _lifeSupportPower;
        private int _lifeSupportCapacity;
        private double _lifeSupportPerCrew;
        private double _lifeSupportFactor;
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
        private bool _hasNewtonianEngine;
        private bool _hasFuelStorage;


        bool displayimage = true;
        private EntityDamageProfileDB? _profile;
        private bool existingdesignsstatus = true;
        bool DesignChanged = false;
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
            if(_uiState.TryGetUniqueWindow<ShipDesignWindow>(out var window))
            {
                return window;
            }

            window = _uiState.AddUniqueWindow(new ShipDesignWindow());
            window.RefreshComponentDesigns();
            window.RefreshExistingClasses();
            return window;
        }

        void RefreshComponentDesigns()
        {
            AllShipComponents = _factionInfoDB.ComponentDesigns.Values.ToList();
            AllShipComponents.Sort((a, b) => a.Name.CompareTo(b.Name));

            var templatesByGroup = AllShipComponents.GroupBy(t => t.ComponentType);
            var groupNames = templatesByGroup.Select(g => g.Key).ToList();
            var sortedTempGroupNames = groupNames.OrderBy(name => name).ToArray();
            _sortedComponentNames = new string[sortedTempGroupNames.Length + 1];
            _sortedComponentNames[0] = "All";
            Array.Copy(sortedTempGroupNames, 0, _sortedComponentNames, 1, sortedTempGroupNames.Length);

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
            var designs = _factionInfoDB.ShipDesigns.Values.Where(d => !d.IsObsolete).ToList();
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
                ShowNoDesigns = true;
                return;
            }
            if(SelectedExistingDesignID.IsNullOrEmpty() && !_editingNewDesign && _existingShipDesignNames.Count > 0)
                Select(_factionInfoDB.ShipDesigns[_existingShipDesignIDs[0]]);

            ShowNoDesigns = false;
        }

        void RefreshArmor()
        {
            var factionData = _factionInfoDB.Data;
            _armorNames = new string[factionData.Armor.Count];
            int i = 0;
            foreach (var kvp in factionData.Armor)
            {
                var armorMat = factionData.CargoGoods.GetAny(kvp.Value.ResourceID);
                _armorSelection.Add(kvp.Value);

                _armorNames[i]= armorMat?.Name ?? "Unknown";
                i++;
            }
            //TODO: bleed over from mod data to get a default armor...
            _armor = factionData.Armor["plastic-armor"];
            _armorThickness = 3;
        }

        void Select(ShipDesign design)
        {
            // Edit a local clone; track the ORIGINAL id (the clone gets a fresh one) so the list
            // highlight matches and a save updates the right design server-side.
            _workingDesign = design.Clone(_factionInfoDB);
            SelectedExistingDesignID = design.UniqueID;
            _editingNewDesign = false;
            SelectedDesignName = Utils.BytesFromString(_workingDesign.Name, ShipDesignUi.NameBufferSize);
            SelectedComponents = _workingDesign.Components;
            SelectedDesignObsolete = _workingDesign.IsObsolete;
            SelectedDesignTanker = _workingDesign.Tanker;
            _armor = _workingDesign.Armor.type;
            _armorIndex = _armorSelection.IndexOf(_armor);
            _armorThickness = _workingDesign.Armor.thickness;
            DesignChanged = true;
            _dirty = false;
            _pendingDiscard = null;
            UpdateShipStats();
        }

        internal override void Display()
        {
            if(!IsActive) return;

            // Fit the viewport left of the 256 px selector (Systems / Celestial Bodies tree), so at 1280 px the
            // tree doesn't cover the Statistics column and its warnings.
            var viewport = ImGui.GetMainViewport();
            var fit = FitDesignerSize(viewport.WorkSize, SelectorWidth);
            ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(DesignerMargin, DesignerTop), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(fit, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new Vector2(Math.Min(640f, fit.X), Math.Min(400f, fit.Y)), viewport.WorkSize);

            using (var w = Window.Scope("Ship Design", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    if(_existingShipDesignNames.Count != _factionInfoDB.ShipDesigns.Values.Count(d => !d.IsObsolete))
                    {
                        RefreshExistingClasses();
                    }
                    if (AllShipComponents.Count != _factionInfoDB.ComponentDesigns.Values.Count)
                    {
                        RefreshComponentDesigns();
                    }

                    DisplayExistingDesigns();
                    ImGui.SameLine();
                    ImGui.SetCursorPosY(27f);

                    if(ShowNoDesigns)
                    {
                        ImGui.Text("Create a new design to begin editing.");
                        DrawUnsavedPopup();
                        return;
                    }

                    UpdateShipStats();
                    var statSections = ShipDesignUi.StatSections(_hasNewtonianEngine, _hasFuelStorage, _hasWarpDrive,
                        ShipDesignUi.HasPowerStats(_egen, _estor, _lifeSupportPower, _auxPower, _solarArea), _cargoByType.Count);

                    // Available Components runs the full height on the left. The Current Design (with the ship image)
                    // and Details panels sit above a Statistics band that spans both of them.
                    Vector2 windowContentSize = ImGui.GetContentRegionAvail();
                    var style = ImGui.GetStyle();
                    var shares = DesignerColumnShares(windowContentSize.X);
                    float statsHeight = StatsBandHeight(statSections, windowContentSize.Y);
                    float topHeight = windowContentSize.Y - statsHeight - style.ItemSpacing.Y;
                    var firstChildSize = new Vector2(windowContentSize.X * shares.X, windowContentSize.Y);
                    var secondChildSize = new Vector2(windowContentSize.X * shares.Y, topHeight);
                    var thirdChildSize = new Vector2(windowContentSize.X * shares.Z - (windowContentSize.X * 0.01f), topHeight);
                    if(ImGui.BeginChild("ShipDesign1", firstChildSize, ImGuiChildFlags.Borders))
                    {
                        DisplayComponentSelection();
                    }
                    ImGui.EndChild();
                    ImGui.SameLine();
                    ImGui.SetCursorPosY(27f);
                    float secondX = ImGui.GetCursorPosX();
                    if(ImGui.BeginChild("ShipDesign2", secondChildSize, ImGuiChildFlags.Borders))
                    {
                        DisplayComponents();
                    }
                    ImGui.EndChild();
                    ImGui.SameLine();
                    ImGui.SetCursorPosY(27f);
                    float thirdX = ImGui.GetCursorPosX();
                    if(ImGui.BeginChild("ShipDesign3", thirdChildSize, ImGuiChildFlags.Borders))
                    {
                        DisplayDetails();
                    }
                    ImGui.EndChild();
                    ImGui.SetCursorPos(new Vector2(secondX, 27f + topHeight + style.ItemSpacing.Y));
                    if(ImGui.BeginChild("ShipDesignStats", new Vector2(thirdX + thirdChildSize.X - secondX, statsHeight), ImGuiChildFlags.Borders))
                    {
                        DisplayStats(statSections);
                    }
                    ImGui.EndChild();

                    DrawUnsavedPopup();
                }
            }
        }

        internal const float SelectorWidth = 256f;
        internal const float DesignerMargin = 8f;
        internal const float DesignerTop = 48f;
        static readonly Vector2 PreferredDesignerSize = new(1350, 825);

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

        /// <summary>
        /// Width shares of the Available Components, Current Design and Details panels (the Statistics band spans the
        /// last two). Equal thirds when there is room (1100 px or more of content); narrower, the Details panel takes
        /// 42% so its wrapped warnings fit and the right half of the Statistics band stays wide.
        /// </summary>
        internal static Vector3 DesignerColumnShares(float contentWidth)
            => contentWidth >= 1100f ? new Vector3(0.33f, 0.33f, 0.33f) : new Vector3(0.30f, 0.28f, 0.42f);

        internal void NewShipButton()
        {
            if (ImGui.Button("Save Design"))
            {
                var name = Utils.StringFromBytes(SelectedDesignName);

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

                    SubmitCommand(new SaveShipDesignCommand(
                        _uiState.GameClient!.Session.FactionId,
                        designId,
                        name,
                        components,
                        _armor.UniqueID,
                        _armorThickness,
                        SelectedDesignObsolete,
                        SelectedDesignTanker),
                        result =>
                        {
                            if (!result.Accepted)
                            {
                                _saveError = result.RejectionReason ?? "The server rejected the design.";
                                return;
                            }

                            _editingNewDesign = false;
                            _dirty = false;
                            if (wasObsolete)
                                SelectedExistingDesignID = String.Empty;
                            else if (designId == null)
                            {
                                // A new design gets its id server-side; pick it up by name.
                                var saved = _factionInfoDB.ShipDesigns.Values.FirstOrDefault(d => d.Name.Equals(name));
                                if (saved != null)
                                    SelectedExistingDesignID = saved.UniqueID;
                            }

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
                DisplayHelpers.Header("Existing Designs", "Select an existing ship design to edit it.");
                ImGui.Columns(2, "##existing-designs", true);
                ImGui.SetColumnWidth(0, Styles.LeftColumnWidth - 24);
                ImGui.SetColumnWidth(1, 24);
                for (int index = 0; index < _existingShipDesignNames.Count; index++)
                {
                    string? designID = _existingShipDesignIDs[index];
                    string designName = _existingShipDesignNames[index];
                    bool isSelected = designID.Equals(SelectedExistingDesignID);
                    string label = isSelected ? ShipDesignUi.DirtyName(designName, _dirty) : designName;
                    if (ImGui.Selectable(label + "###existing-design-" + designID, isSelected) && !isSelected)
                    {
                        string id = designID;
                        RequestIfClean(() => Select(_factionInfoDB.ShipDesigns[id]));
                    }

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
                        if (ImGui.MenuItem("Obsolete###obsolete-" + designID))
                        {
                            SubmitCommand(new SetShipDesignObsoleteCommand(_uiState.GameClient!.Session.FactionId, designID),
                                _ =>
                                {
                                    SelectedExistingDesignID = String.Empty;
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

            // Copy the selected design (as currently shown in the editor) into an unsaved draft.
            // Clearing SelectedExistingDesignID makes Save take the no-id create path, so the
            // original design is never overwritten.
            bool canCopy = !_editingNewDesign && !SelectedExistingDesignID.IsNullOrEmpty() && _armor != null;
            if(!canCopy) ImGui.BeginDisabled();
            if(ImGui.Button("Copy Design", new Vector2(204f, 0f)) && canCopy)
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
            _workingDesign = new ShipDesign(_factionInfoDB, name, SelectedComponents, (_armor, _armorThickness))
            {
                IsValid = false
            };
            SelectedDesignObsolete = false;
            SelectedDesignTanker = false;
            SelectedExistingDesignID = String.Empty;
            _editingNewDesign = true;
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
            _workingDesign = new ShipDesign(_factionInfoDB, name, SelectedComponents, (_armor!, _armorThickness))
            {
                Tanker = SelectedDesignTanker,
                IsValid = false
            };
            SelectedDesignName = Utils.BytesFromString(name, Math.Max(ShipDesignUi.NameBufferSize, name.Length * 2));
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
            DisplayHelpers.Header("Current Design");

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
                ImGui.Text(_armorSelection[_armorIndex].Density.ToString());

                ImGui.TableNextColumn();
                ImGui.Text("Thickness");
                ImGui.TableNextColumn();
                ImGui.Text(_armorThickness.ToString());

                ImGui.SameLine();
                var armorDelta = DesignerModifierStep.Amount(1, ImGui.GetIO().KeyShift, ImGui.GetIO().KeyCtrl);
                if (ImGui.SmallButton("+##armor")) //todo: imagebutton
                {
                    _armorThickness += armorDelta;
                    MarkEdited();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(DesignerModifierStep.Tooltip);
                ImGui.SameLine();
                if (ImGui.SmallButton("-##armor") && _armorThickness > 0) //todo: imagebutton
                {
                    _armorThickness = Math.Max(0, _armorThickness - armorDelta);
                    MarkEdited();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(DesignerModifierStep.Tooltip);

                ImGui.TableNextColumn();
                ImGui.Text("Mass");
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Mass(_armorMass));

                ImGui.SameLine();
                ImGui.EndTable();
            }

            ImGui.NewLine();
            // The image is only built on a recalculation, so turning it back on asks for one.
            if (ImGui.Checkbox("Show Pic", ref displayimage) && displayimage)
                DesignChanged = true;
            var size = ImGui.GetContentRegionAvail();
            if (size.X > 0 && size.Y > 0)
                DisplayImage(size.X, size.Y);
        }

        internal void DisplayComponentsTable()
        {
            if(ImGui.BeginTable("CurrentShipDesignTable", 6, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.30f);
                ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.None, 0.16f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Crew", ImGuiTableColumnFlags.None, 0.10f);
                var style = ImGui.GetStyle();
                float actionBtn = ImGui.CalcTextSize("^").X + style.FramePadding.X * 2f;
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed,
                    ShipDesignUi.ActionsColumnWidth(actionBtn, style.ItemSpacing.X, style.CellPadding.X));
                ImGui.TableHeadersRow();

                int selectedItem = -1;
                var io = ImGui.GetIO();
                int delta = DesignerModifierStep.Amount(1, io.KeyShift, io.KeyCtrl);
                for (int i = 0; i < SelectedComponents.Count; i++)
                {
                    var design = SelectedComponents[i].design;
                    int number = SelectedComponents[i].count;

                    ImGui.TableNextColumn();
                    // A selectable (not plain text) so the name has an id to drag from and drop onto.
                    ImGui.Selectable(design.Name + "##componentRow" + i);

                    bool hovered = ImGui.IsItemHovered();
                    if (hovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    {
                        selectedItem = i;
                        DisplayHelpers.DescriptiveTooltip(design.Name, design.TemplateName, design.Description);
                    }

                    if (ImGui.BeginDragDropSource())
                    {
                        _dragComponentRow = i;
                        ImGui.SetDragDropPayload(ComponentRowPayload, IntPtr.Zero, 0);
                        ImGui.Text(design.Name);
                        ImGui.EndDragDropSource();
                    }
                    if (ImGui.BeginDragDropTarget())
                    {
                        bool dropped;
                        unsafe
                        {
                            dropped = ImGui.AcceptDragDropPayload(ComponentRowPayload).NativePtr != null;
                        }
                        if (dropped)
                        {
                            if (ShipDesignUi.MoveItem(SelectedComponents, _dragComponentRow, i))
                                MarkEdited();
                            _dragComponentRow = -1;
                        }
                        ImGui.EndDragDropTarget();
                    }

                    ImGui.TableNextColumn();
                    ImGui.Text(number.ToString(Styles.IntFormat));

                    ImGui.SameLine();
                    if (ImGui.SmallButton("+##" + i)) //todo: imagebutton
                    {
                        SelectedComponents[i] = (design, number + delta);
                        MarkEdited();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(DesignerModifierStep.Tooltip);
                    ImGui.SameLine();
                    if (ImGui.SmallButton("-##" + i) && number > 0) //todo: imagebutton
                    {
                        SelectedComponents[i] = (design, Math.Max(0, number - delta));
                        MarkEdited();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(DesignerModifierStep.Tooltip);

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

                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("x##" + i)) //todo: imagebutton
                    {
                        SelectedComponents.RemoveAt(i);
                        MarkEdited();
                    }

                    if (i > 0)
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("^##" + i)) //todo: imagebutton
                        {
                            // Shift jumps to the top; it is not the +/- 10x step used on the count buttons.
                            if (ShipDesignUi.MoveRow(SelectedComponents, i, up: true, toEnd: io.KeyShift))
                                MarkEdited();
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(ShipDesignUi.MoveRowTooltip);
                    }
                    if (i < SelectedComponents.Count - 1)
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("v##" + i)) //todo: imagebutton
                        {
                            if (ShipDesignUi.MoveRow(SelectedComponents, i, up: false, toEnd: io.KeyShift))
                                MarkEdited();
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(ShipDesignUi.MoveRowTooltip);
                    }
                }

                ImGui.EndTable();
            }
        }

        internal void DisplayComponentSelection()
        {
            if(_sortedComponentNames == null)
                throw new NullReferenceException();

            DisplayHelpers.Header("Available Components");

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
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Filter by name, case-insensitive.");

            if(ImGui.BeginTable("DesignStatsTables", 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.5f);
                ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableHeadersRow();

                for (int i = 0; i < AvailableShipComponents.Count; i++)
                {
                    if(!AvailableShipComponents[i].ComponentMountType.HasFlag(ComponentMountType.ShipComponent))
                        continue;

                    var design = AvailableShipComponents[i];
                    if (!ShipDesignUi.NameMatches(design.Name, _componentSearch))
                        continue;
                    string name = design.Name;

                    ImGui.TableNextColumn();
                    ImGui.Text(name);
                    if(ImGui.IsItemHovered())
                    {
                        void TooltipExtension()
                        {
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
                        }

                        DisplayHelpers.DescriptiveTooltip(AvailableShipComponents[i].Name, AvailableShipComponents[i].TemplateName, AvailableShipComponents[i].Description, TooltipExtension);
                    }
                    ImGui.TableNextColumn();
                    ImGui.Text(design.ComponentType);
                    ImGui.TableNextColumn();
                    ImGui.InvisibleButton($"{i}", new Vector2(4, 8));
                    ImGui.SameLine();
                    if(ImGui.SmallButton("+ Add###add-component-" + i))
                    {
                        ShipDesignUi.AddRow(SelectedComponents, AvailableShipComponents[i]);
                        MarkEdited();
                    }
                }

                ImGui.EndTable();
            }
        }

        internal void GenImage()
        {
            if(_profile == null)
                throw new NullReferenceException();

            RawBmpTextures.CreateTexture(_uiState.ViewPort.Renderer, _profile.DamageProfile, ref _shipImgPtr, SDL.PixelFormat.ARGB8888);
            rawimagewidth = _profile.DamageProfile.Width;
            rawimageheight = _profile.DamageProfile.Height;
            _imagecreated = true;
        }

        /// <summary>
        /// Height of the Statistics band: its header plus the taller half of the sections, capped at half the
        /// window's content height (the band scrolls past that).
        /// </summary>
        float StatsBandHeight(IReadOnlyList<StatSectionRows> sections, float contentHeight)
        {
            var style = ImGui.GetStyle();
            float header = ImGui.GetTextLineHeightWithSpacing() + style.ItemSpacing.Y;
            float row = ImGui.GetFrameHeight() + style.CellPadding.Y * 2f;
            float wanted = header + ShipDesignUi.TallerHalfRows(sections) * row + style.WindowPadding.Y * 2f;
            return Math.Min(wanted, contentHeight * 0.5f);
        }

        /// <summary>The statistics, split into two side-by-side tables balanced by row count.</summary>
        internal void DisplayStats(IReadOnlyList<StatSectionRows> sections)
        {
            DisplayHelpers.Header("Statistics", "The attributes of the ship are calculated based on the components you have added to the design.");

            int split = ShipDesignUi.SplitSections(sections);
            if (ImGui.BeginTable("DesignStatsHalves", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextColumn();
                DisplayStatsTable("DesignStatsLeft", sections, 0, split);
                ImGui.TableNextColumn();
                DisplayStatsTable("DesignStatsRight", sections, split, sections.Count);
                ImGui.EndTable();
            }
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
                    case StatSection.Power: DisplayPowerStats(); break;
                    case StatSection.Cargo: DisplayCargoStats(); break;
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

        void DisplayCrewStats()
        {
            StatSectionHeader("Crew");

            ImGui.TableNextColumn();
            ImGui.Text("Crew / Bunks");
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
                bool bunkShort = _crewBerths < _designCrew;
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
            ImGui.Text("Officer slots");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Officer slots on the bridge, including the captain's. A bridge with no slot cannot take a captain.");
            ImGui.TableNextColumn();
            bool noSlot = !_designAutomated && _officerSlots < 1;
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
            ImGui.TableNextColumn();
            ImGui.Text("Bubble Sustain");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(bubbleTip);
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Power(_wsc));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(bubbleTip);
        }

        void DisplayPowerStats()
        {
            StatSectionHeader("Power");

            RefreshSolarAt1AU(force: false);
            var power = ShipDesignUi.SummarisePower(_egen, _solarArea, _solarAt1AU, _lifeSupportPower, _auxPower);

            string outputTip = "Generators: " + Stringify.Power(_egen);
            if (double.IsNaN(_solarArea))
                outputTip += "\nSolar: invalid collector data or area overflow.";
            else if (_solarArea > 0)
            {
                outputTip += "\nSolar collectors: " + Stringify.Quantity(_solarArea) + " m²";
                outputTip += double.IsFinite(_solarAt1AU)
                    ? "\n" + SolarOutputLabel(_solarStarName) + ": " + Stringify.Power(_solarAt1AU) + "\n" + SolarOutputTooltip()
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

            string drawTip = "Life support: " + Stringify.Power(_lifeSupportPower)
                + "\n  people capacity " + _lifeSupportCapacity.ToString(Styles.IntFormat)
                + " (crew the bunks hold, plus the captain when a slot exists),"
                + "\n  " + Stringify.Power(_lifeSupportPerCrew) + " per person × "
                + _lifeSupportFactor.ToString(Styles.DecimalFormat) + " life-support factor."
                + "\nComponent loads: " + Stringify.Power(_auxPower);
            foreach (var line in _auxPowerLines)
                drawTip += "\n  " + line;
            drawTip += "\nWarp bubble costs are under Warp.";
            if (power.Deficit)
                drawTip += _solarArea > 0
                    ? "\nDeficit " + Stringify.Power(power.Draw - power.Output) + " even with solar output at 1 AU from " + _solarStarName + "."
                    : "\nDeficit " + Stringify.Power(power.Draw - power.Output) + " with no solar collectors fitted.";
            ImGui.TableNextColumn();
            ImGui.Text("Draw");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(drawTip);
            ImGui.TableNextColumn();
            if (power.Deficit)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
            ImGui.Text(Stringify.Power(power.Draw));
            if (power.Deficit)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(drawTip);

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

            string transferTip = "How quickly this design can move cargo when it is doing the handling.\nRange: " + Stringify.Velocity(_trnge);
            bool noHandling = _trate == 0 || _trnge == 0;
            ImGui.TableNextColumn();
            ImGui.Text("Cargo Transfer Rate");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(transferTip);
            ImGui.TableNextColumn();
            if (noHandling)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
            ImGui.Text(Stringify.Mass(_trate));
            if (noHandling)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(transferTip);
        }

        /// <summary>Warnings, the design's name and flags, why it is invalid, and Save.</summary>
        internal void DisplayDetails()
        {
            // Warp / fuel warnings (red) and crew warnings (amber), wrapped to the panel's full width.
            if (_warpWarnings.Count > 0 || _crewWarnings.Count > 0)
            {
                ImGui.PushTextWrapPos(0f);
                foreach (var warning in _warpWarnings)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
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

            ImGui.Text(_dirty ? "Design Name: *" : "Design Name:");
            if (ImGui.IsItemHovered() && _dirty)
                ImGui.SetTooltip("This design has unsaved changes.");
            if (ImGui.InputText("###Design Name", SelectedDesignName, (uint)SelectedDesignName.Length))
                _dirty = true;
            ImGui.NewLine();
            ImGui.Text("Is Obsolete?");
            if (ImGui.Checkbox("###IsObsolete", ref SelectedDesignObsolete))
                _dirty = true;
            ImGui.Text("Tanker");
            if (ImGui.Checkbox("###Tanker", ref SelectedDesignTanker))
                _dirty = true;
            if (ImGui.IsItemHovered())
            {
                string hint = "Fleet role: park at a survey parent, do not take survey jobs.";
                double hullVol = _workingDesign?.VolumePerUnit ?? 0;
                if (hullVol > 0 && _fuelStoreVolume > 0)
                    hint += $" Fuel tanks are {_fuelStoreVolume / hullVol:P0} of hull volume.";
                ImGui.SetTooltip(hint);
            }

            var invalidReasons = GetInvalidDesignReasons(_massDry, _tn, _ttwr, _egen, _estor, _solarArea);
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

            ImGui.NewLine();
            NewShipButton();
        }

        /// <summary>"Solar Output (1 AU, Sol)".</summary>
        public static string SolarOutputLabel(string starName)
            => string.IsNullOrEmpty(starName) ? "Solar Output (1 AU)" : "Solar Output (1 AU, " + starName + ")";

        string SolarOutputTooltip()
        {
            string where = _solarFromCapital
                ? "the capital's system (" + _solarStarSystemName + "); no system is being viewed"
                : "the system being viewed (" + _solarStarSystemName + ")";
            return "What the fitted collectors absorb 1 AU from " + _solarStarName + " (L = "
                + _solarStarLuminosity.ToString("0.00") + "), the main star of " + where + ".\n"
                + "Uses the star's emission spectrum and each panel's absorption band, as the running ship does.\n"
                + "Output falls with the square of distance and differs around other stars.";
        }

        /// <summary>
        /// Recomputes <see cref="_solarAt1AU"/> when the design changed (<paramref name="force"/>) or the viewed system
        /// changed: the system being viewed, else the capital's (the faction's first colony), its heaviest star.
        /// </summary>
        void RefreshSolarAt1AU(bool force)
        {
            var lifecycle = GameLifecycle.Instance;
            StarSystem? system = lifecycle?.SelectedSystem;
            bool fromCapital = false;
            if (system == null)
            {
                fromCapital = true;
                var capital = _factionInfoDB.Colonies.FirstOrDefault(c => c?.Manager is StarSystem);
                system = capital?.Manager as StarSystem;
            }
            string key = system?.ID ?? "";
            if (!force && key == _solarSystemKey)
                return;
            _solarSystemKey = key;
            _solarFromCapital = fromCapital;
            _solarAt1AU = double.NaN;
            _solarStarName = "";
            _solarStarSystemName = "";
            _solarStarLuminosity = 0;
            if (system == null)
                return;
            var star = MainStar(system);
            if (star == null)
                return;
            int factionId = lifecycle?.Faction?.Id ?? -1;
            _solarStarName = star.GetName(factionId);
            _solarStarSystemName = system.NameDB?.GetName(factionId) ?? _solarStarName;
            _solarStarLuminosity = star.TryGetDataBlob<Pulsar4X.Galaxy.StarInfoDB>(out var info) ? info.Luminosity : 0;
            _solarAt1AU = SolarAtDistance(star, Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, SelectedComponents);
        }

        /// <summary>The system's heaviest star with an emission profile, or null.</summary>
        public static Entity? MainStar(StarSystem system)
            => system.GetStarsSortedByDryMass().FirstOrDefault(s => s.HasDataBlob<Pulsar4X.Sensors.SensorProfileDB>());

        /// <summary>
        /// kW the fitted solar panels absorb at <paramref name="distance_m"/> from <paramref name="star"/>, from its
        /// spectrum, the way EnergyGenHotloopProcessor.SolarAt does for a live ship (one star only):
        /// SensorTools.AttenuatedForDistanceList then AbsorbedPower per panel, times the panel count.
        /// </summary>
        public static double SolarAtDistance(Entity star, double distance_m, IEnumerable<(ComponentDesign design, int count)> components)
        {
            if (!(distance_m > 0) || !star.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var profile))
                return double.NaN;
            var emissions = Pulsar4X.Sensors.SensorTools.AttenuatedForDistanceList(profile, distance_m, 0.1);
            double total = 0;
            foreach (var (design, count) in components)
            {
                if (count <= 0 || design == null || !design.TryGetAttribute<EnergySolarGenerationAtb>(out var panel))
                    continue;
                total += EnergyGenHotloopProcessor.AbsorbedPower(panel, emissions) * count;
            }
            return total;
        }

        private void UpdateShipStats()
        {
            if(!DesignChanged) return;

            if(_armor == null)
                throw new NullReferenceException();

            _profile = new EntityDamageProfileDB(SelectedComponents, (_armor, _armorThickness));
            if(displayimage)
            {
                GenImage();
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

            cstore = StorageSpaceProcessor.CalculatedMaxStorage(_workingDesign);
            var cargoTransfer = StorageSpaceProcessor.CalcRateAndRange(_workingDesign);




            _armorMass = ShipDesign.GetArmorMass(_profile, _factionInfoDB.Data.CargoGoods);
            mass += (long)Math.Round(_armorMass);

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
                    c.count));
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
            _lifeSupportCapacity = crewTotals.PeopleCapacity;
            _lifeSupportPower = _lifeSupportCapacity * _lifeSupportPerCrew * _lifeSupportFactor;
            // The warp check counts life support at the same per-crew rate and closed-loop tech factor as the row
            // above, and warns when a Newtonian engine has no tank for its fuel.
            _warpWarnings = WarpMath.DesignWarpWarnings(SelectedComponents, _lifeSupportFactor, _lifeSupportPerCrew,
                _factionInfoDB.Data.CargoGoods);
            RefreshSolarAt1AU(force: true);

            _auxPower = 0;
            _auxPowerLines = new List<string>();
            foreach (var c in SelectedComponents)
            {
                if (c.count <= 0 || c.design == null)
                    continue;
                if (!c.design.TryGetAttribute<PowerConsumerAtb>(out var consumer) || !(consumer.Draw_kW > 0))
                    continue;
                double draw = consumer.Draw_kW * c.count;
                _auxPower += draw;
                _auxPowerLines.Add($"{c.design.Name} x{c.count}: {Stringify.Power(draw)}");
            }

            _estor = estor;
            _trate = cargoTransfer.rate;
            if(double.IsNaN(cargoTransfer.range))
                _trnge = 0;
            else
                _trnge = cargoTransfer.range;
            //double fuelMass = 0;
            // Reset first, so removing the last tank (or engine) doesn't leave the old capacity showing.
            _fuelType = null;
            _fuelStoreVolume = 0;
            _fuelStoreMass = 0;
            if (thrusterFuel.IsNotNullOrEmpty())
            {
                _fuelType = _factionInfoDB.Data.CargoGoods.GetAny(thrusterFuel);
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

        // The invalid banner and its explanations share the same predicates. Keep strict > 0:
        // !(value > 0) also explains NaN (for example 0 / 0 thrust-to-mass on an empty design).
        // Warp and cargo handling are not validity requirements.
        public static List<string> GetInvalidDesignReasons(double mass, double thrust, double thrustToMass,
            double energyGeneration, double energyStorage, double solarCollectionArea = 0)
        {
            var reasons = new List<string>();
            if (!(mass > 0))
                reasons.Add("Design mass must be greater than zero.");
            if (!(thrust > 0))
                reasons.Add("Newtonian thrust must be greater than zero.");
            if (!(thrustToMass > 0))
                reasons.Add("Thrust-to-mass ratio must be greater than zero.");
            if (!(energyGeneration > 0) && !(solarCollectionArea > 0))
                reasons.Add(double.IsNaN(solarCollectionArea)
                    ? "Solar collector data is invalid or its total area overflows. Check the panel designs."
                    : "Add a working generator or solar collector to generate energy.");
            if (!(energyStorage > 0))
                reasons.Add("Energy storage must be greater than zero.");
            return reasons;
        }

        internal bool CheckDisplayImage(float maxwidth, float maxheight, float checkwidth)
        {
            if (_shipImgPtr != IntPtr.Zero && displayimage)
            {

                maxwidth = ImGui.GetWindowWidth();// ImGui.GetColumnWidth();;//
                int maxheightint = (int)(maxheight / 4);
                maxheight = maxheightint * 4;//ImGui.GetWindowHeight() * _imageratio;
                float scalew = 1;
                float scaleh = 1;
                float scale;
                scalew = maxwidth / rawimagewidth;
                scaleh = maxheight / rawimageheight;

                scale = Math.Min(scaleh, scalew);

                if (rawimagewidth * scale < checkwidth)
                {
                    return true;
                }
            }
            return false;
        }

        internal void DisplayImage(float maxwidth, float maxheight)
        {
            if (_shipImgPtr != IntPtr.Zero && displayimage)
            {
                int maxheightint = (int)(maxheight / 4);
                maxheight = maxheightint*4;//ImGui.GetWindowHeight() * _imageratio;
                float scalew = 1;
                float scaleh = 1;
                float scale;

                scalew = maxwidth / rawimagewidth;
                scaleh = maxheight / rawimageheight;

                scale = Math.Min(scaleh, scalew);

                ImGui.Image(_shipImgPtr.ToTextureRef(), new System.Numerics.Vector2(rawimagewidth * scale, rawimageheight * scale));
            }
        }
    }
}
