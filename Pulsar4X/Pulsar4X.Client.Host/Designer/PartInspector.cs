using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    /// <summary>One line of the part inspector: a section heading (no value) or a label and its value. A resource has its good's id.</summary>
    public readonly record struct InspectRow(string Section, string Label, string Value, string GoodId = "");

    /// <summary>
    /// ADA-339: the ship designer's Inspect tab. Every stat of one component design: what it is, its size and crew, its cost,
    /// the parameters it was designed with, each attribute's own description, and its description.
    /// </summary>
    public static class PartInspector
    {
        public const string General = "General";
        public const string Cost = "Cost";
        public const string Parameters = "Design parameters";
        public const string Attributes = "Attributes";
        public const string Description = "Description";

        /// <summary>The inspector's rows for <paramref name="design"/>, in display order, grouped by section.</summary>
        public static List<InspectRow> Rows(ComponentDesign design, FactionInfoDB? info)
        {
            var rows = new List<InspectRow>();
            void Add(string section, string label, string value) => rows.Add(new InspectRow(section, label, value));

            Add(General, "Type", design.ComponentType);
            if (!string.IsNullOrEmpty(design.TemplateName))
                Add(General, "Template", design.TemplateName);
            Add(General, "Layout group", ShipDesignLayout.CategoryOf(design).ToString());
            Add(General, "Mount", design.ComponentMountType.ToString());
            Add(General, "Mass", Stringify.Mass(design.MassPerUnit));
            Add(General, "Volume", Stringify.Volume(design.VolumePerUnit));
            Add(General, "Density", design.Density.ToString("0.#", CultureInfo.InvariantCulture) + " kg/m³");
            Add(General, "Crew required", design.CrewReq.ToString(CultureInfo.InvariantCulture));
            int bunks = ShipCrew.BerthsPer(design);
            if (bunks > 0)
                Add(General, "Bunks", bunks.ToString(CultureInfo.InvariantCulture));
            if (ShipCrew.IsBridge(design))
                Add(General, "Bridge", "yes, " + ShipCrew.SlotsPer(design).ToString(CultureInfo.InvariantCulture) + " officer slots");
            if (design.TryGetAttribute<PowerConsumerAtb>(out var consumer) && consumer.Draw_kW > 0)
                Add(General, "Power draw", Stringify.Power(consumer.Draw_kW));
            if (design.DestructionPercent > 0)
                Add(General, "Destruction", (design.DestructionPercent * 100).ToString("0.#", CultureInfo.InvariantCulture) + " %");
            if (design.AspectRatio != 1f)
                Add(General, "Aspect ratio", design.AspectRatio.ToString("0.##", CultureInfo.InvariantCulture));
            if (design.IsObsolete)
                Add(General, "Status", "Obsolete");

            Add(Cost, "Build points", design.IndustryPointCosts.ToString("N0", CultureInfo.InvariantCulture));
            if (design.CreditCost != 0)
                Add(Cost, "Credits", Stringify.Money((decimal)design.CreditCost, 0));
            foreach (var cost in (design.ResourceCosts ?? new Dictionary<string, long>()).OrderBy(c => c.Key, System.StringComparer.Ordinal))
                rows.Add(new InspectRow(Cost, info != null ? DesignerWidgetHelper.GoodName(info, cost.Key) : cost.Key,
                    cost.Value.ToString("N0", CultureInfo.InvariantCulture), cost.Key));

            foreach (var prop in (design.TemplatePropertyValues ?? new()).OrderBy(p => p.propName, System.StringComparer.Ordinal))
                Add(Parameters, prop.propName, prop.propValue switch
                {
                    double d => d.ToString("0.###", CultureInfo.InvariantCulture),
                    float f => f.ToString("0.###", CultureInfo.InvariantCulture),
                    null => "",
                    var v => v.ToString() ?? "",
                });

            foreach (var atb in design.AttributesByType.Values.Where(a => a != null)
                         .Select(a => (name: a.AtbName() ?? a.GetType().Name, text: a.AtbDescription() ?? ""))
                         .OrderBy(a => a.name, System.StringComparer.Ordinal))
                Add(Attributes, atb.name, atb.text);

            if (!string.IsNullOrWhiteSpace(design.Description))
                Add(Description, "", design.Description);
            return rows;
        }

        /// <summary>Draws <see cref="Rows"/> as a two-column table under section headings; wrapped values, so it fits a narrow column.</summary>
        public static void Display(ComponentDesign design, FactionInfoDB info)
        {
            ImGui.TextWrapped(design.Name.Replace("%", "%%"));
            if (DesignerWidgetHelper.IsPrototype(info.Data, design))
            {
                ImGui.SameLine();
                ImGui.TextColored(PrototypeDesignUi.Colour, PrototypeDesignUi.Tag.Trim());
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(PrototypeDesignUi.Tooltip);
            }
            string section = "";
            bool table = false;
            foreach (var row in Rows(design, info))
            {
                if (row.Section != section)
                {
                    if (table)
                        ImGui.EndTable();
                    table = false;
                    section = row.Section;
                    ImGui.Spacing();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.Text(section);
                    ImGui.PopStyleColor();
                    ImGui.Separator();
                    if (section != Description)
                    {
                        table = ImGui.BeginTable("##inspect-" + section, 2, ImGuiTableFlags.SizingStretchProp);
                        if (table)
                        {
                            ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthStretch, 0.45f);
                            ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.55f);
                        }
                    }
                }
                if (table)
                {
                    ImGui.TableNextColumn();
                    if (row.GoodId.Length > 0)
                        GoodInspectorWindow.Link(row.GoodId, row.Label, px: ImGui.GetFontSize(), width: ImGui.GetContentRegionAvail().X);
                    else
                        ImGui.TextWrapped(row.Label.Replace("%", "%%"));
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(row.Value.Length == 0 ? "-" : row.Value.Replace("%", "%%"));
                }
                else
                    ImGui.TextWrapped(row.Value.Replace("%", "%%"));
            }
            if (table)
                ImGui.EndTable();
        }
    }
}
