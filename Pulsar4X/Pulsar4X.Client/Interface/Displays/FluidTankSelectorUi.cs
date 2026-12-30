using System;
using System.Collections.Generic;
using System.Numerics;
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

        // One fill bar per stored fluid: what it holds out of what it can use, with the amounts on the bar, in the warning
        // colour near the storage warning's level.
        for (int i = 0; i < store.FluidRooms.Count; i++)
        {
            var fluid = store.FluidRooms[i];
            if (i > 0)
                ImGui.SameLine(0, 16);
            float fraction = fluid.UsableM3 > 0 ? (float)Math.Clamp(fluid.HeldM3 / fluid.UsableM3, 0, 1) : fluid.HeldM3 > 0 ? 1f : 0f;
            if (fluid.NearLimit)
            {
                ImGui.PushStyleColor(ImGuiCol.PlotHistogram, Styles.MediocreColor);
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
            }
            ImGui.ProgressBar(fraction, new Vector2(220f, 0), $"{fluid.Name} {fluid.HeldM3:N0} / {fluid.UsableM3:N0} m³");
            if (fluid.NearLimit)
                ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip($"{fluid.Name} holds {fluid.HeldM3:N0} m³ and can hold {fluid.UsableM3:N0} m³ in these tanks: the tanks it holds, those set to it, and the Any tanks no other fluid holds."
                    + (fluid.OthersText.Length > 0 ? " " + fluid.OthersText : "")
                    + (fluid.NearLimit ? " It is near its limit though the tanks as a whole may have room." : ""));
        }

        if (!ImGui.TreeNodeEx($"Fluid tanks ({store.FluidTanks.Count})###fluid-tanks-{holderId}", ImGuiTreeNodeFlags.None))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextWrapped("Each tank holds one fluid at a time. Any takes any fluid; a tank set to one fluid only stores that fluid, so other fluids cannot fill it.");
        ImGui.PopStyleColor();
        if (ImGui.BeginTable("##fluid-tank-selector", 4, Styles.TableFlags))
        {
            ImGui.TableSetupColumn("Tank");
            ImGui.TableSetupColumn("Volume");
            ImGui.TableSetupColumn("Holds");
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
                bool empty = tank.HeldGoodId == null;
                string held = empty ? "Empty"
                    : tank.FillFraction > 1 + 1e-6 ? $"{tank.HeldGoodName} {tank.HeldM3:N0} m³ (over full)"
                    : $"{tank.HeldGoodName} {tank.HeldM3:N0} m³ ({tank.FillFraction * 100:0}%)";
                ImGui.ProgressBar((float)Math.Clamp(tank.FillFraction, 0, 1), new Vector2(220f, 0), held);
                if (ImGui.IsItemHovered())
                {
                    double spare = tank.VolumeM3 - tank.HeldM3;
                    PlainText.Tooltip(empty
                        ? (tank.GoodId == null ? "Empty: any fluid can fill it." : $"Empty: only {tank.GoodName} can fill it.")
                        : spare > 1e-6
                            ? $"Holds {tank.HeldM3:N0} m³ of {tank.HeldGoodName}. Its spare {spare:N0} m³ can only take more {tank.HeldGoodName} until it is emptied."
                            : spare < -1e-6
                                ? $"Holds {tank.HeldM3:N0} m³ of {tank.HeldGoodName}, more than the tanks it may use hold (a tank was set to another fluid or lost): no more is stored until it falls."
                                : $"Full of {tank.HeldGoodName}.");
                }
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
