using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>The controls of a <see cref="LogFilter"/>: a search box, an entity list (when given), and one checkbox per category.</summary>
    static class LogFilterBar
    {
        /// <param name="id">Keeps the controls of two views apart.</param>
        /// <param name="entities">The names the entity list offers, sorted; null for no entity list.</param>
        /// <param name="shown">Entries left after the filter, and <paramref name="total"/> before it: shown when a filter is on.</param>
        public static void Draw(LogFilter filter, string id, IReadOnlyList<string>? entities, int shown, int total)
        {
            ImGui.SetNextItemWidth(220);
            ImGui.InputTextWithHint("##log-search-" + id, "Search log...", ref filter.Search, 128);

            if (entities != null)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(200);
                if (ImGui.BeginCombo("##log-entity-" + id, filter.Entity ?? "All entities"))
                {
                    if (ImGui.Selectable("All entities", filter.Entity == null))
                        filter.Entity = null;
                    foreach (var name in entities)
                    {
                        if (ImGui.Selectable(name + "##log-entity-" + id, filter.Entity == name))
                            filter.Entity = name;
                    }
                    ImGui.EndCombo();
                }
            }

            if (filter.IsActive)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear filters##" + id))
                    filter.Clear();
                ImGui.SameLine();
                PlainText.Disabled($"Showing {shown} of {total}");
            }

            for (int i = 0; i < LogFilter.Categories.Length; i++)
            {
                var category = LogFilter.Categories[i];
                if (i > 0)
                    ImGui.SameLine();
                bool show = !filter.Hidden.Contains(category);
                if (ImGui.Checkbox(LogFilter.Label(category) + "##log-cat-" + id, ref show))
                {
                    if (show)
                        filter.Hidden.Remove(category);
                    else
                        filter.Hidden.Add(category);
                }
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(LogFilter.Tooltip(category));
            }
        }
    }
}
