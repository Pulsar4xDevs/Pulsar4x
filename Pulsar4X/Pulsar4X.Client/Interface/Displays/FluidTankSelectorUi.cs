using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Per-tank fluid selector: under a fluid store, a folded "Fluid tanks" list with one dropdown per built fluid tank,
/// Any (any fluid) or one fluid. A tank set to one fluid only ever holds that fluid.
/// </summary>
public static class FluidTankSelectorUi
{
    static readonly CommandRefusalNotice Notice = new();

    public static void Draw(CargoTypeStoreView store, int holderId, GlobalUIState uiState, bool readOnly)
    {
        if (store.FluidTanks.Count == 0)
            return;
        Notice.Draw(holderId);
        if (!ImGui.TreeNodeEx($"Fluid tanks ({store.FluidTanks.Count})###fluid-tanks-{holderId}", ImGuiTreeNodeFlags.None))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextWrapped("Each tank holds one fluid at a time. Any takes any fluid; a tank set to one fluid only stores that fluid, so other fluids cannot fill it.");
        ImGui.PopStyleColor();
        if (ImGui.BeginTable("##fluid-tank-selector", 3, Styles.TableFlags))
        {
            ImGui.TableSetupColumn("Tank");
            ImGui.TableSetupColumn("Volume");
            ImGui.TableSetupColumn("Stores");
            ImGui.TableHeadersRow();
            foreach (var tank in store.FluidTanks)
            {
                ImGui.PushID(tank.InstanceId);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(tank.Working ? tank.Name : tank.Name + " (not working)");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Stringify.VolumeLtr(tank.VolumeM3));
                ImGui.TableNextColumn();
                if (readOnly)
                {
                    ImGui.TextUnformatted(tank.GoodName);
                }
                else
                {
                    ImGui.SetNextItemWidth(160f);
                    if (ImGui.BeginCombo("##stores", tank.GoodName))
                    {
                        if (ImGui.Selectable("Any", tank.GoodId == null) && tank.GoodId != null)
                            Notice.Watch(holderId, uiState.GameClient?.SubmitCommandAsync(new SetFluidTankGoodCommand(holderId, tank.InstanceId, null)));
                        foreach (var choice in store.FluidChoices)
                        {
                            if (ImGui.Selectable(choice.Name, tank.GoodId == choice.GoodId) && tank.GoodId != choice.GoodId)
                                Notice.Watch(holderId, uiState.GameClient?.SubmitCommandAsync(new SetFluidTankGoodCommand(holderId, tank.InstanceId, choice.GoodId)));
                        }
                        ImGui.EndCombo();
                    }
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip("What this tank stores. Changing it is refused while a stored fluid would no longer fit.");
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.TreePop();
    }
}
