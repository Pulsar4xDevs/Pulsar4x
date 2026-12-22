using System.Globalization;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A colony's migration status (passengers and migration goal, 20 Dec 2026): who waits here to leave and for where, the
    /// colonists it is taking in, its open jobs and wage pull, the ships on those passenger routes, and plain words when
    /// nobody is moving. Shown on the Shipping and Workforce tabs.
    /// </summary>
    public static class MigrationDisplay
    {
        public static void Display(MigrationView migration)
        {
            PlainText.Disabled(MigrationLabels.SectionTitle);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(MigrationLabels.ListingTooltip);
            if (ImGui.BeginTable("##migration-summary", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
            {
                Row("Waiting to leave", Count(migration.Waiting), "People here who signed up to move and wait for a ship with Passenger Quarters.");
                Row("Taking in", Count(migration.Accepting), "Colonists this colony agreed to take: it has housing room for them.");
                Row("Open jobs", Count(migration.OpenJobs), "Staff wanted here less everyone already living here. Higher wages draw volunteers only to open jobs.");
                Row("Migration pull", ColonyWorkforceDisplay.FactorText(migration.Pull),
                    "1.2 while luxuries are met, times the wage level pull (0.5 at 0%, 1 at 100%, 1.5 at 200%). A colony that pulls harder than another draws its civilians.");
                ImGui.EndTable();
            }

            foreach (var route in migration.Routes)
            {
                ImGui.PushID("migration-" + route.DestinationId + "-" + route.Species);
                PlainText.Wrapped(MigrationLabels.RouteLine(route));
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(MigrationLabels.ListingTooltip);
                ImGui.PopID();
            }
            if (!string.IsNullOrEmpty(migration.Status))
                PlainText.Wrapped(migration.Status);
        }

        static void Row(string name, string value, string tip)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            PlainText.Colored(Styles.DescriptiveColor, name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(value);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(tip);
        }

        static string Count(long people) => people.ToString("N0", CultureInfo.InvariantCulture);
    }
}
