using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// Per-tank fluid selector: under a fluid store, a folded "Fluid tanks" list with one dropdown per built fluid tank,
/// Any (any fluid) or one fluid. A tank set to one fluid only ever holds that fluid.
/// </summary>
public static class FluidTankSelectorUi
{
    static readonly CommandRefusalNotice Notice = new();

    static string Volume(double m3) => Stringify.VolumeLtr(m3, "0.#");

    static string FluidAmounts(FluidRoomView fluid) => $"{Volume(fluid.HeldM3)} / {Volume(fluid.UsableM3)}";

    public static void Draw(CargoTypeStoreView store, int holderId, GlobalUIState uiState, bool readOnly)
    {
        if (store.FluidTanks.Count == 0)
            return;
        Notice.Draw(holderId);

        // One fill bar per stored fluid: what it holds out of what it can use. The bars wrap onto more rows when the panel is
        // narrow. A fluid near the storage warning's level has a warning-coloured bar; labels sit above the bars in the normal text colour.
        if (store.FluidRooms.Count > 0)
        {
            float avail = Math.Max(1f, ImGui.GetContentRegionAvail().X);
            float least = 240f;
            foreach (var fluid in store.FluidRooms)
                least = Math.Max(least, ImGui.CalcTextSize(fluid.Name).X + ImGui.CalcTextSize(FluidAmounts(fluid)).X + 16f);
            int perRow = Math.Max(1, Math.Min(store.FluidRooms.Count, (int)((avail + 10f) / (least + 10f))));
            float width = (avail - (perRow - 1) * 10f) / perRow;
            for (int i = 0; i < store.FluidRooms.Count; i++)
            {
                var fluid = store.FluidRooms[i];
                if (i % perRow != 0)
                    ImGui.SameLine(0, 10);
                float fraction = fluid.UsableM3 > 0 ? (float)Math.Clamp(fluid.HeldM3 / fluid.UsableM3, 0, 1) : fluid.HeldM3 > 0 ? 1f : 0f;
                ImGui.BeginGroup();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 3f));
                Vector2 at = ImGui.GetCursorScreenPos();
                string amounts = FluidAmounts(fluid);
                ImGui.TextUnformatted(fluid.Name);
                ImGui.SetCursorScreenPos(new Vector2(at.X + Math.Max(ImGui.CalcTextSize(fluid.Name).X + 8f, width - ImGui.CalcTextSize(amounts).X), at.Y));
                ImGui.TextUnformatted(amounts);
                Kit.Bar(fraction, fluid.NearLimit ? Kit.Warning : Kit.Accent, width, 10f);
                ImGui.PopStyleVar();
                ImGui.EndGroup();
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip($"{fluid.Name} holds {Volume(fluid.HeldM3)} and can hold {Volume(fluid.UsableM3)} in these tanks: the tanks it holds, those set to it, and the Any tanks no other fluid holds."
                        + (fluid.OthersText.Length > 0 ? " " + fluid.OthersText : "")
                        + (fluid.NearLimit ? " It is near its limit though the tanks as a whole may have room." : ""));
            }
        }

        bool open = ImGui.TreeNodeEx($"Fluid tanks ({store.FluidTanks.Count})###fluid-tanks-{holderId}", ImGuiTreeNodeFlags.None);
        // The fluid tanks lesson outlines this list; opening it, or finding it open, finishes the lesson.
        TutorialHighlight.Item("fluid-tanks", holderId);
        if (!open)
            return;
        TutorialHighlight.Opened("fluid-tanks:" + holderId);
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextWrapped("Each tank holds one fluid at a time. Any takes any fluid; a tank set to one fluid only stores that fluid, so other fluids cannot fill it.");
        ImGui.PopStyleColor();
        if (ImGui.BeginTable("##fluid-tank-selector", 4, Styles.TableFlags))
        {
            float volumeWidth = ImGui.CalcTextSize("Volume").X;
            foreach (var tank in store.FluidTanks)
                volumeWidth = Math.Max(volumeWidth, ImGui.CalcTextSize(Volume(tank.VolumeM3)).X);
            float storesWidth = ImGui.CalcTextSize("Waste Water").X + ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().FramePadding.X;
            ImGui.TableSetupColumn("Tank", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.WidthFixed, volumeWidth);
            ImGui.TableSetupColumn("Holds", ImGuiTableColumnFlags.WidthStretch, 1.8f);
            ImGui.TableSetupColumn("Stores", ImGuiTableColumnFlags.WidthFixed, storesWidth);
            ImGui.TableHeadersRow();
            foreach (var tank in store.FluidTanks)
            {
                ImGui.PushID(tank.InstanceId);
                ImGui.TableNextColumn();
                PlainText.Wrapped(tank.Working ? tank.Name : tank.Name + " (not working)");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Volume(tank.VolumeM3));
                ImGui.TableNextColumn();
                bool empty = tank.HeldGoodId == null;
                string held = empty ? "Empty"
                    : tank.FillFraction > 1 + 1e-6 ? $"{tank.HeldGoodName} {Volume(tank.HeldM3)} (over full)"
                    : $"{tank.HeldGoodName} {Volume(tank.HeldM3)} ({tank.FillFraction * 100:0}%)";
                ImGui.BeginGroup();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 2f));
                ImGui.TextUnformatted(held);
                Kit.Bar((float)Math.Clamp(tank.FillFraction, 0, 1), tank.FillFraction > 1 + 1e-6 ? Kit.Danger : Kit.Accent, -1, 8f);
                ImGui.PopStyleVar();
                ImGui.EndGroup();
                if (ImGui.IsItemHovered())
                {
                    double spare = tank.VolumeM3 - tank.HeldM3;
                    PlainText.Tooltip(empty
                        ? (tank.GoodId == null ? "Empty: any fluid can fill it." : $"Empty: only {tank.GoodName} can fill it.")
                        : spare > 1e-6
                            ? $"Holds {Volume(tank.HeldM3)} of {tank.HeldGoodName}. Its spare {Volume(spare)} can only take more {tank.HeldGoodName} until it is emptied."
                            : spare < -1e-6
                                ? $"Holds {Volume(tank.HeldM3)} of {tank.HeldGoodName}, more than the tanks it may use hold (a tank was set to another fluid or lost): no more is stored until it falls."
                                : $"Full of {tank.HeldGoodName}.");
                }
                ImGui.TableNextColumn();
                if (readOnly)
                {
                    ImGui.TextUnformatted(tank.GoodName);
                }
                else
                {
                    ImGui.SetNextItemWidth(-1);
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
