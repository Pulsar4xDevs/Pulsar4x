using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public static class DisplayHelpers
    {
        private static Dictionary<string, int> _peopleChooserSelections = new();

        /// <summary>
        /// Creates an ImTextureRef from an IntPtr texture ID for use with ImGui.Image and ImGui.ImageButton.
        /// </summary>
        public static unsafe ImTextureRef ToTextureRef(this IntPtr textureId)
        {
            return new ImTextureRef { _TexData = null, _TexID = textureId };
        }

        /// <summary>
        /// ImGui.SetTooltip treats its argument as a printf format string, so a literal '%'
        /// (or any user/runtime text that happens to contain one) garbles the tooltip.
        /// </summary>
        public static void SetTooltipUnformatted(string text)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(text);
            ImGui.EndTooltip();
        }
        public static void Header(string text, string? tooltip = null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(text);
            if(!string.IsNullOrEmpty(tooltip))
            {
                ImGui.SameLine();
                ImGui.Text("[?]");
                if(ImGui.IsItemHovered())
                    PlainText.Tooltip(tooltip);
            }
            ImGui.PopStyleColor();
            ImGui.Separator();
        }

        public static void PrintRow(string one, string two, string? tooltipOne = null, string? tooltipTwo = null, bool separator = true)
        {
            PrintFormattedCell(one, tooltipOne);
            PrintCell(two, tooltipTwo);

            if(separator)
                ImGui.Separator();
        }

        public static void PrintFormattedCell(string text, string? tooltip = null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
            if(!string.IsNullOrEmpty(tooltip))
            {
                if(ImGui.IsItemHovered()) PlainText.Tooltip(tooltip);
            }
            ImGui.NextColumn();
        }

        public static void PrintCell(string text, string? tooltip = null)
        {
            ImGui.TextUnformatted(text);
            if(!string.IsNullOrEmpty(tooltip))
            {
                if(ImGui.IsItemHovered()) PlainText.Tooltip(tooltip);
            }
            ImGui.NextColumn();
        }

        /// <summary>Snapshot-based ship tooltip for UI ported to the API galaxy model.</summary>
        public static void ShipTooltip(Pulsar4X.Api.ShipSnapshot ship)
        {
            var description = "No orders";
            if(ship.Orders.Count > 0)
            {
                description = "Orders: ";
                foreach(var order in ship.Orders)
                {
                    description += order.Name;
                    description += order.IsRunning ? " (running)" : " (not running)";
                }
            }

            var meta = ship.Automated
                ? CrewRules.AutomatedState
                : (ship.CommanderName == null ? "" : "Commanded by: " + ship.CommanderName);

            DescriptiveTooltip(ship.Name, ship.DesignName, description, () =>
            {
                if (meta.Length > 0)
                    ImGui.TextUnformatted(meta);
                if (!ship.Automated && ship.CrewTracked)
                {
                    ImGui.TextUnformatted(CrewRules.CrewLine(ship.CrewAboard, ship.CrewRequired, ship.CrewBerths));
                    ImGui.TextUnformatted(CrewRules.OfficersLine(ship.OfficersAboard, ship.OfficerSlots));
                    if (ship.NoCaptain)
                        ImGui.TextUnformatted("No captain");
                }
            });
        }

        public static void DescriptiveTooltipRaw(string name, string type, string description, Action? callback = null, bool hideTypeIfSameAsName = false, bool hideDescriptionColor = false)
        {
            ImGui.SetNextWindowSize(Styles.ToolTipsize);
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(Utils.Truncate(name, 32));
            if(type.IsNotNullOrEmpty() && (!hideTypeIfSameAsName || (hideTypeIfSameAsName && !type.Equals(name))))
            {
                var size = ImGui.GetContentRegionAvail();
                var text = Utils.Truncate(type, 21);
                var textSize = ImGui.CalcTextSize(text);
                ImGui.SameLine();
                ImGui.SetCursorPosX(size.X - textSize.X);
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                ImGui.TextUnformatted(text);
                ImGui.PopStyleColor();
            }
            var showDescription = description.IsNotNullOrEmpty();

            if(showDescription || callback != null)
            {
                ImGui.Separator();
            }

            if(!hideDescriptionColor) ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            if(showDescription)
            {
                PlainText.Wrapped(description);
            }
            callback?.Invoke();
            if(!hideDescriptionColor) ImGui.PopStyleColor();
            ImGui.EndTooltip();
        }

        public static void DescriptiveTooltip(string name, string type, string description, Action? callback = null, bool hideTypeIfSameAsName = false, bool hideDescriptionColor = false)
        {
            if(ImGui.IsItemHovered())
                DescriptiveTooltipRaw(name, type, description, callback, hideTypeIfSameAsName, hideDescriptionColor);
        }

        public static void Indent()
        {
            ImGui.InvisibleButton("", Styles.Indent);
            ImGui.SameLine();
        }

        /// <summary>Snapshot-based tech tooltip for UI ported to the API galaxy model.</summary>
        public static void TechTooltip(Pulsar4X.Api.TechSnapshot tech)
        {
            if (ImGui.IsItemHovered())
            {
                DescriptiveTooltip(
                    tech.Name,
                    tech.CategoryName,
                    $"{tech.Description}\n\nProgress: {tech.ResearchProgress}/{tech.ResearchCost}");
            }
        }

        /// <summary>
        /// Portrait, service lines, skill domains, known skills, and bonuses. The personnel
        /// card, the assign chooser, and the entity card all use this.
        /// </summary>
        public static void PersonCard(GlobalUIState state, CommanderSnapshot person, DateTime now, float portraitSize = PortraitRenderer.SmallSize)
        {
            float headerPadding = 4f;
            float headerHeight = portraitSize + headerPadding * 2;

            var drawList = ImGui.GetWindowDrawList();
            Vector2 headerMin = ImGui.GetCursorScreenPos();
            Vector2 headerMax = new Vector2(
                headerMin.X + ImGui.GetContentRegionAvail().X,
                headerMin.Y + headerHeight);
            uint headerBgColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.2f, 0.2f, 0.25f, 1.0f));
            drawList.AddRectFilled(headerMin, headerMax, headerBgColor, 4.0f);

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + headerPadding);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + headerPadding);

            PortraitRenderer.For(state).DrawPerson(person, portraitSize);
            ImGui.SameLine();

            float textHeight = ImGui.GetTextLineHeight();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (portraitSize - textHeight) / 2);
            ImGui.TextUnformatted(person.Name);

            ImGui.SetCursorPosY(headerMin.Y - ImGui.GetWindowPos().Y + headerHeight + headerPadding);

            ImGui.Columns(2, "PersonCardColumns", false);
            ImGui.SetColumnWidth(0, 120);

            PrintFormattedCell("Type:");
            PrintCell(person.Kind.ToString());

            PrintFormattedCell("Rank:");
            PrintCell(string.IsNullOrEmpty(person.RankName) ? "Rank " + person.Rank : person.RankName);

            PrintFormattedCell("Commissioned:");
            PrintCell(DateDisplay.FormatDate(person.CommissionedOn),
                YearsInService(person.CommissionedOn, now).ToString("F1") + " years of service");

            PrintFormattedCell("Promoted:");
            PrintCell(DateDisplay.FormatDate(person.RankedOn),
                YearsInService(person.RankedOn, now).ToString("F1") + " years in rank");

            PrintFormattedCell("Experience:");
            PrintCell(person.Experience + " / " + person.ExperienceCap);

            PrintFormattedCell("Status:");
            ImGui.PushStyleColor(ImGuiCol.Text, person.IsAssigned ? Styles.OkColor : Styles.GoodColor);
            PrintCell(person.IsAssigned ? "Assigned" : "Available");
            ImGui.PopStyleColor();

            if (person.AssignmentName != null)
            {
                PrintFormattedCell("Assignment:");
                PrintCell(person.AssignmentName);
            }

            ImGui.Columns(1);

            if (person.Doctrine.Count > 0)
            {
                ImGui.NewLine();
                Header("Doctrine");
                ImGui.Columns(2, "DoctrineColumns", false);
                ImGui.SetColumnWidth(0, 120);
                foreach (var axis in person.Doctrine)
                {
                    PrintFormattedCell(axis.Axis + ":", axis.Line);
                    PrintCell(axis.Label, axis.Line);
                }
                ImGui.Columns(1);
            }

            if (person.Domains.Count > 0 || person.Skills.Count > 0)
            {
                ImGui.NewLine();
                Header("Skills");
                if (person.Domains.Count > 0)
                {
                    ImGui.Columns(2, "SkillDomainColumns", false);
                    ImGui.SetColumnWidth(0, 120);
                    foreach (var domain in person.Domains)
                    {
                        PrintFormattedCell(domain.Name + ":", domain.Line);
                        PrintCell(domain.Points.ToString(),
                            "Quality " + domain.Quality.ToString("0.00", CultureInfo.InvariantCulture)
                            + ". Caps at " + domain.Cap + ".");
                    }
                    ImGui.Columns(1);
                }

                if (person.Skills.Count > 0)
                {
                    if (person.Domains.Count > 0)
                        ImGui.NewLine();
                    foreach (var skill in person.Skills)
                    {
                        ImGui.TextUnformatted(skill.Name);
                        if (!string.IsNullOrEmpty(skill.Line))
                        {
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                            PlainText.Wrapped(skill.Line);
                            ImGui.PopStyleColor();
                        }
                    }
                }
            }

            if (person.Bonuses.Count > 0)
            {
                ImGui.NewLine();
                Header("Bonuses");
                foreach (var bonus in person.Bonuses)
                {
                    string valueStr = bonus.IsPercentage
                        ? $"{bonus.Value * 100:+0.#;-0.#}%"
                        : $"{bonus.Value:+0.#;-0.#}";
                    string bonusText = bonus.Name;
                    if (!string.IsNullOrEmpty(bonus.FilterName))
                        bonusText += " (" + bonus.FilterName + ")";

                    ImGui.PushStyleColor(ImGuiCol.Text, bonus.Value >= 0 ? Styles.GoodColor : Styles.BadColor);
                    ImGui.TextUnformatted(valueStr);
                    ImGui.PopStyleColor();
                    ImGui.SameLine();
                    ImGui.TextUnformatted(bonusText);
                }
            }
        }

        static double YearsInService(DateTime from, DateTime to)
            => (to - from).TotalDays / 365.25;

        /// <summary>
        /// Snapshot-based people chooser for UI ported to the API galaxy model: pass the candidate
        /// commanders (already filtered by kind, e.g. <c>Galaxy.Research.Scientists</c>). Returns the
        /// chosen commander's id when Assign is pressed (-1 for "None"), otherwise
        /// <paramref name="currentlySelectedId"/> unchanged.
        /// </summary>
        public static int PeopleChooser(GlobalUIState state, IReadOnlyList<Pulsar4X.Api.CommanderSnapshot> people,
            int currentlySelectedId, string instanceKey = "default", Action? onCancel = null,
            Func<Pulsar4X.Api.CommanderSnapshot, string>? rowLabel = null, float listWidth = 200f)
        {
            // Track which person is selected in the UI (not yet assigned)
            string selectionKey = $"{instanceKey}_snapshot";
            if(!_peopleChooserSelections.ContainsKey(selectionKey))
            {
                _peopleChooserSelections[selectionKey] = -1;
            }
            int uiSelectedId = _peopleChooserSelections[selectionKey];

            var available = people.Where(p => p.Id != currentlySelectedId).ToList();

            Vector2 contentSize = ImGui.GetContentRegionAvail();
            float leftWidth = listWidth;
            float rightWidth = Math.Max(contentSize.X - leftWidth - 8, 400f);
            float panelHeight = Math.Max(300f, contentSize.Y);

            int returnValue = currentlySelectedId;

            // Left side - scrollable list of people
            if(ImGui.BeginChild("PeopleList", new Vector2(leftWidth, panelHeight), ImGuiChildFlags.Borders))
            {
                Header("Available");

                // Option to unassign (select "None")
                if(currentlySelectedId >= 0)
                {
                    bool isNoneSelected = uiSelectedId == 0; // Use 0 as special "None" marker
                    if(ImGui.Selectable("None (Unassign)", isNoneSelected))
                    {
                        _peopleChooserSelections[selectionKey] = 0;
                    }
                }

                foreach(var person in available)
                {
                    bool isSelected = uiSelectedId == person.Id;

                    // Show assignment status. A custom row already names the posting.
                    string displayName = rowLabel != null
                        ? rowLabel(person)
                        : person.IsAssigned ? person.Name + " *" : person.Name;

                    PortraitRenderer.For(state).DrawPerson(person, PortraitRenderer.SmallSize);
                    ImGui.SameLine();
                    if(ImGui.Selectable(displayName + $"###{person.Id}", isSelected))
                    {
                        _peopleChooserSelections[selectionKey] = person.Id;
                    }

                    if(ImGui.IsItemHovered() && person.IsAssigned)
                    {
                        PlainText.Tooltip(rowLabel != null && !string.IsNullOrEmpty(person.AssignmentName)
                            ? "Currently aboard " + person.AssignmentName + ". Choosing them moves them."
                            : "Currently assigned elsewhere");
                    }
                }
            }
            ImGui.EndChild();

            ImGui.SameLine();

            // Right side - details of selected person with buttons at bottom
            if(ImGui.BeginChild("PersonDetails", new Vector2(rightWidth, panelHeight), ImGuiChildFlags.Borders))
            {
                float buttonHeight = 30f;
                float buttonSpacing = 8f;
                float availableHeight = ImGui.GetContentRegionAvail().Y;
                float detailsHeight = availableHeight - buttonHeight - buttonSpacing;

                if(ImGui.BeginChild("PersonDetailsContent", new Vector2(0, detailsHeight)))
                {
                    var selectedPerson = available.FirstOrDefault(p => p.Id == uiSelectedId);
                    if(uiSelectedId == 0)
                    {
                        Header("Unassign");
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                        ImGui.TextWrapped("Select this to remove the current assignment.");
                        ImGui.PopStyleColor();
                    }
                    else if(selectedPerson != null)
                    {
                        PersonCard(state, selectedPerson, DateTime.UtcNow, PortraitRenderer.SmallSize);
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                        ImGui.TextWrapped("Select a person from the list to view their details.");
                        ImGui.PopStyleColor();
                    }
                }
                ImGui.EndChild();

                // Buttons at bottom of right pane
                float availableWidth = ImGui.GetContentRegionAvail().X;
                bool hasCancel = onCancel != null;
                float buttonWidth = hasCancel ? (availableWidth - 8) / 2 : availableWidth;

                bool canAssign = uiSelectedId != -1;
                if(!canAssign)
                {
                    ImGui.BeginDisabled();
                }

                if(ImGui.Button("Assign", new Vector2(buttonWidth, buttonHeight)))
                {
                    returnValue = uiSelectedId == 0 ? -1 : uiSelectedId; // Convert "None" (0) back to -1
                    _peopleChooserSelections[selectionKey] = -1; // Reset selection
                }

                if(!canAssign)
                {
                    ImGui.EndDisabled();
                }

                if(hasCancel)
                {
                    ImGui.SameLine();
                    if(ImGui.Button("Cancel", new Vector2(buttonWidth, buttonHeight)))
                    {
                        _peopleChooserSelections[selectionKey] = -1; // Reset selection
                        onCancel?.Invoke();
                    }
                }
            }
            ImGui.EndChild();

            return returnValue;
        }

    }
}
