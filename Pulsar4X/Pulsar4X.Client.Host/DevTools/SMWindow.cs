using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.People;
using SDL3;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Space Master mode's window. Tabs: Entities (the selected system's entities, searchable, one opens in the entity inspector),
    /// Unlocks (a faction's techs, component templates, cargo types and goods, armour and industry types, locked or not, with
    /// Unlock, Unlock all shown, and a tech's next level; <see cref="SpaceMasterUnlocks"/>), Spawn Ship (any design for any
    /// faction, at the owner's or other tech levels, in orbit, at a position and velocity, a Lagrange point or a jump point) and
    /// Edit Ship (fuel, health, crew, name, owner, fleet, cargo, orbit or velocity of the selected ship); both use
    /// <see cref="SpaceMasterShips"/>. Shown only while SM mode is on.
    /// </summary>
    public class SMWindow : UniquePulsarGuiWindow<SMWindow>
    {
        private Game? _game;
        private StarSystem? _currentSystem;

        // Entities tab
        private Entity[] _systemEntities = Array.Empty<Entity>();
        private string[] _systemEntityNames = Array.Empty<string>();
        private string[] _systemEntityFactions = Array.Empty<string>();
        private int _selectedEntityId = -1;
        private bool _entityInspectorWindow;
        private string _entitySearch = "";

        // Unlocks tab
        private int _unlockFactionId = -1;
        private SpaceMasterUnlocks.Kind _unlockKind = SpaceMasterUnlocks.Kind.Tech;
        private SpaceMasterUnlocks.Show _unlockShow = SpaceMasterUnlocks.Show.All;
        private string _unlockSearch = "";
        private string _lastAction = "";

        Entity? SelectedEntity => _systemEntities.FirstOrDefault(e => e.Id == _selectedEntityId);

        /// <summary>A tab to bring to the front on the next frame (screenshots, autotests).</summary>
        internal string? OpenTab;
        ImGuiTabItemFlags TabFlags(string tab) => OpenTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        /// <summary>The design picked in the Spawn tab, by its spawn list key (<see cref="SpaceMasterDesigns"/>).</summary>
        internal string SpawnDesignKey { get => _spawnDesignKey; set => _spawnDesignKey = value; }
        /// <summary>The ship the Edit tab edits.</summary>
        internal int EditShipId { get => _editShipId; set => _editShipId = value; }

        private SMWindow()
        {
            HardRefresh();

            _uiState.OnStarSystemChanged += state =>
            {
                _selectedEntityId = -1;
                _entityInspectorWindow = false;
                ClearOrbitPreview();
                _picking = null;
                HardRefresh();
            };
            if (_uiState.ViewPort is PulsarMainWindow mainWin)
            {
                mainWin.MouseButtonDownOccured += (_, e) => (_downX, _downY) = (e.Button.X, e.Button.Y);
                mainWin.MouseButtonUpOccured += (_, e) => MapClicked(e);
            }
        }

        //TODO auth of some kind.
        public static SMWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<SMWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new SMWindow());
        }

        // A hosted or joined game has no local engine Game. Clear the lists and leave the
        // window usable rather than throwing (GetInstance and system changes both run this).
        internal void HardRefresh()
        {
            _game = GameLifecycle.Instance?.Game;
            _catalog = null;
            _currentSystem = _game != null ? GameLifecycle.Instance?.SelectedSystem : null;
            _systemEntities = _currentSystem?.GetAllEntites().ToArray() ?? Array.Empty<Entity>();
            _systemEntityNames = new string[_systemEntities.Length];
            _systemEntityFactions = new string[_systemEntities.Length];
            for (int i = 0; i < _systemEntities.Length; i++)
            {
                var entity = _systemEntities[i];
                _systemEntityNames[i] = entity.TryGetDataBlob<NameDB>(out var name) ? name.OwnersName : $"(unnamed {entity.Id})";
                _systemEntityFactions[i] = entity.GetFactionName();
            }
            if (_unlockFactionId < 0 || _game?.Factions.ContainsKey(_unlockFactionId) != true)
                _unlockFactionId = _game != null && _game.Factions.ContainsKey(_uiState.FactionId) ? _uiState.FactionId : -1;
        }

        internal bool HasLocalGame => _game != null;
        internal int CachedEntityCount => _systemEntities.Length;

        internal const string RemoteSessionNote = "SM debug view needs a local game; use the host's SM view";

        internal override void Display()
        {
            _previewPlacement = null;
            if (!_uiState.SMenabled)
            {
                ClearOrbitPreview();
                _picking = null;
                return;
            }

            ImGui.SetNextWindowSize(new System.Numerics.Vector2(860, 700), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Space Master", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    if (_game == null)
                    {
                        ImGui.TextWrapped(RemoteSessionNote);
                        return;
                    }

                    ImGui.Text(_currentSystem != null ? _currentSystem.NameDB.DefaultName : "No system selected");
                    ImGui.SameLine();
                    ImGui.TextColored(Styles.DescriptiveColor, _game.TimePulse.GameGlobalDateTime.ToString("yyyy-MM-dd HH:mm"));
                    ImGui.SameLine(ImGui.GetContentRegionAvail().X - 60);
                    if (ImGui.Button("Refresh"))
                        HardRefresh();

                    if (ImGui.BeginTabBar("##sm-tabs"))
                    {
                        if (TabItem.Begin("Entities", TabFlags("Entities")))
                        {
                            DisplayEntities();
                            ImGui.EndTabItem();
                        }
                        if (TabItem.Begin("Unlocks", TabFlags("Unlocks")))
                        {
                            DisplayUnlocks();
                            ImGui.EndTabItem();
                        }
                        if (TabItem.Begin("Spawn Ship", TabFlags("Spawn Ship")))
                        {
                            DisplaySpawn();
                            ImGui.EndTabItem();
                        }
                        if (TabItem.Begin("Edit Ship", TabFlags("Edit Ship")))
                        {
                            DisplayEdit();
                            ImGui.EndTabItem();
                        }
                        ImGui.EndTabBar();
                        OpenTab = null;
                    }
                }
            }
            // Shown while the Spawn or Edit tab shows a placement; gone when the tab, the window or SM mode closes.
            if (!IsActive)
            {
                _previewPlacement = null;
                _picking = null;
            }
            ShowOrbitPreview();

            if (_entityInspectorWindow && SelectedEntity is { } selected)
            {
                EntityInspector.Begin(selected);
            }
        }

        void DisplayEntities()
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##sm-entity-search", "Search name or faction", ref _entitySearch, 128);

            var shown = new List<int>();
            for (int i = 0; i < _systemEntities.Length; i++)
            {
                if (_entitySearch.Length == 0
                    || _systemEntityNames[i].Contains(_entitySearch, StringComparison.OrdinalIgnoreCase)
                    || _systemEntityFactions[i].Contains(_entitySearch, StringComparison.OrdinalIgnoreCase))
                    shown.Add(i);
            }
            ImGui.TextColored(Styles.DescriptiveColor, $"{shown.Count} of {_systemEntities.Length} entities. Click one to inspect it.");

            if (ImGui.BeginTable("##sm-entities", 3, Styles.TableFlags | ImGuiTableFlags.ScrollY))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 3);
                ImGui.TableSetupColumn("Faction", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Id", ImGuiTableColumnFlags.WidthFixed, 60);
                ImGui.TableHeadersRow();
                foreach (int i in shown)
                {
                    var entity = _systemEntities[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    bool selected = entity.Id == _selectedEntityId;
                    if (ImGui.Selectable(_systemEntityNames[i] + "##sm-e" + entity.Id, selected, ImGuiSelectableFlags.SpanAllColumns))
                    {
                        _selectedEntityId = selected ? -1 : entity.Id;
                        _entityInspectorWindow = !selected;
                    }
                    ImGui.TableNextColumn();
                    ImGui.Text(_systemEntityFactions[i]);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Styles.DescriptiveColor, entity.Id.ToString());
                }
                ImGui.EndTable();
            }
        }

        void DisplayUnlocks()
        {
            var factions = _game!.Factions.Values
                .Where(f => f.IsValid && f.HasDataBlob<FactionInfoDB>())
                .OrderBy(f => f.Id)
                .ToList();
            if (factions.Count == 0)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "No factions.");
                return;
            }
            var faction = factions.FirstOrDefault(f => f.Id == _unlockFactionId) ?? factions[0];
            _unlockFactionId = faction.Id;

            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Faction", FactionName(faction)))
            {
                foreach (var f in factions)
                {
                    if (ImGui.Selectable(FactionName(f) + "##sm-f" + f.Id, f.Id == _unlockFactionId))
                        _unlockFactionId = f.Id;
                }
                ImGui.EndCombo();
            }
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;

            ImGui.SameLine();
            ImGui.SetNextItemWidth(180);
            if (ImGui.BeginCombo("Kind", SpaceMasterUnlocks.KindNames[(int)_unlockKind]))
            {
                foreach (SpaceMasterUnlocks.Kind kind in Enum.GetValues(typeof(SpaceMasterUnlocks.Kind)))
                {
                    var (open, total) = SpaceMasterUnlocks.Count(data, kind);
                    if (ImGui.Selectable($"{SpaceMasterUnlocks.KindNames[(int)kind]} ({open}/{total})", kind == _unlockKind))
                        _unlockKind = kind;
                }
                ImGui.EndCombo();
            }

            ImGui.SetNextItemWidth(220);
            ImGui.InputTextWithHint("##sm-unlock-search", "Search name or id", ref _unlockSearch, 128);
            ImGui.SameLine();
            foreach (SpaceMasterUnlocks.Show show in Enum.GetValues(typeof(SpaceMasterUnlocks.Show)))
            {
                if (ImGui.RadioButton(show.ToString() + "##sm-show", _unlockShow == show))
                    _unlockShow = show;
                ImGui.SameLine();
            }
            ImGui.NewLine();

            List<SpaceMasterUnlocks.Row> rows;
            try
            {
                rows = SpaceMasterUnlocks.Rows(data, _unlockKind, _unlockSearch, _unlockShow);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // The simulation thread unlocked something mid-read: show it next frame.
                return;
            }

            var (unlocked, all) = SpaceMasterUnlocks.Count(data, _unlockKind);
            int lockedShown = rows.Count(r => !r.Unlocked);
            ImGui.Text($"{unlocked} of {all} unlocked.");
            ImGui.SameLine();
            if (lockedShown == 0)
                ImGui.BeginDisabled();
            if (ImGui.Button($"Unlock all shown ({lockedShown})"))
            {
                int done = SpaceMasterUnlocks.UnlockAll(data, rows);
                _lastAction = $"Unlocked {done} for {FactionName(faction)}.";
            }
            if (lockedShown == 0)
                ImGui.EndDisabled();
            if (_lastAction.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, _lastAction);
            }

            bool tech = _unlockKind == SpaceMasterUnlocks.Kind.Tech;
            if (ImGui.BeginTable("##sm-unlocks", tech ? 5 : 4, Styles.TableFlags | ImGuiTableFlags.ScrollY))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 3);
                ImGui.TableSetupColumn("Id", ImGuiTableColumnFlags.WidthStretch, 3);
                if (tech)
                    ImGui.TableSetupColumn("Level", ImGuiTableColumnFlags.WidthFixed, 50);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableHeadersRow();
                foreach (var row in rows)
                {
                    ImGui.PushID(row.Id);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Text(string.IsNullOrEmpty(row.Name) ? row.Id : row.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Styles.DescriptiveColor, row.Id);
                    if (tech)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text($"{row.Level}/{row.MaxLevel}");
                    }
                    ImGui.TableNextColumn();
                    if (row.Unlocked)
                        ImGui.TextColored(Styles.GoodColor, "Unlocked");
                    else
                        ImGui.TextColored(Styles.MediocreColor, "Locked");
                    ImGui.TableNextColumn();
                    if (!row.Unlocked)
                    {
                        if (ImGui.SmallButton("Unlock") && SpaceMasterUnlocks.Unlock(data, row))
                            _lastAction = $"Unlocked {row.Name} for {FactionName(faction)}.";
                    }
                    else if (row.CanResearch)
                    {
                        if (ImGui.SmallButton("Research +1") && SpaceMasterUnlocks.ResearchLevel(data, row))
                            _lastAction = $"{row.Name} is now level {row.Level + 1} for {FactionName(faction)}.";
                    }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
        }

        // ---- Spawn Ship and Edit Ship tabs (SpaceMasterShips) ----

        // In process the space master's password is empty; a networked client would get its token from the server.
        AuthenticationToken SmToken => new(_game!.SpaceMaster);

        List<Entity> Factions() => _game!.Factions.Values
            .Where(f => f.IsValid && f.HasDataBlob<FactionInfoDB>())
            .OrderBy(f => f.Id)
            .ToList();

        bool FactionCombo(string label, ref int factionId)
        {
            bool changed = false;
            var factions = Factions();
            int currentId = factionId;
            var current = factions.FirstOrDefault(f => f.Id == currentId);
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo(label, current != null ? FactionName(current) : "(pick a faction)"))
            {
                foreach (var f in factions)
                {
                    if (ImGui.Selectable(FactionName(f) + "##" + label + f.Id, f.Id == factionId))
                    {
                        factionId = f.Id;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        void PlacementControls(string id, ref SpawnPlacementKind kind, ref int referenceId)
        {
            foreach (SpawnPlacementKind k in Enum.GetValues(typeof(SpawnPlacementKind)))
            {
                if (ImGui.RadioButton(k + "##" + id, kind == k))
                    kind = k;
                ImGui.SameLine();
            }
            ImGui.NewLine();

            var references = (kind == SpawnPlacementKind.JumpPoint
                    ? _currentSystem?.GetAllEntitiesWithDataBlob<JumpPointDB>()
                    : _currentSystem?.GetAllEntitiesWithDataBlob<MassVolumeDB>().Where(e => e.HasDataBlob<SystemBodyInfoDB>() || e.HasDataBlob<StarInfoDB>()).ToList())
                ?? new List<Entity>();
            int currentId = referenceId;
            var reference = references.FirstOrDefault(e => e.Id == currentId);
            ImGui.SetNextItemWidth(250);
            if (ImGui.BeginCombo((kind == SpawnPlacementKind.JumpPoint ? "Jump point" : "Body") + "##" + id, reference?.GetDefaultName() ?? "(pick one)"))
            {
                foreach (var e in references)
                {
                    if (ImGui.Selectable(e.GetDefaultName() + "##" + id + e.Id, e.Id == referenceId))
                        referenceId = e.Id;
                }
                ImGui.EndCombo();
            }

            switch (kind)
            {
                case SpawnPlacementKind.Orbit:
                    ImGui.SetNextItemWidth(150);
                    ImGui.InputDouble("Periapsis altitude (km)##" + id, ref _periAlt_km);
                    ImGui.SetNextItemWidth(150);
                    ImGui.InputDouble("Apoapsis altitude (km)##" + id, ref _apoAlt_km);
                    ImGui.SetNextItemWidth(150);
                    ImGui.InputDouble("Inclination (deg)##" + id, ref _inclination_deg);
                    ImGui.Checkbox("Retrograde##" + id, ref _retrograde);
                    break;
                case SpawnPlacementKind.PositionVelocity:
                    ImGui.SetNextItemWidth(300);
                    ImGui.InputFloat3("Position from body (km)##" + id, ref _position_km);
                    ImGui.SetNextItemWidth(300);
                    ImGui.InputFloat3("Velocity (m/s)##" + id, ref _velocity_ms);
                    break;
                case SpawnPlacementKind.Lagrange:
                    ImGui.SetNextItemWidth(150);
                    DotSlider.SliderInt("Lagrange point (L)##" + id, ref _lagrangePoint, 1, 5);
                    break;
            }
        }

        ShipPlacement? Placement(SpawnPlacementKind kind, int referenceId)
        {
            if (!_game!.GlobalManager.TryGetGlobalEntityById(referenceId, out var reference))
                return null;
            return kind switch
            {
                SpawnPlacementKind.Orbit => ShipPlacement.Orbit(reference, _periAlt_km * 1000, _apoAlt_km * 1000, _inclination_deg, _retrograde),
                SpawnPlacementKind.PositionVelocity => ShipPlacement.At(reference,
                    new Orbital.Vector3(_position_km.X * 1000.0, _position_km.Y * 1000.0, _position_km.Z * 1000.0),
                    new Orbital.Vector3(_velocity_ms.X, _velocity_ms.Y, _velocity_ms.Z)),
                SpawnPlacementKind.Lagrange => ShipPlacement.Lagrange(reference, _lagrangePoint),
                _ => ShipPlacement.AtJumpPoint(reference),
            };
        }

        // Placement inputs, shared by both tabs.
        private double _periAlt_km = 500, _apoAlt_km = 500, _inclination_deg;
        private bool _retrograde;
        private System.Numerics.Vector3 _position_km = new(10000, 0, 0), _velocity_ms;
        private int _lagrangePoint = 4;

        // Spawn tab
        private int _spawnOwnerId = -1;
        private string _spawnDesignKey = "";
        private string _spawnDesignSearch = "";
        private SpawnTechPreset _spawnTechPreset = SpawnTechPreset.SameAsOwner;
        private readonly Dictionary<string, int> _techOverrides = new();
        private string _techSearch = "";
        private string _spawnName = "";
        private SpawnPlacementKind _spawnKind = SpawnPlacementKind.Orbit;
        private int _spawnReferenceId = -1;
        private string _spawnResult = "";
        private List<SpawnDesignEntry>? _catalog;
        private SpawnDesignSource? _spawnSourceFilter;
        private bool _spawnHeldByOwner;

        // The chosen design as it would spawn, and its 3D figure (the ship designer's 3D view).
        private string _previewKey = "";
        private ShipDesign? _previewDesign;
        private ReplayModel3D? _previewModel;
        private string _previewError = "";
        private readonly Model3DView _previewView = new();

        void DisplayPreview(SpawnDesignEntry? row)
        {
            if (row == null)
            {
                Kit.Small("Pick a design to see it here.");
                return;
            }
            string key = $"{row.Key}|{_spawnOwnerId}|{_spawnTechPreset}|{string.Join(",", _techOverrides.Select(t => t.Key + "=" + t.Value))}";
            bool fresh = key != _previewKey;
            if (fresh)
            {
                _previewKey = key;
                _previewError = "";
                _previewModel = null;
                try
                {
                    _previewDesign = SpaceMasterDesigns.Build(_game!, row, _spawnOwnerId, _spawnTechPreset, _techOverrides);
                    var scene = ShipSceneBuilder.BuildForDesign(_previewDesign, _game!.StartingGameData);
                    _previewModel = scene != null ? DesignModel3D.From(scene) : null;
                }
                catch (Exception ex)
                {
                    _previewDesign = null;
                    _previewError = ex.Message;
                }
            }

            Kit.Title(row.Name);
            Kit.Pill(row.Kind.ToString(), row.Kind == SpawnDesignSource.Stock ? Kit.Accent : row.Kind == SpawnDesignSource.Saved ? Kit.Warning : Kit.Teal);
            if (row.ScenarioStart)
            {
                ImGui.SameLine();
                Kit.Pill("Scenario start", Kit.Violet);
            }
            if (row.Obsolete)
            {
                ImGui.SameLine();
                Kit.Pill("Obsolete", Kit.Faint);
            }
            Kit.Wrapped(row.Source, Kit.Muted, Kit.SmallPx);
            if (_previewDesign == null)
            {
                Kit.Wrapped("Cannot build it: " + _previewError, Kit.Danger);
                return;
            }
            var design = _previewDesign;
            float width = ImGui.GetContentRegionAvail().X;
            // Item 47 R3: the ship first and big, seen from the side and a little above, its length filling most of the width (or its
            // girth the height, for a short wide one), rather than the designer's corner view, which left a long ship small.
            if (_previewModel != null)
            {
                var size = new System.Numerics.Vector2(width, Math.Max(200, 0.58f * ImGui.GetContentRegionAvail().Y));
                _previewView.Display("sm-spawn-3d", _previewModel, size, design.Name, fresh);
                if (fresh)
                {
                    var camera = _previewView.Camera;
                    var (min, max) = XRayRenderer.Bounds(_previewModel);
                    var extent = max - min;
                    float tan = MathF.Tan(camera.FovDeg * MathF.PI / 360f), aspect = size.X / Math.Max(1f, size.Y - 30);
                    float along = 0.75f * Math.Max(extent.X, 1f) / (tan * aspect), round = 0.8f * Math.Max(extent.Y, extent.Z) / tan;
                    camera.Target = (min + max) * 0.5f;
                    camera.Distance = Math.Max(Math.Max(along, round), 2.5f);
                    camera.SetView(100f, 18f);
                }
            }
            if (ImGui.BeginTable("##sm-preview-stats", 4, ImGuiTableFlags.SizingStretchProp))
            {
                foreach (var (a, av, b, bv) in new[]
                {
                    ("Role", SpaceMasterDesigns.RoleOf(design), "Mass", $"{design.MassPerUnit / 1000.0:N1} t"),
                    ("Crew", design.CrewReq.ToString(), "Armour", $"{design.Armor.type?.Name ?? "none"} {Pulsar4X.Api.ArmorLabel.Of(design.Armor.thickness, design.ArmorTopBottomMm)}"),
                })
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Kit.Muted, a);
                    ImGui.TableNextColumn();
                    ImGui.Text(av);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Kit.Muted, b);
                    ImGui.TableNextColumn();
                    ImGui.Text(bv);
                }
                ImGui.EndTable();
            }
            var main = design.Components.OrderByDescending(c => c.design.MassPerUnit * c.count).Take(6).Select(c => $"{c.count} x {c.design.Name}");
            Kit.Wrapped("Main components: " + string.Join(", ", main), Kit.Text, Kit.SmallPx);
        }

        // ---- Orbit preview on the map and picking a spot on the map ----

        const string PreviewWidgetKey = "sm-orbit-preview";
        private OrbitOrderIcon? _previewIcon;
        private int _previewIconParentId = -1;
        // Set each frame by the tab that shows a placement; the map shows it while set.
        private (ShipPlacement placement, double mass_kg)? _previewPlacement;
        // The tab whose placement the next map click sets ("spawn" or "edit"), or null.
        private string? _picking;
        private float _downX, _downY;
        private int _lastPrimaryId = -1;

        void ShowOrbitPreview()
        {
            var map = _uiState.SelectedSysMapRender;
            if (map == null)
                return;
            if (_previewPlacement is not { } shown || shown.placement.Kind == SpawnPlacementKind.JumpPoint || _currentSystem == null)
            {
                ClearOrbitPreview();
                return;
            }
            try
            {
                var (parent, elements, position) = SpaceMasterShips.PreviewOrbit(_game!, shown.placement, shown.mass_kg, _game!.TimePulse.GameGlobalDateTime);
                if (_previewIcon == null || _previewIconParentId != parent.Id)
                {
                    double soi = parent.GetSOI_m();
                    double radius = parent.TryGetDataBlob<MassVolumeDB>(out var body) ? body.RadiusInM : 0;
                    _previewIcon = new OrbitOrderIcon(new SnapshotPosition(_uiState, _currentSystem.ID, parent.Id), double.IsInfinity(soi) ? 0 : soi, radius)
                    {
                        Red = 255, Grn = 200, Blu = 60,
                    };
                    _previewIconParentId = parent.Id;
                }
                _previewIcon.SetParametersFromKeplerElements(elements, position);
                map.UIWidgets[PreviewWidgetKey] = _previewIcon;
            }
            catch (Exception)
            {
                // No orbit to show (a position outside the body's sphere of influence throws a plain Exception in OrbitDB.FromVector).
                ClearOrbitPreview();
            }
        }

        void ClearOrbitPreview()
        {
            _uiState.SelectedSysMapRender?.UIWidgets.Remove(PreviewWidgetKey);
            _previewIcon = null;
            _previewIconParentId = -1;
        }

        void PickButton(string id)
        {
            bool armed = _picking == id;
            if (Kit.Button((armed ? "Click the map… (cancel)" : "Pick on map") + "##pick-" + id, armed ? Kit.Tone.Primary : Kit.Tone.Secondary))
                _picking = armed ? null : id;
            if (ImGui.IsItemHovered())
                Kit.Tip("Click a spot on the map to place the ship there, on a circular orbit round the chosen body. Other map clicks are not changed.");
        }

        // One left click on the map (not a drag, not on a window) while picking sets the placement there.
        void MapClicked(SDL.Event e)
        {
            if (_picking == null || e.Button.Button != 1 || !_uiState.SMenabled || _game == null)
                return;
            float dx = e.Button.X - _downX, dy = e.Button.Y - _downY;
            if (dx * dx + dy * dy > 25)
                return;
            int referenceId = _picking == "spawn" ? _spawnReferenceId : _editReferenceId;
            if (!_game.GlobalManager.TryGetGlobalEntityById(referenceId, out var body)
                || !body.TryGetDataBlob<PositionDB>(out var bodyPosition) || !body.TryGetDataBlob<MassVolumeDB>(out var bodyMass))
                return;
            var relative = _uiState.Camera.WorldCoordinate_m(e.Button.X, e.Button.Y) - bodyPosition.AbsolutePosition;
            relative = new Orbital.Vector3(relative.X, relative.Y, 0);
            double r = relative.Length();
            if (r <= bodyMass.RadiusInM)
                return;
            double speed = Math.Sqrt(Orbital.GeneralMath.StandardGravitationalParameter(bodyMass.MassDry) / r);
            _position_km = new System.Numerics.Vector3((float)(relative.X / 1000), (float)(relative.Y / 1000), 0);
            _velocity_ms = new System.Numerics.Vector3((float)(-relative.Y / r * speed), (float)(relative.X / r * speed), 0);
            string note = r > body.GetSOI_m() ? $"That spot is outside {body.GetDefaultName()}'s sphere of influence: no orbit round it there." : "";
            if (_picking == "spawn")
            {
                _spawnKind = SpawnPlacementKind.PositionVelocity;
                _spawnResult = note;
            }
            else
            {
                _editKind = SpawnPlacementKind.PositionVelocity;
                _editResult = note;
            }
            _picking = null;
            // A ship icon under the click may have been selected: that does not change the ship being edited.
            _lastPrimaryId = _uiState.PrimaryEntity?.Id ?? -1;
        }

        void DisplaySpawn()
        {
            if (_spawnOwnerId < 0 || !_game!.Factions.ContainsKey(_spawnOwnerId))
                _spawnOwnerId = _unlockFactionId;
            if (FactionCombo("Owner", ref _spawnOwnerId))
                _techOverrides.Clear();
            if (!_game!.Factions.TryGetValue(_spawnOwnerId, out var owner) || !owner.TryGetDataBlob<FactionInfoDB>(out var ownerInfo))
                return;

            // Every design from everywhere (stock, every faction's, saved ones waiting on research), one row each; no research rule.
            _catalog ??= SpaceMasterDesigns.Catalog(_game);
            var chosen = _catalog.FirstOrDefault(d => d.Key == _spawnDesignKey);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##sm-design-search", "Search design name or source", ref _spawnDesignSearch, 64);
            if (Kit.Chip("All##sm-src", _spawnSourceFilter == null, _catalog.Count))
                _spawnSourceFilter = null;
            foreach (SpawnDesignSource source in Enum.GetValues(typeof(SpawnDesignSource)))
            {
                ImGui.SameLine();
                if (Kit.Chip(source + "##sm-src", _spawnSourceFilter == source, _catalog.Count(d => d.Kind == source)))
                    _spawnSourceFilter = source;
            }
            ImGui.SameLine();
            ImGui.Checkbox("Held by owner##sm-src", ref _spawnHeldByOwner);
            var shown = _catalog.Where(d => (_spawnSourceFilter == null || d.Kind == _spawnSourceFilter)
                    && (!_spawnHeldByOwner || d.HolderFactionIds.Contains(_spawnOwnerId))
                    && (_spawnDesignSearch.Length == 0 || d.Name.Contains(_spawnDesignSearch, StringComparison.OrdinalIgnoreCase)
                        || d.Source.Contains(_spawnDesignSearch, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // Item 47 R3: one row per design, its name on one line and its source wrapped under it, so neither is cut off.
            float height = 440;
            if (ImGui.BeginChild("##sm-design-list", new System.Numerics.Vector2(ImGui.GetContentRegionAvail().X * 0.42f, height), ImGuiChildFlags.Borders))
            {
                if (ImGui.BeginTable("##sm-designs", 1, Styles.TableFlags | ImGuiTableFlags.ScrollY))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn($"Design and source ({shown.Count})", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableHeadersRow();
                    foreach (var d in shown)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        if (ImGui.Selectable(d.Name + "##" + d.Key, d.Key == _spawnDesignKey, ImGuiSelectableFlags.SpanAllColumns))
                            _spawnDesignKey = d.Key;
                        if (ImGui.IsItemHovered())
                            Kit.Tip(d.Name + "\n" + d.Source);
                        Kit.Wrapped(d.Source, d.Kind == SpawnDesignSource.Saved ? Kit.Warning : Kit.Muted, Kit.SmallPx);
                    }
                    ImGui.EndTable();
                }
            }
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("##sm-design-preview", new System.Numerics.Vector2(0, height), ImGuiChildFlags.Borders))
                DisplayPreview(chosen);
            ImGui.EndChild();

            ImGui.Text("Tech levels:");
            ImGui.SameLine();
            if (ImGui.RadioButton("Same as owner", _spawnTechPreset == SpawnTechPreset.SameAsOwner))
                _spawnTechPreset = SpawnTechPreset.SameAsOwner;
            ImGui.SameLine();
            if (ImGui.RadioButton("Maximum", _spawnTechPreset == SpawnTechPreset.Maximum))
                _spawnTechPreset = SpawnTechPreset.Maximum;
            ImGui.SameLine();
            ImGui.TextColored(Styles.DescriptiveColor, $"{_techOverrides.Count} override(s)");
            if (ImGui.CollapsingHeader("Per-tech overrides"))
            {
                ImGui.SetNextItemWidth(220);
                ImGui.InputTextWithHint("##sm-tech-search", "Search tech", ref _techSearch, 64);
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear overrides"))
                    _techOverrides.Clear();
                var techs = ownerInfo.Data.Techs.Values.Concat(ownerInfo.Data.LockedTechs.Values)
                    .Where(t => t.MaxLevel > 0 && t.Design == null) // not a component design's own research
                    .Where(t => _techSearch.Length == 0 || (t.Name ?? t.UniqueID).Contains(_techSearch, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(t => t.Name)
                    .Take(200)
                    .ToList();
                if (ImGui.BeginTable("##sm-tech-overrides", 3, Styles.TableFlags | ImGuiTableFlags.ScrollY, new System.Numerics.Vector2(0, 160)))
                {
                    ImGui.TableSetupColumn("Tech", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Owner", ImGuiTableColumnFlags.WidthFixed, 50);
                    ImGui.TableSetupColumn("Override", ImGuiTableColumnFlags.WidthFixed, 160);
                    ImGui.TableHeadersRow();
                    foreach (var tech in techs)
                    {
                        ImGui.PushID(tech.UniqueID);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.Text(tech.Name ?? tech.UniqueID);
                        ImGui.TableNextColumn();
                        ImGui.Text($"{tech.Level}/{tech.MaxLevel}");
                        ImGui.TableNextColumn();
                        bool on = _techOverrides.TryGetValue(tech.UniqueID, out int level);
                        if (ImGui.Checkbox("##on", ref on))
                        {
                            if (on) _techOverrides[tech.UniqueID] = tech.Level;
                            else _techOverrides.Remove(tech.UniqueID);
                        }
                        if (on)
                        {
                            ImGui.SameLine();
                            ImGui.SetNextItemWidth(110);
                            if (DotSlider.SliderInt("##lvl", ref level, 0, tech.MaxLevel))
                                _techOverrides[tech.UniqueID] = level;
                        }
                        ImGui.PopID();
                    }
                    ImGui.EndTable();
                }
            }

            ImGui.Separator();
            PlacementControls("spawn", ref _spawnKind, ref _spawnReferenceId);
            PickButton("spawn");
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("Name##sm-spawn", "(random)", ref _spawnName, 64);

            if (Placement(_spawnKind, _spawnReferenceId) is { } preview)
                _previewPlacement = (preview, _previewDesign?.MassPerUnit ?? 100_000);

            bool ready = chosen != null && _spawnReferenceId >= 0;
            if (Kit.Button("Spawn##sm-spawn", Kit.Tone.Primary, enabled: ready))
            {
                try
                {
                    var placement = Placement(_spawnKind, _spawnReferenceId);
                    // The engine builds the design from the list's key: any design at any tech, for any faction.
                    var ship = placement == null ? null : SpaceMasterShips.Spawn(_game, SmToken, chosen!.Key, _spawnOwnerId, _spawnTechPreset,
                        new Dictionary<string, int>(_techOverrides), placement, _spawnName.Length > 0 ? _spawnName : null);
                    _spawnResult = ship != null ? $"Spawned {ship.GetDefaultName()} for {FactionName(owner)}." : "Refused.";
                    if (ship != null)
                    {
                        _editShipId = ship.Id;
                        _catalog = null;
                        HardRefresh();
                    }
                }
                catch (Exception ex)
                {
                    _spawnResult = "Could not spawn: " + ex.Message;
                }
            }
            if (_spawnResult.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, _spawnResult);
            }
        }

        // Edit tab
        private int _editShipId = -1;
        private float _editFuel = 1, _editHealth = 1, _editArmor = 1;
        private int _editCaptainId = -1;
        private int _lastEntitiesPick = -1;
        private int _editCrew;
        private int _editOwnerId = -1;
        private string _editName = "";
        private int _editFleetId = -1;
        private string _editCargoId = "";
        private int _editCargoUnits;
        private SpawnPlacementKind _editKind = SpawnPlacementKind.Orbit;
        private int _editReferenceId = -1;
        private string _editResult = "";

        void DisplayEdit()
        {
            // A ship newly picked on the map or in the Entities tab, else the one edited last (or the last one spawned).
            int primary = _uiState.PrimaryEntity?.Id ?? -1;
            foreach (int id in new[] { primary != _lastPrimaryId ? primary : -1, _selectedEntityId != _lastEntitiesPick ? _selectedEntityId : -1 })
            {
                if (_game!.GlobalManager.TryGetGlobalEntityById(id, out var picked) && picked.HasDataBlob<ShipInfoDB>())
                {
                    _editShipId = id;
                    break;
                }
            }
            _lastPrimaryId = primary;
            _lastEntitiesPick = _selectedEntityId;
            if (!_game!.GlobalManager.TryGetGlobalEntityById(_editShipId, out var ship) || !ship.IsValid || !ship.HasDataBlob<ShipInfoDB>())
            {
                ImGui.TextColored(Styles.DescriptiveColor, "Select a ship on the map or in the Entities tab.");
                return;
            }

            ImGui.Text($"{ship.GetDefaultName()} ({FactionName(ship.GetFactionOwner)}), id {ship.Id}");
            if (ship.TryGetDataBlob<ShipCrewDB>(out var crewDB))
            {
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, $"crew {crewDB.Aboard}");
            }

            void Apply(ShipEdit edit)
            {
                try
                {
                    _editResult = SpaceMasterShips.Edit(_game!, SmToken, ship, edit) ? "Done: " + edit.Result + "." : "Refused.";
                }
                catch (Exception ex)
                {
                    _editResult = "Could not edit: " + ex.Message;
                }
                HardRefresh();
            }

            ImGui.SetNextItemWidth(150);
            DotSlider.SliderFloat("Fuel##sm-edit", ref _editFuel, 0, 1, "%.2f");
            ImGui.SameLine();
            if (ImGui.SmallButton("Set fuel")) Apply(new ShipEdit { FuelFraction = _editFuel });

            ImGui.SetNextItemWidth(150);
            DotSlider.SliderFloat("Component health##sm-edit", ref _editHealth, 0, 1, "%.2f");
            ImGui.SameLine();
            if (ImGui.SmallButton("Set health")) Apply(new ShipEdit { ComponentHealth = _editHealth });
            ImGui.SameLine();
            if (ImGui.SmallButton("Repair all")) Apply(new ShipEdit { ComponentHealth = 1, ArmorHealth = 1 });
            if (ImGui.IsItemHovered())
                Kit.Tip("Every component back to full health and every hull armour plate whole, as a shipyard refit leaves it. A component already destroyed stays lost.");

            ImGui.SetNextItemWidth(150);
            DotSlider.SliderFloat("Armour plates##sm-edit", ref _editArmor, 0, 1, "%.2f");
            ImGui.SameLine();
            if (ImGui.SmallButton("Set armour")) Apply(new ShipEdit { ArmorHealth = _editArmor });
            ImGui.SameLine();
            int damagedPlates = Pulsar4X.Damage.ShipArmor.DamagedPlates(ship).Count;
            ImGui.TextColored(damagedPlates > 0 ? Kit.Warning : Kit.Muted, damagedPlates > 0 ? $"{damagedPlates} plate(s) damaged" : "armour whole");

            // Captain: the owner's navy officers; the owner's captain rules decide (CommandTranslator's captain order).
            ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo);
            string captainName = shipInfo != null && shipInfo.CommanderID >= 0 && _game!.GlobalManager.TryGetGlobalEntityById(shipInfo.CommanderID, out var sitting)
                ? sitting.GetDefaultName() : "(no captain)";
            var officers = ship.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var ownerInfo)
                ? ownerInfo.Commanders.Where(c => c.IsValid && c.TryGetDataBlob<CommanderDB>(out var db) && db.Type == DataStructures.CommanderTypes.Navy).ToList()
                : new List<Entity>();
            var officer = officers.FirstOrDefault(o => o.Id == _editCaptainId);
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Captain##sm-edit", officer?.GetDefaultName() ?? captainName))
            {
                foreach (var o in officers)
                {
                    bool busy = o.TryGetDataBlob<CommanderDB>(out var db) && db.AssignedTo >= 0;
                    if (ImGui.Selectable(o.GetDefaultName() + (busy ? " (has a post)" : "") + "##sm-cap" + o.Id, o.Id == _editCaptainId))
                        _editCaptainId = o.Id;
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Assign captain") && officer != null) Apply(new ShipEdit { CaptainId = officer.Id });
            ImGui.SameLine();
            if (ImGui.SmallButton("New captain")) Apply(new ShipEdit { NewCaptain = true });
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove captain")) Apply(new ShipEdit { CaptainId = -1 });

            ImGui.SetNextItemWidth(150);
            ImGui.InputInt("Crew aboard##sm-edit", ref _editCrew);
            ImGui.SameLine();
            if (ImGui.SmallButton("Set crew")) Apply(new ShipEdit { CrewAboard = _editCrew });

            ImGui.SetNextItemWidth(200);
            ImGui.InputText("Name##sm-edit", ref _editName, 64);
            ImGui.SameLine();
            if (ImGui.SmallButton("Rename") && _editName.Length > 0) Apply(new ShipEdit { Name = _editName });

            if (_editOwnerId < 0) _editOwnerId = ship.FactionOwnerID;
            FactionCombo("New owner", ref _editOwnerId);
            ImGui.SameLine();
            if (ImGui.SmallButton("Change owner")) Apply(new ShipEdit { OwnerFactionId = _editOwnerId });

            var fleets = _currentSystem?.GetAllEntitiesWithDataBlob<FleetDB>().Where(f => f.FactionOwnerID == ship.FactionOwnerID).ToList() ?? new List<Entity>();
            var fleet = fleets.FirstOrDefault(f => f.Id == _editFleetId);
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Fleet##sm-edit", fleet?.GetDefaultName() ?? "(pick a fleet)"))
            {
                foreach (var f in fleets)
                    if (ImGui.Selectable(f.GetDefaultName() + "##sm-fl" + f.Id, f.Id == _editFleetId))
                        _editFleetId = f.Id;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Assign fleet") && fleet != null) Apply(new ShipEdit { FleetId = fleet.Id });

            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("##sm-cargo-id", "Cargo, fuel or ordnance id", ref _editCargoId, 96);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Units##sm-edit", ref _editCargoUnits);
            ImGui.SameLine();
            if (ImGui.SmallButton("Set cargo") && _editCargoId.Length > 0)
                Apply(new ShipEdit { CargoUnits = new Dictionary<string, long> { [_editCargoId] = _editCargoUnits } });

            ImGui.Separator();
            ImGui.Text("Move to (or set velocity with Position/Velocity):");
            if (_editReferenceId < 0 && ship.TryGetDataBlob<PositionDB>(out var position) && position.Parent != null)
                _editReferenceId = position.Parent.Id;
            PlacementControls("edit", ref _editKind, ref _editReferenceId);
            PickButton("edit");
            var moveTo = Placement(_editKind, _editReferenceId);
            if (moveTo != null && ship.TryGetDataBlob<MassVolumeDB>(out var shipMass))
                _previewPlacement = (moveTo, shipMass.MassTotal);
            ImGui.SameLine();
            if (Kit.Button("Move ship##sm-move", Kit.Tone.Primary, enabled: moveTo != null) && moveTo != null)
                Apply(new ShipEdit { MoveTo = moveTo });

            if (_editResult.Length > 0)
                ImGui.TextColored(Styles.DescriptiveColor, _editResult);
        }

        static string FactionName(Entity faction)
            => faction.TryGetDataBlob<NameDB>(out var name) ? name.DefaultName : $"Faction {faction.Id}";

        internal override void EntityClicked(EntityState entity, MouseButtons button)
        {
        }
    }
}
