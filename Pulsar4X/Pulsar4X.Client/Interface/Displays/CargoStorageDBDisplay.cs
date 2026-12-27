using System.Linq;
using ImGuiNET;
using System;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Client
{
    public static class CargoStorageDBDisplay
    {
        // Why the last Install was refused (e.g. a seabed mine on a body with no ocean). Keyed by holder.
        private static readonly CommandRefusalNotice InstallNotice = new();

        /// <summary>Snapshot-based cargo display for UI ported to the API galaxy model.
        /// <paramref name="holderId"/> is the colony/ship holding the cargo (the command target).
        /// <paramref name="readOnly"/> skips the command menu.</summary>
        public static void Display(this Pulsar4X.Api.CargoStorageView storage, int holderId, GlobalUIState uiState, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.DefaultOpen, bool readOnly = false)
        {
            InstallNotice.Draw(holderId);
            foreach(var store in storage.Stores)
            {
                double percent = ((store.MaxVolume - store.FreeVolume) / store.MaxVolume) * 100;
                // Cargo drop pods 1219: unpacked cargo can sit in a colony with no storage built.
                string header = store.MaxVolume > 0
                    ? store.TypeName + " Storage (" + percent.ToString("0.#") + "% full)"
                    : store.TypeName + " Storage (no storage built)";

                ImGui.PushID(holderId.ToString());
                if(ImGui.CollapsingHeader(header + "###" + store.TypeId, flags))
                {
                    ImGui.Columns(2, "##cargo-store-" + store.TypeId, true);
                    DisplayHelpers.PrintRow("Total Volume", Stringify.VolumeLtr(store.MaxVolume));
                    DisplayHelpers.PrintRow("Available Volume", Stringify.VolumeLtr(store.FreeVolume), null, null, false);
                    ImGui.Columns(1);

                    if(ImGui.BeginTable("###" + store.TypeId, 3, Styles.TableFlags))
                    {
                        ImGui.TableSetupColumn("Item");
                        ImGui.TableSetupColumn("Quantity");
                        ImGui.TableSetupColumn("Volume");
                        ImGui.TableHeadersRow();

                        foreach(var item in store.Items)
                        {
                            ImGui.TableNextColumn();
                            if(ImGui.Selectable(item.Name + "##" + item.Id, false, ImGuiSelectableFlags.SpanAllColumns)) {}
                            if(item.ItemKind.Length > 0)
                            {
                                DisplayHelpers.DescriptiveTooltip(item.Name, item.ItemKind, item.Description);
                            }
                            // Cargo drop pods 1219: packed cargo tagged as Create Transfer tags it.
                            if(item.IsPacked)
                            {
                                ImGui.SameLine();
                                ImGui.TextColored(CreateTransferWindow.DropPodColour, "[Drop pod]");
                            }
                            if(Pulsar4X.Api.MigrationLabels.IsColonists(item))
                            {
                                ImGui.SameLine();
                                PlainText.Disabled(Pulsar4X.Api.MigrationLabels.Badge);
                                if(ImGui.IsItemHovered())
                                    PlainText.Tooltip(Pulsar4X.Api.MigrationLabels.CargoDescription);
                            }
                            if(item.ShowInstall && !readOnly)
                            {
                                AddContextMenu(item, holderId, storage.InstallColonyIds, uiState);
                            }
                            if(item.Blend != null)
                            {
                                ImGui.SameLine();
                                BlendUi.Badge(holderId + ":" + item.CargoId, item.Blend);
                                if(BlendUi.IsPinned(holderId + ":" + item.CargoId))
                                    BlendUi.Breakdown(item.Blend);
                            }
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(Stringify.Quantity(item.Units, "##.##"));
                            if(ImGui.IsItemHovered())
                            {
                                ImGui.BeginTooltip();
                                ImGui.TextUnformatted("+" + Stringify.Quantity(item.UnitsInEscrow) + " in escro");
                                ImGui.TextUnformatted("Mass: " + Stringify.Mass(item.MassStoredKg) + " (" + Stringify.Mass(item.MassPerUnitKg) + " each)");

                                ImGui.TextUnformatted("can store " + Stringify.Quantity(item.FreeUnitSpace) + " more items");
                                ImGui.EndTooltip();
                            }
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(Stringify.VolumeLtr(item.VolumeStored));
                            if (ImGui.IsItemHovered())
                            {
                                ImGui.BeginTooltip();
                                ImGui.TextUnformatted("Volume: " + Stringify.VolumeLtr(item.VolumeStored) + " (" + Stringify.Volume(item.VolumePerUnit, "#.#####") + " each)");
                                ImGui.EndTooltip();
                            }
                        }

                        ImGui.EndTable();
                    }
                    FluidTankSelectorUi.Draw(store, holderId, uiState, readOnly);
                }
                ImGui.PopID();
            }
        }

        private static void AddContextMenu(Pulsar4X.Api.CargoItemView item, int holderId, System.Collections.Generic.IReadOnlyList<int> colonyIds, GlobalUIState uiState)
        {
            ImGui.PushID(item.Id);
            if(ImGui.BeginPopupContextItem("###cargo-item-" + item.Id))
            {
                ImGui.TextUnformatted(item.Name);
                ImGui.Separator();

                if(!item.CanInstall)
                    ImGui.BeginDisabled();
                if(ImGui.MenuItem("Install") && item.CanInstall)
                {
                    if(colonyIds.Count > 0)
                    {
                        int colonyId = ColonyConstructionDisplay.PickedColony(holderId, colonyIds);
                        InstallNotice.Watch(holderId, uiState.GameClient?.SubmitCommandAsync(
                            new Pulsar4X.Api.InstallComponentCommand(holderId, item.Id, colonyId)));
                    }
                    else
                    {
                        InstallNotice.Watch(holderId, uiState.GameClient?.SubmitCommandAsync(
                            new Pulsar4X.Api.InstallComponentCommand(holderId, item.Id)));
                    }
                }
                if(!item.CanInstall)
                    ImGui.EndDisabled();
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(item.CanInstall
                        ? $"Queue a mount ({item.MountCost:N0} installation points)."
                        : "No colony in transfer range.");
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                if(ImGui.MenuItem("Destroy"))
                {

                }
                ImGui.PopStyleColor();
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }

    }
}
