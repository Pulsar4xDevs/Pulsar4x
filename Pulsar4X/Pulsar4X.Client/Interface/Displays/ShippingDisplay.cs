using System.Collections.Generic;
using System.Globalization;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A colony's migration status (<see cref="MigrationDisplay"/>) and the haul rows for its office. Migration needs no
    /// Logistics Office; the haul commands are the ones the market and intel lists used.
    /// </summary>
    public static class ShippingDisplay
    {
        public static void Display(
            EntitySnapshot office, MarketView? market, IntelBookView? book, IClientSystem? system, GlobalUIState uiState)
        {
            var migration = office.GetView<MigrationView>();
            var hauls = new List<IntelRowView>();
            if (book != null)
            {
                foreach (var row in book.Rows)
                {
                    if (row.Kind == IntelKind.Haul)
                        hauls.Add(row);
                }
            }

            if (migration == null && hauls.Count == 0)
            {
                ImGui.Text("No migration or hauls at this colony yet.");
                return;
            }

            if (migration != null)
                MigrationDisplay.Display(migration);

            if (hauls.Count == 0)
                return;
            if (migration != null)
                ImGui.Separator();
            ImGui.TextDisabled("Hauls");
            bool canEdit = book != null && book.CanEdit;
            foreach (var row in hauls)
            {
                ImGui.PushID(office.Id + ":" + row.Subject);
                ImGui.TextWrapped(row.Name);
                string from = string.IsNullOrEmpty(row.SourceName) ? "—" : row.SourceName;
                string to = string.IsNullOrEmpty(row.DestName) ? "—" : row.DestName;
                ImGui.TextWrapped("Fee " + row.Ask.ToString(CultureInfo.InvariantCulture)
                    + "    From " + from
                    + "    To " + to);
                ImGui.TextWrapped("Ship " + ClaimantName(system, row));
                IntelDisplay.HaulButtons(office.Id, row, canEdit, system, uiState);
                ImGui.PopID();
                ImGui.Spacing();
            }
        }

        static string ClaimantName(IClientSystem? system, IntelRowView row)
        {
            if (row.ClaimantId < 0)
                return "—";
            var ship = system?.GetEntity(row.ClaimantId);
            string? name = ship?.GetView<NameView>()?.Name;
            if (string.IsNullOrEmpty(name))
                return "Claimed";
            return name;
        }
    }
}
