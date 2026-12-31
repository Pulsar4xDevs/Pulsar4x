using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Datablobs;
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

        private SMWindow()
        {
            HardRefresh();

            _uiState.OnStarSystemChanged += state =>
            {
                _selectedEntityId = -1;
                _entityInspectorWindow = false;
                HardRefresh();
            };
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

        void HardRefresh()
        {
            _game = GameLifecycle.Instance?.Game;
            _currentSystem = GameLifecycle.Instance?.SelectedSystem;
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

        internal override void Display()
        {
            if (!_uiState.SMenabled || _game == null) return;

            ImGui.SetNextWindowSize(new System.Numerics.Vector2(640, 520), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Space Master", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    ImGui.Text(_currentSystem != null ? _currentSystem.NameDB.DefaultName : "No system selected");
                    ImGui.SameLine();
                    ImGui.TextColored(Styles.DescriptiveColor, _game.TimePulse.GameGlobalDateTime.ToString("yyyy-MM-dd HH:mm"));
                    ImGui.SameLine(ImGui.GetContentRegionAvail().X - 60);
                    if (ImGui.Button("Refresh"))
                        HardRefresh();

                    if (ImGui.BeginTabBar("##sm-tabs"))
                    {
                        if (ImGui.BeginTabItem("Entities"))
                        {
                            DisplayEntities();
                            ImGui.EndTabItem();
                        }
                        if (ImGui.BeginTabItem("Unlocks"))
                        {
                            DisplayUnlocks();
                            ImGui.EndTabItem();
                        }
                        if (ImGui.BeginTabItem("Spawn Ship"))
                        {
                            DisplaySpawn();
                            ImGui.EndTabItem();
                        }
                        if (ImGui.BeginTabItem("Edit Ship"))
                        {
                            DisplayEdit();
                            ImGui.EndTabItem();
                        }
                        ImGui.EndTabBar();
                    }
                }
            }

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

        void DisplaySpawn()
        {
            if (_spawnOwnerId < 0 || !_game!.Factions.ContainsKey(_spawnOwnerId))
                _spawnOwnerId = _unlockFactionId;
            if (FactionCombo("Owner", ref _spawnOwnerId))
                _techOverrides.Clear();
            if (!_game!.Factions.TryGetValue(_spawnOwnerId, out var owner) || !owner.TryGetDataBlob<FactionInfoDB>(out var ownerInfo))
                return;

            // Every faction's designs; a stock design appears under each faction that has it.
            var designs = Factions()
                .SelectMany(f => f.TryGetDataBlob<FactionInfoDB>(out var info)
                    ? info.ShipDesigns.Values.Select(d => (key: f.Id + ":" + d.UniqueID, label: d.Name + " (" + FactionName(f) + ")", design: d))
                    : Enumerable.Empty<(string key, string label, ShipDesign design)>())
                .OrderBy(d => d.label)
                .ToList();
            var chosen = designs.FirstOrDefault(d => d.key == _spawnDesignKey);
            ImGui.SetNextItemWidth(320);
            if (ImGui.BeginCombo("Design", chosen.design != null ? chosen.label : "(pick a design)"))
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##sm-design-search", "Search", ref _spawnDesignSearch, 64);
                foreach (var d in designs.Where(d => _spawnDesignSearch.Length == 0 || d.label.Contains(_spawnDesignSearch, StringComparison.OrdinalIgnoreCase)))
                {
                    if (ImGui.Selectable(d.label + "##" + d.key, d.key == _spawnDesignKey))
                        _spawnDesignKey = d.key;
                }
                ImGui.EndCombo();
            }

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
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("Name##sm-spawn", "(random)", ref _spawnName, 64);

            bool ready = chosen.design != null && _spawnReferenceId >= 0;
            if (!ready)
                ImGui.BeginDisabled();
            if (ImGui.Button("Spawn"))
            {
                try
                {
                    var placement = Placement(_spawnKind, _spawnReferenceId);
                    var design = _spawnTechPreset == SpawnTechPreset.SameAsOwner && _techOverrides.Count == 0 && chosen.key.StartsWith(_spawnOwnerId + ":", StringComparison.Ordinal)
                        ? chosen.design!
                        : SpaceMasterShips.DesignAtTech(_game, chosen.design!, _spawnOwnerId, _spawnTechPreset, _techOverrides);
                    var ship = placement == null ? null : SpaceMasterShips.Spawn(_game, SmToken, design, _spawnOwnerId, placement, _spawnName.Length > 0 ? _spawnName : null);
                    _spawnResult = ship != null ? $"Spawned {ship.GetDefaultName()} for {FactionName(owner)}." : "Refused.";
                    if (ship != null)
                    {
                        _editShipId = ship.Id;
                        HardRefresh();
                    }
                }
                catch (Exception ex)
                {
                    _spawnResult = "Could not spawn: " + ex.Message;
                }
            }
            if (!ready)
                ImGui.EndDisabled();
            if (_spawnResult.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, _spawnResult);
            }
        }

        // Edit tab
        private int _editShipId = -1;
        private float _editFuel = 1, _editHealth = 1;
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
            // The ship picked on the map, else the one picked in the Entities tab, else the last one spawned.
            foreach (int id in new[] { _uiState.PrimaryEntity?.Id ?? -1, _selectedEntityId })
            {
                if (_game!.GlobalManager.TryGetGlobalEntityById(id, out var picked) && picked.HasDataBlob<ShipInfoDB>())
                {
                    _editShipId = id;
                    break;
                }
            }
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
                    _editResult = SpaceMasterShips.Edit(_game!, SmToken, ship, edit) ? "Done." : "Refused.";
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
            if (ImGui.SmallButton("Repair all")) Apply(new ShipEdit { ComponentHealth = 1 });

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
            if (ImGui.Button("Move ship") && Placement(_editKind, _editReferenceId) is { } placement)
                Apply(new ShipEdit { MoveTo = placement });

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
