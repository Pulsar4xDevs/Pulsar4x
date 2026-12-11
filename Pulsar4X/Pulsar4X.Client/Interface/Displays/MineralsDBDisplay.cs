using System;
using ImGuiNET;

namespace Pulsar4X.Client
{
    public static class MineralsDBDisplay
    {
        /// <summary>Snapshot-based mineral-deposit display for UI ported to the API galaxy model
        /// (amounts arrive pre-masked/obscured from the server). Deposits are grouped by layer
        /// (Crust, Mantle, Seabed); a layer the faction has not surveyed reads Locked.
        /// <paramref name="geo"/> is the body's survey view, used to tell a locked layer from an empty one.</summary>
        public static void Display(this Pulsar4X.Api.MineralDepositsView deposits, int entityId, Pulsar4X.Api.GeoSurveyView? geo = null)
        {
            if (GeoSurveyUi.MineralsArePartial(geo))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Surface survey only: amounts are approximate. A crust survey gives exact figures.");
                ImGui.PopStyleColor();
            }

            foreach (var group in GeoSurveyUi.GroupDeposits(deposits.Deposits, geo))
            {
                if (!group.Exists)
                    continue;

                ImGui.PushID("deposit-layer-" + group.Layer);
                // A lone crust group needs no heading; grouping only matters once other layers exist.
                bool showHeading = group.Layer != Pulsar4X.Api.DepositLayer.Crust || geo?.Layers is { Count: > 0 };
                bool open = true;
                if (showHeading)
                    open = ImGui.TreeNodeEx(group.Title + "###layer", ImGuiTreeNodeFlags.DefaultOpen);
                if (open)
                {
                    if (group.Rows.Count == 0)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, group.Locked ? Styles.BadColor : Styles.DescriptiveColor);
                        ImGui.TextUnformatted(group.Note);
                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        DrawTable(group, entityId);
                    }
                    if (showHeading)
                        ImGui.TreePop();
                }
                ImGui.PopID();
            }
        }

        private static void DrawTable(DepositGroup<Pulsar4X.Api.MineralDepositRow> group, int entityId)
        {
            if (!ImGui.BeginTable("###MineralTable" + entityId + group.Layer, 3,
                    ImGuiTableFlags.BordersV | ImGuiTableFlags.BordersOuterH | ImGuiTableFlags.RowBg))
                return;
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Amount");
            ImGui.TableSetupColumn("Accessibility");
            ImGui.TableHeadersRow();

            foreach (var deposit in group.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(deposit.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(GeoSurveyUi.AmountText(deposit));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(deposit.Accessibility.ToString("0.00"));
            }
            ImGui.EndTable();
        }
    }
}
