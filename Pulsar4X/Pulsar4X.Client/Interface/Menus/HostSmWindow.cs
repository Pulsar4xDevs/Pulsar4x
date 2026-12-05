using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// The host's Space Master window for the hosted game: a SEPARATE window opened from the host console once the players
/// approved and the server has the console in an SM session, so the console itself stays spoiler-free while SM is closed.
/// It shows what the server's latest full-visibility snapshot holds (systems, factions, colonies and their cargo, and a system
/// map drawn by the SM preview map window), and for an Edit session a small edit panel. Reveal and Edit hold the game paused and
/// refresh by hand and after each edit; Observe lets the game run and refreshes on a timer (see <see cref="SmViewSession"/>).
/// Closing this window leaves SM. The draw code here is thin: what to show and when to refresh is decided in Hosting/.
/// </summary>
public class HostSmWindow : UniquePulsarGuiWindow<HostSmWindow>
{
    private static readonly (string Label, double Seconds)[] Intervals =
        { ("2 s", 2), ("5 s", 5), ("10 s", 10), ("30 s", 30) };

    private bool _wasActive;
    private bool _mapOpened;
    private int _intervalIndex;
    private SmEditKind _editKind = SmEditKind.AdjustFunds;
    private string _faction = "";
    private string _colony = "";
    private string _cargo = "";
    private string _amount = "";
    private bool _leaving;
    private int? _pickedFaction;
    private bool _activeTechsOnly = true;
    // What the faction overview tab shows, rebuilt whenever a new snapshot arrives or another faction is picked.
    private int _builtVersion = -1;
    private int? _builtFaction;
    private FactionOverview? _overview;
    private System.Collections.Generic.IReadOnlyList<SmTechRow> _techs = Array.Empty<SmTechRow>();
    private System.Collections.Generic.IReadOnlyList<SmLabRow> _labs = Array.Empty<SmLabRow>();
    private System.Collections.Generic.IReadOnlyList<SmComponentDesignRow> _componentDesigns = Array.Empty<SmComponentDesignRow>();
    private System.Collections.Generic.IReadOnlyList<SmShipDesignRow> _shipDesigns = Array.Empty<SmShipDesignRow>();
    private System.Collections.Generic.IReadOnlyList<SmLedgerRow> _ledger = Array.Empty<SmLedgerRow>();

    private HostSmWindow() { }

