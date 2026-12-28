using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Space Master mode's window. Two tabs: Entities (the selected system's entities, searchable, one opens in the entity inspector)
    /// and Unlocks (a faction's techs, component templates, cargo types and goods, armour and industry types, locked or not, with
    /// Unlock, Unlock all shown, and a tech's next level; <see cref="SpaceMasterUnlocks"/>). Shown only while SM mode is on.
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

        // A hosted or joined game has no local engine Game. Clear the lists and leave the
        // window usable rather than throwing (GetInstance and system changes both run this).
        internal void HardRefresh()
        {
            _game = GameLifecycle.Instance?.Game;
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
            if (!_uiState.SMenabled) return;

            ImGui.SetNextWindowSize(new System.Numerics.Vector2(640, 520), ImGuiCond.FirstUseEver);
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

        static string FactionName(Entity faction)
            => faction.TryGetDataBlob<NameDB>(out var name) ? name.DefaultName : $"Faction {faction.Id}";

        internal override void EntityClicked(EntityState entity, MouseButtons button)
        {
        }
    }
}
