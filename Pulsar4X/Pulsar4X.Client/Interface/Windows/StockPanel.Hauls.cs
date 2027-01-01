using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public partial class StockPanel
    {
        /// <summary>One card per market office with something under way: migration and sealed hauls.</summary>
        private void HaulsPage(List<(string SystemId, EntitySnapshot Office, int Count)> offices, IClientGalaxy galaxy)
        {
            if (offices.Count == 0)
            {
                Kit.Empty("hauls-none", Kit.Glyph.Rocket, "Nothing under way",
                    "A haul shows here when a market office seals a shipment; a relocation when people move between colonies.", height: 130);
                return;
            }

            foreach (var (systemId, office, count) in offices)
            {
                bool own = office.Relation == OwnerRelation.Owned;
                string name = office.GetView<NameView>()?.Name ?? "?";
                var book = office.GetView<IntelBookView>();
                var system = galaxy.GetSystem(systemId);
                ImGui.PushID(office.Id);
                if (Kit.BeginCard("hauls-office", own ? null : Kit.Violet))
                {
                    Kit.IconTile(Kit.Glyph.Rocket, own ? Kit.Teal : Kit.Violet, 36);
                    ImGui.SameLine(0, 14);
                    ImGui.BeginGroup();
                    Kit.Title(name, Kit.TitlePx + 1);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
                    Kit.Small(own ? "Your market office" : "Another faction's office: you see it through a trade grant");
                    ImGui.EndGroup();
                    Kit.RightAlign(Kit.Measure($"{count} under way", Kit.SmallPx).X + 24);
                    Kit.Pill($"{count} under way", Kit.Teal);

                    // People moving.
                    if (office.GetView<MigrationView>() is { } migration)
                    {
                        Kit.Eyebrow("Migration");
                        MigrationDisplay.Display(migration);
                    }

                    // Sealed shipments.
                    var hauls = book?.Rows.Where(r => r.Kind == IntelKind.Haul).ToList() ?? new List<IntelRowView>();
                    if (hauls.Count > 0)
                    {
                        Kit.Eyebrow($"Hauls · {hauls.Count}");
                        bool canEdit = book!.CanEdit;
                        foreach (var row in hauls)
                        {
                            string from = string.IsNullOrEmpty(row.SourceName) ? "?" : row.SourceName;
                            string to = string.IsNullOrEmpty(row.DestName) ? "?" : row.DestName;
                            string ship = ShipName(system, row);
                            string detail = $"{from}  >  {to}  ·  fee {Stringify.Money(row.Ask, 0, CultureInfo.CurrentCulture)}  ·  "
                                + (row.ClaimantId < 0 ? "waiting for a ship" : $"carried by {ship}");
                            HaulRow(Kit.Glyph.Box, row.ClaimantId < 0 ? Kit.Warning : Kit.Teal, row.Name, detail,
                                () => IntelDisplay.HaulButtons(office.Id, row, canEdit, system, _uiState), row.Subject);
                        }
                    }
                }
                Kit.EndCard();
                ImGui.PopID();
            }
        }

        /// <summary>A line under way: a glyph, what moves, one line of where and who; optional buttons under it.</summary>
        private static void HaulRow(Kit.Glyph glyph, Vector4 tone, string title, string detail, System.Action? buttons, string? id = null)
        {
            ImGui.PushID(id ?? title);
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(p + new Vector2(14, 18), 14, Kit.U32(Kit.Alpha(tone, 0.16f)), 24);
            Kit.DrawGlyph(dl, glyph, p + new Vector2(14, 18), 14, Kit.U32(tone));
            float w = ImGui.GetContentRegionAvail().X - 40;
            Kit.TextFit(p + new Vector2(40, 2), title, w, Kit.Text);
            Kit.TextFit(p + new Vector2(40, 22), detail, w, Kit.Muted, Kit.SmallPx);
            ImGui.Dummy(new Vector2(w + 40, 40));
            if (buttons != null)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 40);
                ImGui.BeginGroup();
                buttons();
                ImGui.EndGroup();
            }
            ImGui.PopID();
        }

        static string ShipName(IClientSystem? system, IntelRowView row)
        {
            if (row.ClaimantId < 0)
                return "";
            string? name = system?.GetEntity(row.ClaimantId)?.GetView<NameView>()?.Name;
            return string.IsNullOrEmpty(name) ? "a ship" : name;
        }
    }
}