    internal static HostSmWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<HostSmWindow>(out var window)) return window;
        return _uiState.AddUniqueWindow(new HostSmWindow());
    }

    /// <summary>Shows the window (called by the console when the session was entered).</summary>
    internal void Show() { SetActive(true); _wasActive = true; _leaving = false; }

    internal override void Display()
    {
        var session = HostingUi.Session(_uiState);
        var flow = session.Reveal;
        var sm = session.SmView;
        bool entered = flow is { Stage: SmRevealStage.Entered };

        // The window's close button leaves SM; so does losing the session.
        if (_wasActive && !IsActive && entered && !_leaving)
        {
            _leaving = true;
            CloseMap();
            _ = flow!.LeaveAsync();
        }
        _wasActive = IsActive;
        if (!entered)
        {
            if (IsActive) { IsActive = false; _wasActive = false; CloseMap(); }
            return;
        }
        if (!IsActive) return;

        sm.Tick();   // Observe: starts a refresh when one is due. Never overlaps another request.

        var kind = flow!.Kind;
        ImGui.SetNextWindowSize(new Vector2(820, 600), ImGuiCond.FirstUseEver);
        using var w = Window.Scope($"Space Master: {SmSessionRules.Label(kind)}###host-sm-window", ref IsActive, ImGuiWindowFlags.None);
        if (!w.Visible) return;

        DrawBanner(kind);
        DrawHeader(sm, flow, kind);
        ImGui.Separator();
        if (sm.Model is not { } model)
        {
            ImGui.TextDisabled(sm.Busy ? "Waiting for the server's snapshot..." : "No snapshot yet.");
            return;
        }
        if (ImGui.BeginTabBar("hostSmTabs"))
        {
            if (ImGui.BeginTabItem("Systems")) { DrawSystems(model); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Faction overview")) { DrawOverview(sm, model, kind); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Factions and colonies")) { DrawFactions(model, kind); ImGui.EndTabItem(); }
            if (SmSessionRules.AllowsEdits(kind) && ImGui.BeginTabItem("Edit")) { DrawEdit(sm, model); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
    }

    private static void DrawBanner(SmActionKind kind)
    {
        var clock = SmSessionRules.ClockUi(null, kind);
        if (clock.Banner == null) return;
        ImGui.PushStyleColor(ImGuiCol.Text, clock.Held ? new Vector4(1f, 0.85f, 0.3f, 1f) : new Vector4(0.5f, 0.85f, 1f, 1f));
        ImGui.TextWrapped(clock.Banner);
        ImGui.PopStyleColor();
    }

    private void DrawHeader(SmViewSession sm, SmRevealFlow flow, SmActionKind kind)
    {
        ImGui.TextDisabled(SmSessionRules.Summary(kind));
        if (sm.Snapshot is { } snap)
        {
            var age = DateTime.UtcNow - snap.ReceivedUtc;
            ImGui.TextUnformatted(string.Create(CultureInfo.InvariantCulture,
                $"Snapshot #{sm.SnapshotCount}: game time {snap.GameTimeUtc:yyyy-MM-dd HH:mm}, {(snap.ClockRunning ? "clock running" : "clock paused")}, "
                + $"{snap.Systems} system(s), {snap.Factions} faction(s), {snap.Entities} entities, {snap.CompressedBytes / 1024.0:0} KB. Pulled {Math.Max(0, (int)age.TotalSeconds)} s ago."));
        }
        if (sm.EndedReason is { } ended)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.TextWrapped(ended);
            ImGui.PopStyleColor();
        }
        else if (sm.Error is { } error)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.6f, 0.3f, 1f));
            ImGui.TextWrapped(error);
            ImGui.PopStyleColor();
        }

        ImGui.BeginDisabled(sm.Busy);
        if (ImGui.Button("Refresh")) _ = sm.RefreshAsync();
        ImGui.EndDisabled();
        if (SmSessionRules.RefreshesOnTimer(kind))
        {
            ImGui.SameLine();
            bool auto = sm.AutoRefresh;
            if (ImGui.Checkbox("Refresh every", ref auto)) sm.AutoRefresh = auto;
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            var labels = Intervals.Select(i => i.Label).ToArray();
            if (ImGui.Combo("##smInterval", ref _intervalIndex, labels, labels.Length))
                sm.Interval = TimeSpan.FromSeconds(Intervals[_intervalIndex].Seconds);
            if (sm.AutoRefresh)
            {
                ImGui.SameLine();
                double next = Math.Max(0, (sm.NotBeforeUtc - DateTime.UtcNow).TotalSeconds);
                ImGui.TextDisabled(sm.Busy ? "refreshing..." : $"next in {next:0.0} s");
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Leave SM"))
        {
            _leaving = true;
            CloseMap();
            IsActive = false;
            _ = flow.LeaveAsync();
        }
    }

    private void DrawSystems(SmSnapshotModel model)
    {
        ImGui.TextDisabled("The map shows the snapshot as it was when you pressed Map; press Map again after a refresh to see the new one.");
        if (!ImGui.BeginTable("smSystems", 8, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, ImGui.GetContentRegionAvail().Y))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var col in new[] { "System", "Entities", "Stars", "Bodies", "Colonies", "Ships", "Jump points", "" }) ImGui.TableSetupColumn(col);
        ImGui.TableHeadersRow();
        foreach (var row in model.Systems)
        {
            ImGui.PushID(row.SystemId);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Entities.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Stars.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Bodies.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Colonies.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Ships.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.JumpPoints.ToString(CultureInfo.InvariantCulture));
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Map") && model.ToPreview(row.SystemId) is { } preview)
            {
                SmSystemPreviewMapWindow.GetInstance().Show(preview,
                    $"{row.Name}: hosted game snapshot, {model.GameTime:yyyy-MM-dd HH:mm}. A copy: nothing here changes the game.", standalone: true);
                _mapOpened = true;
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The picked faction's books from the snapshot: funds and ledger, research and labs, designs. Read-only. Everything is
    /// rebuilt from each new snapshot; <see cref="IClientGalaxy.Faction"/> and friends are the GameMaster's own and are not used here.</summary>
    private void DrawOverview(SmViewSession sm, SmSnapshotModel model, SmActionKind kind)
    {
        var picks = model.FactionPicks;
        if (picks.Count == 0)
        {
            ImGui.TextDisabled("This snapshot has no faction overviews.");
            return;
        }
        _pickedFaction = SmFactionOverviewModel.Choose(picks, _pickedFaction, preferNpc: kind == SmActionKind.Observe);
        var current = picks.First(p => p.FactionId == _pickedFaction);
        ImGui.SetNextItemWidth(280);
        if (ImGui.BeginCombo("Faction##smPick", current.Label))
        {
            foreach (var pick in picks)
                if (ImGui.Selectable(pick.Label + "##" + pick.FactionId, pick.FactionId == _pickedFaction)) _pickedFaction = pick.FactionId;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"{picks.Count} faction(s), {picks.Count(p => p.IsNpc)} NPC");

        if (_builtVersion != sm.Version || _builtFaction != _pickedFaction) Rebuild(model, sm.Version);
        if (_overview is not { } o) { ImGui.TextDisabled("No overview for this faction."); return; }

        if (!ImGui.BeginTabBar("smOverviewTabs")) return;
        if (ImGui.BeginTabItem("Funds")) { DrawFunds(o); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Research")) { DrawResearch(o); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Designs")) { DrawDesigns(); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
    }

    private void Rebuild(SmSnapshotModel model, int version)
    {
        _builtVersion = version;
        _builtFaction = _pickedFaction;
        _overview = _pickedFaction is { } id ? model.Overview(id) : null;
        if (_overview is not { } o)
        {
            _techs = Array.Empty<SmTechRow>(); _labs = Array.Empty<SmLabRow>(); _ledger = Array.Empty<SmLedgerRow>();
            _componentDesigns = Array.Empty<SmComponentDesignRow>(); _shipDesigns = Array.Empty<SmShipDesignRow>();
            return;
        }
        _techs = SmFactionOverviewModel.Techs(o, _activeTechsOnly);
        _labs = SmFactionOverviewModel.Labs(o);
        _ledger = SmFactionOverviewModel.Ledger(o);
        _componentDesigns = SmFactionOverviewModel.ComponentDesigns(o);
        _shipDesigns = SmFactionOverviewModel.ShipDesigns(o);
    }

    private void DrawFunds(FactionOverview o)
    {
        ImGui.TextUnformatted(SmFactionOverviewModel.FundsLine(o));
        // The own-faction finances widget takes a FactionSnapshot, so it shows this faction's costs directly.
        Finances.Draw(o.Faction);
        ImGui.TextUnformatted("Ledger: " + SmFactionOverviewModel.LedgerCaption(o) + ".");
        if (!ImGui.BeginTable("smLedger", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y)))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var col in new[] { "Date", "Category", "Description", "Amount" }) ImGui.TableSetupColumn(col);
        ImGui.TableHeadersRow();
        foreach (var row in _ledger)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Category);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Description);
            ImGui.TableNextColumn();
            Finances.ColouredText(row.Amount < 0 ? new Vector4(1f, 0.5f, 0.5f, 1f) : new Vector4(0.6f, 1f, 0.6f, 1f), SmFactionOverviewModel.Credits(row.Amount));
        }
        ImGui.EndTable();
    }

    private void DrawResearch(FactionOverview o)
    {
        var totals = SmFactionOverviewModel.LabTotals(o);
        ImGui.TextUnformatted(string.Create(CultureInfo.InvariantCulture, $"{_labs.Count} lab(s): {totals.Points:N0} research points/day, costing {totals.Cost:N0} cr/day."));
        if (ImGui.BeginTable("smLabs", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var col in new[] { "Lab", "Location", "Scientist", "Points/day", "Cost/day", "Queue (current first)" }) ImGui.TableSetupColumn(col);
            ImGui.TableHeadersRow();
            foreach (var lab in _labs)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.Design);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.Location);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.Scientist ?? "-");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.PointsPerDay.ToString("N1", CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.CostPerDay.ToString("N0", CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(lab.Queue.Count == 0 ? "idle" : string.Join(" > ", lab.Queue));
            }
            ImGui.EndTable();
        }
        if (ImGui.Checkbox("Only techs in progress or queued", ref _activeTechsOnly)) _builtVersion = -1;
        if (!ImGui.BeginTable("smTechs", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y)))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var col in new[] { "Tech", "Category", "Level", "Progress", "Queued", "Researchable" }) ImGui.TableSetupColumn(col);
        ImGui.TableHeadersRow();
        foreach (var t in _techs)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.Name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.Category);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.LevelText);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.ProgressText);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.Queued ? "yes" : "");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(t.Researchable ? "yes" : "no");
        }
        ImGui.EndTable();
    }

    private void DrawDesigns()
    {
        DisplayHelpers.Header($"SHIP DESIGNS ({_shipDesigns.Count})");
        if (ImGui.BeginTable("smShipDesigns", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var col in new[] { "Name", "Version", "State", "Mass", "Cost", "Crew", "Parts" }) ImGui.TableSetupColumn(col);
            ImGui.TableHeadersRow();
            foreach (var d in _shipDesigns)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Version.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted((d.Valid ? "valid" : "invalid") + (d.Obsolete ? ", obsolete" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Mass.ToString("N0", CultureInfo.InvariantCulture) + " kg");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Cost.ToString("N0", CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Crew.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextWrapped(d.Parts);
            }
            ImGui.EndTable();
        }
        DisplayHelpers.Header($"COMPONENT DESIGNS ({_componentDesigns.Count})");
        if (!ImGui.BeginTable("smCompDesigns", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y)))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var col in new[] { "Name", "Template", "Mass", "Cost", "Crew" }) ImGui.TableSetupColumn(col);
        ImGui.TableHeadersRow();
        foreach (var d in _componentDesigns)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Template);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Mass.ToString("N0", CultureInfo.InvariantCulture) + " kg");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Cost.ToString("N0", CultureInfo.InvariantCulture));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(d.Crew.ToString(CultureInfo.InvariantCulture));
        }
        ImGui.EndTable();
    }

    private void DrawFactions(SmSnapshotModel model, SmActionKind kind)
    {
        ImGui.TextDisabled("A snapshot does not carry other factions' funds or ledgers.");
        DisplayHelpers.Header("FACTIONS");
        if (ImGui.BeginTable("smFactions", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var col in new[] { "Id", "Name", "Colonies", "Ships", "" }) ImGui.TableSetupColumn(col);
            ImGui.TableHeadersRow();
            foreach (var f in model.Factions)
            {
                ImGui.PushID(f.FactionId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(f.FactionId.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(f.Label);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(f.Colonies.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(f.Ships.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn();
                if (SmSessionRules.AllowsEdits(kind) && ImGui.SmallButton("Adjust funds..."))
                { _editKind = SmEditKind.AdjustFunds; _faction = f.FactionId.ToString(CultureInfo.InvariantCulture); }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        DisplayHelpers.Header("COLONIES");
        if (ImGui.BeginTable("smColonies", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            foreach (var col in new[] { "Id", "Colony", "Owner", "System", "Population", "" }) ImGui.TableSetupColumn(col);
            ImGui.TableHeadersRow();
            foreach (var c in model.Colonies)
            {
                ImGui.PushID(c.EntityId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(c.EntityId.ToString(CultureInfo.InvariantCulture));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(c.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(model.FactionName(c.FactionId));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(c.SystemName);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(c.Population.ToString("N0", CultureInfo.InvariantCulture));
                ImGui.TableNextColumn();
                if (SmSessionRules.AllowsEdits(kind) && ImGui.SmallButton("Edit cargo..."))
                { _editKind = SmEditKind.AddColonyCargo; _colony = c.EntityId.ToString(CultureInfo.InvariantCulture); _cargo = ""; }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }

    private void DrawEdit(SmViewSession sm, SmSnapshotModel model)
    {
        ImGui.TextWrapped("Edits change the hosted game while it is held paused, are applied at once, and are logged to every player as \"Edited <kind>\" "
            + "without who, what, where or how much. After an edit a fresh snapshot is pulled.");
        var kinds = SmEditDraft.Kinds;
        var labels = kinds.Select(SmEditDraft.Label).ToArray();
        int index = Math.Max(0, Array.IndexOf(kinds, _editKind));
        ImGui.SetNextItemWidth(260);
        if (ImGui.Combo("Edit##smEditKind", ref index, labels, labels.Length)) _editKind = kinds[index];

        if (_editKind == SmEditKind.AdjustFunds)
        {
            ImGui.SetNextItemWidth(120);
            ImGui.InputText("Faction id##smFaction", ref _faction, 12);
            if (int.TryParse(_faction, NumberStyles.None, CultureInfo.InvariantCulture, out int fid) && model.Faction(fid) is { } fr)
            { ImGui.SameLine(); ImGui.TextDisabled(fr.Name); }
        }
        else
        {
            ImGui.SetNextItemWidth(120);
            ImGui.InputText("Colony id##smColony", ref _colony, 12);
            var colony = int.TryParse(_colony, NumberStyles.None, CultureInfo.InvariantCulture, out int cid) ? model.Colonies.FirstOrDefault(c => c.EntityId == cid) : null;
            if (colony != null) { ImGui.SameLine(); ImGui.TextDisabled($"{colony.Name} ({model.FactionName(colony.FactionId)})"); }
            ImGui.SetNextItemWidth(260);
            ImGui.InputText("Cargo id##smCargo", ref _cargo, 128);
            if (colony is { Cargo.Count: > 0 } && ImGui.BeginCombo("##smCargoPick", "Pick a stored item...", ImGuiComboFlags.None))
            {
                foreach (var item in colony.Cargo)
                    if (ImGui.Selectable($"{item.Name} ({item.Units:N0})##{item.CargoId}")) _cargo = item.CargoId;
                ImGui.EndCombo();
            }
            ImGui.TextDisabled("Items the colony does not hold yet (even unresearched goods) can be added by typing their cargo id.");
        }
        ImGui.SetNextItemWidth(160);
        ImGui.InputText(_editKind == SmEditKind.AdjustFunds ? "Credits (+/-)##smAmount" : "Units (+/-)##smAmount", ref _amount, 24);

        var draft = new SmEditDraft { Kind = _editKind, FactionText = _faction, ColonyText = _colony, CargoId = _cargo, AmountText = _amount };
        var edit = draft.TryBuild(out var errors);
        foreach (var e in errors)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.6f, 0.3f, 1f));
            ImGui.TextUnformatted(e);
            ImGui.PopStyleColor();
        }
        ImGui.BeginDisabled(edit == null || sm.Busy || !sm.CanEdit);
        if (ImGui.Button("Apply edit")) _ = sm.EditAsync(draft);
        ImGui.EndDisabled();
        if (sm.EditMessage is { } message)
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, sm.EditSucceeded ? new Vector4(0.4f, 1f, 0.4f, 1f) : new Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.TextWrapped(message);
            ImGui.PopStyleColor();
        }
    }

    private void CloseMap()
    {
        if (!_mapOpened) return;
        _mapOpened = false;
        SmSystemPreviewMapWindow.GetInstance().SetActive(false);
    }
}
