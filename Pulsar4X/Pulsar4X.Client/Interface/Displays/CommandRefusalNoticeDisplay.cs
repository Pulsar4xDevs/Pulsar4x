using ImGuiNET;

namespace Pulsar4X.Client
{
    /// <summary>Draws a <see cref="CommandRefusalNotice"/> as a wrapped red line.</summary>
    public static class CommandRefusalNoticeDisplay
    {
        /// <summary>Draws the notice for <paramref name="owner"/> when there is one. Returns whether it drew.</summary>
        public static bool Draw(this CommandRefusalNotice notice, int owner)
        {
            var message = notice.Current(owner);
            if (string.IsNullOrEmpty(message))
                return false;
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(message);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
            return true;
        }
    }
}
