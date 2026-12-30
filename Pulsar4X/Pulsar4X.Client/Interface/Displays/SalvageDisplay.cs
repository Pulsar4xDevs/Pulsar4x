using System;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Salvage on the entity card (docs/plans/wrecks-salvage-spec.md). A wreck, lifeboats or a crate: what it is and holds, and orders
/// for one of the player's ships in the system (collect cargo and fuel, salvage, claim the hull, rescue). The player's own ship or
/// colony: its salvage job, and the foreign parts it holds, each with a Study button. A refused order shows why.
/// Both also have towing (docs/design/towing.md): what the ship tows or what tows the hull, and the orders to take it in tow and let go.
/// </summary>
public static class SalvageDisplay
{
    static int _actorId = -1;
    static int _tugId = -1;
    static string? _message;
    static volatile bool _pendingReady;
    static string? _pendingMessage;

    /// <summary>The lines and orders for a wreck, lifeboats or a crate.</summary>
    public static void Display(IClientSystem? system, EntitySnapshot entity, GlobalUIState uiState)
    {
        TakePending();
        var wreck = entity.GetView<WreckView>();
        var boat = entity.GetView<LifeboatView>();
        var crate = entity.GetView<CrateView>();

        ImGui.Separator();
        if (wreck != null)
        {
            ImGui.TextUnformatted(SalvageUi.WreckTitle(wreck));
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(SalvageUi.WreckContents(wreck));
            ImGui.TextUnformatted(SalvageUi.WreckState(wreck));
            ImGui.PopStyleColor();
        }
        if (boat != null)
            ImGui.TextUnformatted(SalvageUi.LifeboatText(boat));
        if (crate != null)
            ImGui.TextUnformatted(SalvageUi.CrateText(crate));

        var ships = SalvageUi.OwnShips(system, entity.Id);
        if (ships.Count == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("None of your ships is in this system.");
            ImGui.PopStyleColor();
            return;
        }

        var actor = ships[0];
        foreach (var ship in ships)
            if (ship.Id == _actorId)
                actor = ship;
        _actorId = actor.Id;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        if (ImGui.BeginCombo("Ship##salvageActor", actor.GetView<NameView>()?.Name ?? actor.Id.ToString()))
        {
            foreach (var ship in ships)
                if (ImGui.Selectable((ship.GetView<NameView>()?.Name ?? ship.Id.ToString()) + "##" + ship.Id, ship.Id == _actorId))
                    _actorId = ship.Id;
            ImGui.EndCombo();
        }

        if ((wreck != null || crate != null) && ImGui.Button("Collect cargo"))
            Submit(uiState, new CollectCargoCommand(_actorId, entity.Id));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The ship's shuttlebays take the cargo and fuel aboard.");
        if (wreck != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Salvage"))
                Submit(uiState, new SalvageCommand(_actorId, SalvageAction.Salvage, entity.Id));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Salvage modules strip the wreck day by day: intact parts, then raw materials, then the hull.");
            ImGui.SameLine();
            string? note = SalvageUi.ClaimNote(wreck);
            if (note != null)
                ImGui.BeginDisabled();
            if (ImGui.Button("Claim hull"))
                Submit(uiState, new SalvageCommand(_actorId, SalvageAction.Claim, entity.Id));
            if (note != null)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(note ?? "A prize crew from the ship takes the hull. Only a shipyard refit repairs it.");
        }
        if (boat != null && ImGui.Button("Pick up"))
            Submit(uiState, new SalvageCommand(_actorId, SalvageAction.Rescue, entity.Id));
        if (boat != null && ImGui.IsItemHovered())
            ImGui.SetTooltip("Your own crew are rescued; anyone else's are taken prisoner.");

        DrawTow(system, entity, uiState);
        DrawMessage();
    }

