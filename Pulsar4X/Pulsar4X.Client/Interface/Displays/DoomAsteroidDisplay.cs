using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The splitting doom asteroid on the entity card: a tracked body's chance of hitting its target (rough at first, firming up
    /// with tracking), a piece's size and material, the debris cloud's spread and Earth share, what a crust survey found inside the
    /// rock, and the list of every tracked piece of the same rock. The chance comes from tracking orbits only: no strike forecast.
    /// </summary>
    public static class DoomAsteroidDisplay
    {
        /// <summary>The tooltip on every chance: what it is and what it is not.</summary>
        public const string ChanceTip = "From tracking this body's orbit only. It starts rough and firms up the longer the body is tracked;\n"
                                        + "a hit or a split starts the tracking again. It is not a forecast of what any weapon will do.";

        /// <summary>The colour of a chance: red when likely, yellow when possible, green when unlikely.</summary>
        public static Vector4 ColourOf(double chance) => chance >= 0.5 ? Styles.BadColor : chance >= 0.01 ? Styles.OkColor : Styles.GoodColor;

        /// <summary>
        /// Coloured text drawn as is. A chance or a share carries a "%", which ImGui's TextColored and BulletText read as a
        /// printf format (a crash), so they are never given one.
        /// </summary>
        public static void Coloured(Vector4 colour, string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, colour);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }

        /// <summary>The map label's suffix for a doom body or a debris cloud: "  62% (rough)"; "" for anything else.</summary>
        public static string LabelSuffix(EntitySnapshot entity)
        {
            if (entity.GetView<DoomBodyView>() is { } doom && doom.State is "Inbound" or "Deflected")
                return $"  {doom.ChanceText}";
            if (entity.GetView<DebrisCloudView>() is { } cloud)
                return $"  {cloud.TargetName} share {cloud.ShareText}";
            return "";
        }

        public static void Display(IClientSystem? system, EntitySnapshot entity, DateTime now)
        {
            if (entity.GetView<DoomBodyView>() is { } doom)
            {
                ImGui.Separator();
                ImGui.TextUnformatted($"Chance of hitting {doom.TargetName}:");
                ImGui.SameLine();
                Coloured(ColourOf(doom.Chance), doom.ChanceText);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(ChanceTip + $"\nSpread of its predicted miss: {doom.SigmaKm:N0} km.");
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(doom.OutcomeText);
                if (doom.IsPiece)
                    ImGui.TextUnformatted($"Piece of {doom.RootName}: {doom.Material.ToLowerInvariant()}, {doom.DiameterM:N0} m across"
                                         + (doom.Generation > 1 ? $" (split {doom.Generation} times)" : ""));
                ImGui.PopStyleColor();
            }

            if (entity.GetView<DebrisCloudView>() is { } cloud)
            {
                ImGui.Separator();
                ImGui.TextUnformatted($"Debris cloud of {cloud.RootName}");
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted($"{cloud.TotalMassKg / 1000:N0} t of pieces too small to track, spreading at {cloud.DispersalMs:0.##} m/s");
                ImGui.TextUnformatted($"Now {2 * cloud.RadiusAt(now) / 1000:N0} km wide; passes {cloud.TargetName} {cloud.PassageDate:yyyy-MM-dd}, "
                                      + $"{2 * cloud.RadiusAt(cloud.PassageDate) / 1000:N0} km wide by then");
                ImGui.PopStyleColor();
                ImGui.TextUnformatted($"Share that meets {cloud.TargetName}:");
                ImGui.SameLine();
                Coloured(ColourOf(cloud.EarthShare), cloud.ShareText);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip("The part of the cloud the target sweeps up at its passage. It falls as a meteor shower whose damage\n"
                                     + "is capped at one small (10 m) airburst.");
            }

            if (entity.GetView<AsteroidInteriorView>() is { } inside && ImGui.CollapsingHeader("Interior"))
            {
                ImGui.TextUnformatted($"{(inside.Structure == "RubblePile" ? "Rubble pile" : "Monolith")}, mostly {inside.DominantClass.ToLowerInvariant()}");
                if (inside.Features.Count == 0)
                    ImGui.TextDisabled("No veins, pockets, voids or seams found.");
                foreach (var f in inside.Features.OrderBy(f => f.Kind))
                {
                    string what = f.Kind switch
                    {
                        "Seam" => $"weak seam, {2 * f.SizeM:N0} m long, {f.Strength:P0} of the rock's strength",
                        "Vein" => $"{f.Material.ToLowerInvariant()} vein, {2 * f.SizeM:N0} m thick",
                        "IcePocket" => $"ice pocket, {2 * f.SizeM:N0} m across",
                        _ => $"void, {2 * f.SizeM:N0} m across",
                    };
                    ImGui.Bullet();
                    ImGui.TextUnformatted(what);
                }
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextWrapped("Icy and seamed rocks split more easily; iron pieces reach the ground at smaller sizes.");
                ImGui.PopStyleColor();
            }

            PieceList(system, entity);
        }

        /// <summary>Every tracked piece of the same rock, and its debris clouds, with each one's chance.</summary>
        static void PieceList(IClientSystem? system, EntitySnapshot entity)
        {
            int? root = entity.GetView<DoomBodyView>()?.RootId ?? entity.GetView<DebrisCloudView>()?.RootId;
            if (system == null || root == null)
                return;
            var pieces = system.Entities.Where(e => e.GetView<DoomBodyView>() is { IsPiece: true } d && d.RootId == root)
                .OrderByDescending(e => e.GetView<DoomBodyView>()!.MassKg).ToList();
            var clouds = system.Entities.Where(e => e.GetView<DebrisCloudView>()?.RootId == root).ToList();
            if (pieces.Count == 0 && clouds.Count == 0)
                return;
            string rootName = pieces.FirstOrDefault()?.GetView<DoomBodyView>()?.RootName ?? clouds[0].GetView<DebrisCloudView>()!.RootName;
            if (!ImGui.CollapsingHeader($"Pieces of {rootName} ({pieces.Count})###doompieces", ImGuiTreeNodeFlags.DefaultOpen))
                return;
            if (!ImGui.BeginTable("##doompieces", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                return;
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Size");
            ImGui.TableSetupColumn("Material");
            ImGui.TableSetupColumn("Chance of hitting");
            ImGui.TableSetupColumn("Outcome");
            ImGui.TableHeadersRow();
            foreach (var p in pieces)
            {
                var d = p.GetView<DoomBodyView>()!;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.GetView<NameView>()?.Name ?? "?");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{d.DiameterM:N0} m");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(d.Material.ToLowerInvariant());
                ImGui.TableNextColumn();
                Coloured(ColourOf(d.Chance), d.ChanceText);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(ChanceTip);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(d.OutcomeText);
            }
            foreach (var c in clouds)
            {
                var v = c.GetView<DebrisCloudView>()!;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(c.GetView<NameView>()?.Name ?? "debris");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{v.TotalMassKg / 1000:N0} t");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("cloud");
                ImGui.TableNextColumn();
                Coloured(ColourOf(v.EarthShare), $"{v.ShareText} share");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"passes {v.PassageDate:yyyy-MM-dd}");
            }
            ImGui.EndTable();
        }
    }
}
