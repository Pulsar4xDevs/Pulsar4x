using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>Sends a production queue command and shows its refusal, if any, under the form or the job table.</summary>
public static class JobQueueRefusal
{
    static string? _pendingRefusal;
    static volatile bool _pendingReady;

    public static void TakePendingRefusal(ref string? refusal)
    {
        if (!_pendingReady)
            return;
        refusal = _pendingRefusal;
        _pendingRefusal = null;
        _pendingReady = false;
    }

    public static void DrawRefusal(ref string? refusal)
    {
        TakePendingRefusal(ref refusal);
        if (string.IsNullOrEmpty(refusal))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
        ImGui.TextUnformatted(refusal);
        ImGui.PopStyleColor();
    }

    public static void Submit(GlobalUIState uiState, GameCommand command, ref string? refusal)
    {
        var task = uiState.GameClient?.SubmitCommandAsync(command);
        if (task == null)
            return;
        if (task.IsCompleted)
        {
            refusal = RefusalMessage(task.Result);
            return;
        }
        task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
                return;
            _pendingRefusal = RefusalMessage(t.Result);
            _pendingReady = true;
        });
    }

    public static string? RefusalMessage(CommandResult? result)
    {
        if (result == null || result.Accepted)
            return null;
        return string.IsNullOrEmpty(result.RejectionReason)
            ? "The command was refused."
            : result.RejectionReason;
    }
}