    /// <summary>The player's ship's tow and salvage job, and the foreign parts its hold (or a colony's warehouse) holds.</summary>
    public static void DisplayOwn(IClientSystem? system, EntitySnapshot entity, GlobalUIState uiState)
    {
        TakePending();
        var job = entity.GetView<SalvageJobView>();
        var parts = entity.GetView<ForeignPartsView>();
        var ruins = entity.GetView<ArtefactSiteView>();
        bool towing = DrawTow(system, entity, uiState);
        if (job == null && parts == null && ruins == null && !towing)
            return;

        if (job != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Salvage");
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextUnformatted(SalvageUi.JobText(job));
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop##salvage"))
                Submit(uiState, new SalvageCommand(entity.Id, SalvageAction.StopSalvage, 0));
        }

        // ADA-354: precursor ruins a crust survey found, on this body or the one this ship orbits.
        if (ruins != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Ruins");
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextUnformatted(ruins.PartsLeft > 0
                ? $"{ruins.SiteName}: {ruins.PartsLeft} buried parts, {ruins.PartsMassKg / 1000:0.#} t"
                : $"{ruins.SiteName}: dug out");
            bool isBody = ruins.BodyId == entity.Id;
            if (!isBody && ruins.PartsLeft > 0)
            {
                ImGui.SameLine();
                if (ruins.Refusal != null)
                    ImGui.BeginDisabled();
                if (ImGui.SmallButton("Dig out##ruins"))
                    Submit(uiState, new SalvageCommand(entity.Id, SalvageAction.RecoverArtefact, ruins.BodyId));
                if (ruins.Refusal != null)
                    ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(ruins.Refusal ?? "Salvage modules dig the precursor parts into the hold, day by day. Study one to build its design.");
            }
        }

        if (parts != null && ImGui.CollapsingHeader("Foreign parts"))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextWrapped("Install one in a refit, or study it: studying destroys the part and teaches your industry to build that design (that one part only, no technology), once per design.");
            ImGui.PopStyleColor();
            foreach (var part in parts.Parts)
            {
                ImGui.TextUnformatted(part.Name);
                ImGui.SameLine();
                if (part.Refusal != null)
                    ImGui.BeginDisabled();
                if (ImGui.SmallButton("Study##" + part.ComponentId))
                    Submit(uiState, new SalvageCommand(entity.Id, SalvageAction.Study, part.ComponentId));
                if (part.Refusal != null)
                    ImGui.EndDisabled();
                if (part.Refusal != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(part.Refusal);
            }
        }
        DrawMessage();
    }

    /// <summary>The tow this hull is in, with its release, or the ships that can take it in tow. False when there is nothing to show.</summary>
    static bool DrawTow(IClientSystem? system, EntitySnapshot entity, GlobalUIState uiState)
    {
        var tow = entity.GetView<TowView>();
        string? status = TowUi.Status(tow);
        var tugs = TowUi.Tugs(system, entity);
        if (status == null && tugs.Count == 0)
            return false;

        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextUnformatted("Tow");
        ImGui.PopStyleColor();
        ImGui.SameLine();
        if (status != null)
            ImGui.TextUnformatted(status);
        if (TowUi.InTow(tow))
        {
            if (ImGui.SmallButton("Let go now##tow"))
                Submit(uiState, new ReleaseTowCommand(entity.Id));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(TowUi.ReleaseTip);
            ImGui.SameLine();
            if (ImGui.SmallButton("Let go after orders##tow"))
                Submit(uiState, new ReleaseTowCommand(entity.Id) { AfterOrders = true });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Queued behind the tug's other moves: tow it there, then let go.");
            return true;
        }
        if (tugs.Count == 0)
            return true;

        var tug = tugs[0];
        foreach (var ship in tugs)
            if (ship.Id == _tugId)
                tug = ship;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        if (ImGui.BeginCombo("##towTug", tug.GetView<NameView>()?.Name ?? tug.Id.ToString()))
        {
            foreach (var ship in tugs)
                if (ImGui.Selectable((ship.GetView<NameView>()?.Name ?? ship.Id.ToString()) + "##" + ship.Id, ship.Id == tug.Id))
                    _tugId = ship.Id;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Take in tow##tow"))
            Submit(uiState, new TowShipCommand(tug.Id, entity.Id));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The ship comes alongside and takes this in tow.");
        return true;
    }

    static void DrawMessage()
    {
        if (string.IsNullOrEmpty(_message))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
        PlainText.Wrapped(_message);
        ImGui.PopStyleColor();
    }

    static void TakePending()
    {
        if (!_pendingReady)
            return;
        _message = _pendingMessage;
        _pendingMessage = null;
        _pendingReady = false;
    }

    static void Submit(GlobalUIState uiState, GameCommand command)
    {
        _message = null;
        var task = uiState.GameClient?.SubmitCommandAsync(command);
        if (task == null)
            return;
        if (task.IsCompleted)
        {
            _message = RecycleUi.RefusalMessage(task.Result);
            return;
        }
        task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
                return;
            _pendingMessage = RecycleUi.RefusalMessage(t.Result);
            _pendingReady = true;
        });
    }
}
