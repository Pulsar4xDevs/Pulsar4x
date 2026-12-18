using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

public class CreateTransferWindow : UniquePulsarGuiWindow<CreateTransferWindow>
{
    private int? _leftId;
    private int? _rightId;
    private string? _systemId;

    // Units selected to move, keyed by cargo-item id; clamped against the live snapshot each frame.
    private readonly Dictionary<int, long> _leftSelected = new();
    private readonly Dictionary<int, long> _rightSelected = new();

    // The engine's answer to the last Create: why a transfer was refused (a Spaceport needed to lift cargo off Earth), or null.
    private string? _lastRejection;

    // Prefab drop pods 1219: the engine took the last Create and it dropped drop pods; said in green until the next Create.
    private string? _lastAccepted;

    /// <summary>The drop pods' colour: a warm orange, the colour of their reentry trail.</summary>
    static readonly Vector4 DropPodColour = new(1.0f, 0.62f, 0.25f, 1f);

    internal static CreateTransferWindow GetInstance()
    {
        if(_uiState.TryGetUniqueWindow<CreateTransferWindow>(out var window))
        {
            return window;
        }

        return _uiState.AddUniqueWindow(new CreateTransferWindow());
    }

    public void SetLeft(int entityId, string systemId)
    {
        _leftId = entityId;
        _systemId = systemId;
        _leftSelected.Clear();
    }

    public void SetRight(int entityId)
    {
        _rightId = entityId;
        _rightSelected.Clear();
    }

