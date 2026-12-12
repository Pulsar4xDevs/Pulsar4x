using System;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Log tab. Oldest line at the top. Opening the tab scrolls to the latest line.
    /// Nothing here edits the book.
    /// </summary>
    static class ShipLogDisplay
    {
        /// <summary>
        /// Opens the Hit Replay viewer on one hit: the ship's id, the line's time and its <see cref="ShipLogLine.ReplaySequence"/>.
        /// Set by the host, which owns the viewer; while it is null, lines show no Replay button.
        /// </summary>
        internal static Action<int, DateTime, long>? OpenHitReplay;

        public static void Draw(EntitySnapshot? entity, ref int shownEntityId, ref int shownCount)
        {
            if (!ImGui.BeginChild("ShipLog"))
            {
                ImGui.EndChild();
                return;
            }

            var lines = entity?.GetView<ShipLogView>()?.Lines;
            if (lines == null || lines.Count == 0)
            {
                ImGui.Text("No entries.");
            }
            else
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    bool indent = line.Kind != ShipLogKind.Own;
                    if (indent)
                        ImGui.Indent();
                    if (line.ReplaySequence >= 0 && OpenHitReplay != null)
                    {
                        if (ImGui.SmallButton("Replay##hit" + i))
                            OpenHitReplay(entity!.Id, line.At, line.ReplaySequence);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Open this hit in the Hit Replay Viewer");
                        ImGui.SameLine();
                    }
                    ImGui.TextWrapped(DateDisplay.FormatDateTime(line.At) + "  " + line.Text);
                    if (indent)
                        ImGui.Unindent();
                }

                if (entity!.Id != shownEntityId || lines.Count != shownCount)
                {
                    ImGui.SetScrollHereY(1f);
                    shownEntityId = entity.Id;
                    shownCount = lines.Count;
                }
            }

            ImGui.EndChild();
        }
    }
}
