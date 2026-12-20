using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>Staffing and production chrome for the colony industry-head seat.</summary>
public static class IndustrySeatDisplay
{
    static string? _pendingRefusal;
    static volatile bool _pendingReady;
    static int? _chooserColonyId;

    public static void TakePendingRefusal(ref string? refusal)
    {
        if (!_pendingReady)
            return;
        refusal = _pendingRefusal;
        _pendingRefusal = null;
        _pendingReady = false;
    }

    /// <summary>
    /// One row of the Staffing tab's department-head table: seat, holder (Vacant greyed; skills and bonuses on hover;
    /// a refusal underneath), then Seat/Replace and Unseat. Call between BeginTable and EndTable (3 columns).
    /// </summary>
    public static void DrawStaffing(
        int colonyId,
        ColonyView view,
        IClientGalaxy galaxy,
        GlobalUIState uiState,
        ref string? refusal)
    {
        TakePendingRefusal(ref refusal);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Styles.DescriptiveColor, ColonyStaffingUi.IndustryHeadLabel);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        if (ColonyStaffingUi.IsVacant(view.IndustryHeadId, view.IndustryHeadName))
            ImGui.TextDisabled(ColonyStaffingUi.VacantLabel);
        else
            ImGui.TextUnformatted(view.IndustryHeadName);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ColonyStaffingUi.HolderTip(
                ColonyStaffingUi.IndustryHeadRole, view.IndustryHeadId, ColonyStaffingUi.FindPerson(view.IndustryHeadId, galaxy.Commanders)).Replace("%", "%%"));
        DrawRefusal(refusal);

        ImGui.TableNextColumn();
        DrawSeatButtons(colonyId, view.IndustryHeadId, galaxy, uiState, ref refusal);
    }

    public static void DrawChooser(
        IClientGalaxy galaxy,
        GlobalUIState uiState,
        ref string? refusal)
    {
        TakePendingRefusal(ref refusal);
        if (_chooserColonyId is not int colonyId)
            return;

        EntitySnapshot? colony = null;
        foreach (var summary in galaxy.KnownSystems)
        {
            colony = galaxy.GetSystem(summary.SystemId)?.GetEntity(colonyId);
            if (colony != null)
                break;
        }
        var view = colony?.GetView<ColonyView>();
        if (colony == null || view == null)
        {
            _chooserColonyId = null;
            return;
        }

        var candidates = IndustrySeatUi.Candidates(
            galaxy.Commanders,
            IndustrySeatUi.CityHallIds(IndustrySeatUi.ColonyViews(galaxy)));
        PersonAssignmentWindow.GetInstance().Present(
            "Seat Industry Head",
            "Industry head",
            () => candidates,
            view.IndustryHeadId,
            selected => Submit(uiState, new SeatIndustryHeadCommand(colonyId, selected)),
            () => Submit(uiState, new UnseatIndustryHeadCommand(colonyId)),
            () => _chooserColonyId = null,
            person => person.Name);
    }

    /// <summary>Opens the shared assignment chooser for the colony's industry seat (drawn by <see cref="DrawChooser"/>).</summary>
    public static void OpenChooser(int colonyId) => _chooserColonyId = colonyId;

    /// <summary>True when some civilian could take an industry seat.</summary>
    public static bool AnyCandidate(IClientGalaxy galaxy)
        => IndustrySeatUi.Candidates(galaxy.Commanders, IndustrySeatUi.CityHallIds(IndustrySeatUi.ColonyViews(galaxy))).Count > 0;

    /// <summary>Empties the colony's industry seat; a refusal arrives through <paramref name="refusal"/>.</summary>
    public static void Unseat(int colonyId, GlobalUIState uiState, ref string? refusal)
    {
        Submit(uiState, new UnseatIndustryHeadCommand(colonyId));
        TakePendingRefusal(ref refusal);
    }

    /// <summary>A refusal from the last seat command, in red, when there is one.</summary>
    public static void DrawRefusalLine(ref string? refusal)
    {
        TakePendingRefusal(ref refusal);
        DrawRefusal(refusal);
    }

    /// <summary>Seat opens the shared assignment chooser; Unseat is disabled when the seat is empty.</summary>
    static void DrawSeatButtons(
        int colonyId,
        int industryHeadId,
        IClientGalaxy galaxy,
        GlobalUIState uiState,
        ref string? refusal)
    {
        var candidates = IndustrySeatUi.Candidates(
            galaxy.Commanders,
            IndustrySeatUi.CityHallIds(IndustrySeatUi.ColonyViews(galaxy)));
        bool seated = IndustrySeatUi.IsSeated(industryHeadId);
        bool canSeat = candidates.Count > 0;

        // Wide enough for "Replace", so Unseat stays put whichever label the seat button shows.
        var seatSize = new System.Numerics.Vector2(
            ImGui.CalcTextSize(ColonyStaffingUi.SeatButtonLabel(true)).X + ImGui.GetStyle().FramePadding.X * 2, 0);
        if (!canSeat)
            ImGui.BeginDisabled();
        if (ImGui.Button(ColonyStaffingUi.SeatButtonLabel(seated) + "###industry-seat-" + colonyId, seatSize) && canSeat)
            _chooserColonyId = colonyId;
        TutorialHighlight.Item("industry-seat", colonyId);
        if (!canSeat)
            ImGui.EndDisabled();
        if (!canSeat && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("No unassigned civilians. Hire an administrator first.\nA city-hall chair holder cannot take this seat.");

        ImGui.SameLine();
        if (!seated)
            ImGui.BeginDisabled();
        if (ImGui.Button(ColonyStaffingUi.UnseatButtonLabel + "###industry-unseat-" + colonyId) && seated)
        {
            Submit(uiState, new UnseatIndustryHeadCommand(colonyId));
            TakePendingRefusal(ref refusal);
        }
        if (!seated)
            ImGui.EndDisabled();
        if (!seated && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("The industry seat is already empty.");
    }

    static void DrawRefusal(string? refusal)
    {
        if (string.IsNullOrEmpty(refusal))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(refusal);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    static void Submit(GlobalUIState uiState, GameCommand command)
    {
        var task = uiState.GameClient?.SubmitCommandAsync(command);
        if (task == null)
            return;
        if (task.IsCompleted)
        {
            _pendingRefusal = IndustrySeatUi.RefusalMessage(task.Result);
            _pendingReady = true;
            return;
        }
        task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
                return;
            _pendingRefusal = IndustrySeatUi.RefusalMessage(t.Result);
            _pendingReady = true;
        });
    }
}