    internal override void Display()
    {
        if(!IsActive) return;

        // Its panels fill whatever room it has, so with no size of its own it opened as a thin strip.
        ImGui.SetNextWindowSize(new Vector2(1000, 520), ImGuiCond.FirstUseEver);
        using (var w = Window.Scope("Create Transfer Order", ref IsActive))
        {
            if (w.Visible)
            {
                var system = _systemId != null ? _uiState.GameClient?.Galaxy.GetSystem(_systemId) : null;
                var left = _leftId is int leftId ? system?.GetEntity(leftId) : null;
                var right = _rightId is int rightId ? system?.GetEntity(rightId) : null;

                Vector2 windowContentSize = ImGui.GetContentRegionAvail();
                var firstChildSize = new Vector2(Styles.LeftColumnWidthLg, windowContentSize.Y);
                var secondChildSize = new Vector2(windowContentSize.X - (Styles.LeftColumnWidthLg * 2) - (windowContentSize.X * 0.01f), windowContentSize.Y);
                var thirdChildSize = new Vector2(Styles.LeftColumnWidthLg - (windowContentSize.X * 0.01f), windowContentSize.Y);
                if(ImGui.BeginChild(GetTitle(left) + "###left", firstChildSize, ImGuiChildFlags.Borders))
                {
                    DisplayTransferTarget(system, left, right, isLeft: true);
                }
                ImGui.EndChild();
                ImGui.SameLine();

                if(ImGui.BeginChild("Transfer Details", secondChildSize, ImGuiChildFlags.Borders))
                {

                    ImGui.Columns(2, "##create-transfer", true);

                    ImGui.Text("Items to Transfer");
                    ImGui.NextColumn();
                    ImGui.Text("Items to Transfer");
                    ImGui.Separator();
                    ImGui.NextColumn();

                    if(left != null)
                        DisplayTradeList(_leftSelected, left);

                    ImGui.NextColumn();

                    if(right != null)
                        DisplayTradeList(_rightSelected, right);

                    ImGui.Columns(1);

                    // Spaceport rework 1219: drop shuttles are one way down; say so where the transfer is set up.
                    if (DropShuttles(left) || DropShuttles(right))
                        ImGui.TextWrapped("Drop shuttles (aerobraking) carry cargo one way down onto a colony on a world with an atmosphere. "
                            + "Nothing goes back up to orbit from Earth or the like until that colony has a Spaceport.");

                    // Prefab drop pods 1219: prefab facilities drop one way down onto a colony with no Spaceport.
                    DisplayDropPodNotes(left, right, _leftSelected);
                    DisplayDropPodNotes(right, left, _rightSelected);

                    if (_lastAccepted != null && _lastRejection == null)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
                        ImGui.TextWrapped(_lastAccepted);
                        ImGui.PopStyleColor();
                    }

                    if (_lastRejection != null)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                        ImGui.TextWrapped(_lastRejection);
                        ImGui.PopStyleColor();
                    }

                    if(_leftSelected.Count > 0 || _rightSelected.Count > 0)
                    {
                        ImGui.Separator();
                        if(ImGui.Button("Create") && left != null && right != null)
                        {
                            _lastAccepted = null;
                            SubmitTransfer(left.Id, right.Id, _leftSelected, DropNote(left, right, _leftSelected));
                            SubmitTransfer(right.Id, left.Id, _rightSelected, DropNote(right, left, _rightSelected));
                            _leftSelected.Clear();
                            _rightSelected.Clear();
                        }
                    }
                }
                ImGui.EndChild();
                ImGui.SameLine();

                if(ImGui.BeginChild(GetTitle(right) + "###right", thirdChildSize, ImGuiChildFlags.Borders))
                {
                    DisplayTransferTarget(system, right, left, isLeft: false);
                }
                ImGui.EndChild();

        
            }
        }
    }

    private void SubmitTransfer(int fromId, int toId, Dictionary<int, long> selected, string? acceptedNote = null)
    {
        var items = selected
            .Where(kvp => kvp.Value > 0)
            .Select(kvp => new CargoTransferItem(kvp.Key, kvp.Value))
            .ToList();

        if(items.Count == 0 || _uiState.GameClient is not { } client)
            return;
        _lastRejection = null;
        client.SubmitCommandAsync(new TransferCargoCommand(fromId, toId, items)).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && !task.Result.Accepted)
                _lastRejection = task.Result.RejectionReason ?? "The transfer was refused.";
            else if (task.IsCompletedSuccessfully && acceptedNote != null)
                _lastAccepted = acceptedNote;
        });
    }

    /// <summary>Dev autotest: submits <paramref name="units"/> of item <paramref name="itemId"/> from one entity to the other, as Create does.</summary>
    internal void AutotestSubmit(int fromId, int toId, int itemId, long units)
    {
        _lastAccepted = null;
        var selected = new Dictionary<int, long> { [itemId] = units };
        var system = _systemId != null ? _uiState.GameClient?.Galaxy.GetSystem(_systemId) : null;
        SubmitTransfer(fromId, toId, selected, DropNote(system?.GetEntity(fromId), system?.GetEntity(toId), selected));
    }

    /// <summary>Dev autotest: selects <paramref name="units"/> of item <paramref name="itemId"/> on the left (or right) side, as the + button and the count do.</summary>
    internal void AutotestSelect(bool left, int itemId, long units)
    {
        (left ? _leftSelected : _rightSelected)[itemId] = units;
        _lastRejection = null;
        _lastAccepted = null;
    }

    /// <summary>
    /// Prefab drop pods 1219: true when <paramref name="from"/> (a ship in orbit) can drop drop pods onto <paramref name="to"/> (a colony on
    /// the body below) from where it is now.
    /// </summary>
    static bool CanDrop(EntitySnapshot? from, EntitySnapshot? to)
        => from != null && to != null && from.GetView<CargoStorageView>() is { } store && store.DropPodColonyIds.Contains(to.Id);

    /// <summary>
    /// The drop pods among <paramref name="selected"/> going from <paramref name="from"/> to <paramref name="to"/>, as "1 Prefab Spaceport
    /// (2 drop pods)", and the pods in all; empty when none would drop.
    /// </summary>
    static (List<string> Lines, long Units, long Pods, bool Others) SelectedPods(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        var lines = new List<string>();
        long units = 0, pods = 0;
        bool others = false;
        if (from == null || to == null || !CanDrop(from, to))
            return (lines, 0, 0, false);
        var items = ItemsById(from);
        foreach (var group in selected.Where(s => s.Value > 0 && items.ContainsKey(s.Key)).GroupBy(s => items[s.Key].Name))
        {
            var item = items[group.First().Key];
            long n = group.Sum(s => s.Value);
            if (item.DropPods <= 0)
            {
                others = true;
                continue;
            }
            units += n;
            pods += item.PodsFor(n);
            lines.Add(item.PeoplePerPod > 0 ? $"{n} colonists ({item.Name})" : $"{n} {item.Name}");
        }
        return (lines, units, pods, others);
    }

    /// <summary>What the green line says once the engine takes a transfer of drop pods; null when none drop.</summary>
    static string? DropNote(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        var (lines, _, pods, _) = SelectedPods(from, to, selected);
        if (lines.Count == 0)
            return null;
        return $"Drop pods away: {string.Join(", ", lines)} dropping onto {GetName(to)} ({pods} drop {(pods == 1 ? "pod" : "pods")}, one way down).";
    }

    /// <summary>
    /// Prefab drop pods 1219: under the trade lists, what <paramref name="from"/> can drop onto <paramref name="to"/>: the selected drop pods
    /// and their pod count, else the drop pods it carries; and that nothing comes back up without a Spaceport.
    /// </summary>
    void DisplayDropPodNotes(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        if (!CanDrop(from, to))
            return;
        string colony = GetName(to) ?? "the colony";
        var (lines, _, pods, others) = SelectedPods(from, to, selected);
        ImGui.PushStyleColor(ImGuiCol.Text, DropPodColour);
        if (lines.Count > 0)
        {
            ImGui.TextWrapped($"Drop pods: {string.Join(", ", lines)} can be dropped onto {colony} "
                + $"(one way down, {pods} drop {(pods == 1 ? "pod" : "pods")}). No Spaceport or drop shuttles needed; "
                + "they cannot be lifted off again without a Spaceport.");
            if (SelectedPeople(from, selected))
                ImGui.TextWrapped($"Colonists land as far as {colony} has room for them (its infrastructure's support); the rest stay aboard.");
            if (others)
                ImGui.TextWrapped("Only the drop pods drop: other cargo needs a way down to " + colony + " of its own (a Spaceport there, or shuttles that reach).");
        }
        else
        {
            var carried = ItemsById(from!).Values.Where(i => i.DropPods > 0 && i.Units > 0).GroupBy(i => i.Name)
                .Select(g => $"{g.Sum(i => i.Units)} {g.Key}").ToList();
            if (carried.Count > 0)
                ImGui.TextWrapped($"Drop pods: {GetName(from)} can drop prefab facilities and colonists onto {colony} from this orbit, one way down "
                    + $"({string.Join(", ", carried)}). Add them with +.");
        }
        ImGui.PopStyleColor();
    }

    /// <summary>True when colonists are among <paramref name="selected"/>.</summary>
    static bool SelectedPeople(EntitySnapshot? from, Dictionary<int, long> selected)
    {
        if (from == null)
            return false;
        var items = ItemsById(from);
        return selected.Any(s => s.Value > 0 && items.TryGetValue(s.Key, out var item) && item.PeoplePerPod > 0);
    }

    /// <summary>A small orange "Drop pod" tag after an item's name, with its pod count on hover.</summary>
    static void DropPodTag(CargoItemView item)
    {
        if (item.DropPods <= 0)
            return;
        ImGui.SameLine();
        ImGui.TextColored(DropPodColour, "[Drop pod]");
        if (ImGui.IsItemHovered())
            DropPodTooltip(item);
    }

    static void DropPodTooltip(CargoItemView item)
    {
        if (item.PeoplePerPod > 0)
            ImGui.SetTooltip($"Drop pod: colonists come down {item.PeoplePerPod:0.#} to a drop pod, one way down onto a colony with no Spaceport:\n"
                + "aerobraking and parachutes where there is air, retro-rockets on low-gravity airless worlds such as Luna or Ceres.\n"
                + "They land as far as the colony has room for them, and cannot come back up without a Spaceport or shuttles that reach.");
        else
            ImGui.SetTooltip($"Drop pod: one {item.Name} comes down as {item.DropPods} drop {(item.DropPods == 1 ? "pod" : "pods")}.\n"
                + "Dropped from low orbit one way down onto a colony with no Spaceport: aerobraking and parachutes where there is air,\n"
                + "retro-rockets on low-gravity airless worlds such as Luna or Ceres. It cannot be lifted off again without a Spaceport.");
    }

    static bool DropShuttles(EntitySnapshot? entity)
        => entity?.GetView<CargoStorageView>() is { DropShuttleRateKgPerSec: > 0 };

    private void DisplayTransferTarget(IClientSystem? system, EntitySnapshot? entity, EntitySnapshot? other, bool isLeft)
    {
        // At least one target needs to be set to allow selection of the other.
        // If we don't have other, lock the current selector.
        bool readOnlySelector = other is null;

        ImGui.SetNextItemWidth(-1.0f);
        if (readOnlySelector)
            ImGui.BeginDisabled();

        if (ImGui.BeginCombo("###selector", GetName(entity) ?? "Select transfer partner"))
        {
            // Find storages in range and populate list.
            if(other is not null && system is not null)
            {
                foreach (var potentialTarget in system.Entities)
                {
                    if (potentialTarget.Id == other.Id) continue;
                    if (!potentialTarget.HasView<CargoStorageView>()) continue;

                    // TODO: check the distance from other to potentialTarget
                    // make sure it is within the transfer range
                    if (ImGui.Selectable(GetName(potentialTarget), entity is not null && potentialTarget.Id == entity.Id))
                    {
                        if (isLeft)
                            SetLeft(potentialTarget.Id, system.SystemId);
                        else
                            SetRight(potentialTarget.Id);
                    }
                }
            }

            ImGui.EndCombo();
        }

        if (readOnlySelector)
            ImGui.EndDisabled();

        ImGui.Separator();

        if (entity is null)
            return;

        DisplayStorageList(entity, isLeft ? _leftSelected : _rightSelected);
    }

    private void DisplayStorageList(EntitySnapshot entity, Dictionary<int, long> selected)
    {
        if(entity.GetView<CargoStorageView>() is not { } storage)
            return;

        foreach(var store in storage.Stores)
        {
            string header = store.TypeName + " Storage";
            if(ImGui.CollapsingHeader(header + "###" + store.TypeId, ImGuiTreeNodeFlags.DefaultOpen))
            {
                var contentSize = ImGui.GetContentRegionAvail();

                foreach(var item in store.Items)
                {
                    if(ImGui.SmallButton("+###add" + item.Name))
                    {
                        if(!selected.ContainsKey(item.Id))
                            selected.Add(item.Id, 0);
                        // A new selection: the last answer was about something else.
                        _lastRejection = null;
                        _lastAccepted = null;
                    }
                    ImGui.SameLine();
                    ImGui.Text(item.Name);
                    if(ImGui.IsItemHovered() && item.Description.Length > 0)
                        DisplayHelpers.DescriptiveTooltip(item.Name, item.ItemKind, item.Description);
                    DropPodTag(item);
                    ImGui.SameLine();

                    string amount = Stringify.Quantity(item.Units);
                    var amountSize = ImGui.CalcTextSize(amount);

                    ImGui.SetCursorPosX(contentSize.X - amountSize.X);
                    ImGui.Text(item.Units.ToString());

                }
            }
        }
    }

    private void DisplayTradeList(Dictionary<int, long> selected, EntitySnapshot entity)
    {
        var itemsById = ItemsById(entity);

        var contentSize = ImGui.GetContentRegionAvail();
        var currentX = ImGui.GetCursorPosX();
        var toRemove = new List<int>();
        foreach(var (itemId, units) in selected)
        {
            // The item may have left storage since it was selected (transferred away, consumed).
            if(!itemsById.TryGetValue(itemId, out var item))
            {
                toRemove.Add(itemId);
                continue;
            }

            var amount = (int)units;
            if(ImGui.SmallButton("-###remove" + item.Name))
            {
                toRemove.Add(itemId);
            }
            ImGui.SameLine();
            // Shorten a long name so it stops short of the count box.
            var room = currentX + contentSize.X - 96 - ImGui.GetCursorPosX() - ImGui.GetStyle().ItemSpacing.X;
            var shown = item.Name;
            if (room > 0 && ImGui.CalcTextSize(shown).X > room)
            {
                while (shown.Length > 1 && ImGui.CalcTextSize(shown + "...").X > room)
                    shown = shown[..^1];
                shown += "...";
            }
            // A drop pod's name in the drop pods' orange (the count box leaves no room for the tag here).
            if (item.DropPods > 0)
            {
                ImGui.TextColored(DropPodColour, shown);
                if (ImGui.IsItemHovered())
                    DropPodTooltip(item);
            }
            else
                ImGui.Text(shown);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(96);
            ImGui.SetCursorPosX(currentX + contentSize.X - 96);
            ImGui.InputInt("###input" + item.Name, ref amount);
            if(ImGui.IsItemHovered() && item.Description.Length > 0)
                DisplayHelpers.DescriptiveTooltip(item.Name, item.ItemKind, item.Description);

            if(amount > item.Units)
                amount = (int)item.Units;
            if(amount < 0)
                amount = 0;

            selected[itemId] = amount;
        }

        foreach(var itemId in toRemove)
        {
            selected.Remove(itemId);
        }
    }

    private static Dictionary<int, CargoItemView> ItemsById(EntitySnapshot entity)
    {
        var items = new Dictionary<int, CargoItemView>();
        if(entity.GetView<CargoStorageView>() is { } storage)
            foreach(var store in storage.Stores)
                foreach(var item in store.Items)
                    items[item.Id] = item;
        return items;
    }

    private static string? GetName(EntitySnapshot? entity) => entity?.GetView<NameView>()?.Name;

    private string GetTitle(EntitySnapshot? entity) => GetName(entity) ?? "Select Entity";
}
