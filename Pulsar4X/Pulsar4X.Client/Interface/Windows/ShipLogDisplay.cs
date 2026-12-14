using System;
using System.Collections.Generic;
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

        /// <summary>The player's filters on the Log tab, shared by every ship, fleet and colony log; kept while the client runs.</summary>
        internal static readonly LogFilter Filter = new();

        public static void Draw(EntitySnapshot? entity, ref int shownEntityId, ref int shownCount)
        {
            var all = entity?.GetView<ShipLogView>()?.Lines;
            // Filters only hide lines; folding below runs on what is left, so hidden lines no longer split a run.
            // The filter bar sits above the scrolling page so it stays in view.
            List<ShipLogLine>? lines = null;
            if (all != null && all.Count > 0)
            {
                lines = Filter.Apply(all);
                LogFilterBar.Draw(Filter, "shiplog", null, lines.Count, all.Count);
                ImGui.Separator();
            }

            if (!ImGui.BeginChild("ShipLog"))
            {
                ImGui.EndChild();
                return;
            }

            if (all == null || lines == null)
            {
                ImGui.Text("No entries.");
            }
            else
            {
                // A run of shoot-down lines in a row folds into one tree node; the order is kept.
                foreach (var run in LogRuns.Split(lines, l => l.Group))
                {
                    if (run.Group == null)
                    {
                        DrawLine(entity!, lines[run.Start], run.Start);
                        continue;
                    }
                    var first = lines[run.Start];
                    var last = lines[run.Start + run.Count - 1];
                    ImGui.Indent();
                    bool open = ImGui.TreeNode($"{DateDisplay.FormatDateTime(first.At)}  {RunSummary(run.Group, run.Count)} (to {DateDisplay.FormatDateTime(last.At)})###run{run.Group}{first.At.Ticks}");
                    if (open)
                    {
                        for (int i = run.Start; i < run.Start + run.Count; i++)
                            DrawLine(entity!, lines[i], i);
                        ImGui.TreePop();
                    }
                    ImGui.Unindent();
                }

                if (entity!.Id != shownEntityId || all.Count != shownCount)
                {
                    ImGui.SetScrollHereY(1f);
                    shownEntityId = entity.Id;
                    shownCount = all.Count;
                }
            }

            ImGui.EndChild();
        }

        /// <summary>The folded row's text: "12 missiles shot down".</summary>
        internal static string RunSummary(string group, int count)
            => group == "shot-down" ? $"{count} missile shoot-downs" : $"{count} entries";

        static void DrawLine(EntitySnapshot entity, ShipLogLine line, int i)
        {
            bool indent = line.Kind != ShipLogKind.Own;
            if (indent)
                ImGui.Indent();
            if (line.ReplaySequence >= 0 && OpenHitReplay != null)
            {
                if (ImGui.SmallButton("Replay##hit" + i))
                    OpenHitReplay(entity.Id, line.At, line.ReplaySequence);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Open this hit in the Hit Replay Viewer");
                ImGui.SameLine();
            }
            ImGui.TextWrapped(DateDisplay.FormatDateTime(line.At) + "  " + line.Text);
            if (indent)
                ImGui.Unindent();
        }
    }
}
