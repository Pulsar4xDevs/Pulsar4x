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

    // Cargo drop pods 1219: the "Pack in drop pods" box, for goods loaded from a colony onto a ship.
    private bool _packInDropPods;

    // Move goods cargo picker 1220: each side's search, category and in-stock filter over its store lists.
    private readonly CargoPickFilter _leftFilter = new();
    private readonly CargoPickFilter _rightFilter = new();

    /// <summary>The drop pods' colour: a warm orange, the colour of their reentry trail.</summary>
    internal static readonly Vector4 DropPodColour = new(1.0f, 0.62f, 0.25f, 1f);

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
        // A new target: the last answer was about something else.
        _lastRejection = null;
        _lastAccepted = null;
    }

    public void SetRight(int entityId)
    {
        _rightId = entityId;
        _rightSelected.Clear();
        // A new target: the last answer was about something else.
        _lastRejection = null;
        _lastAccepted = null;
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

                    // Cargo drop pods 1219: loading from a colony onto a ship, the goods can be packed in drop pods.
                    DisplayPackInDropPods(left, right, _leftSelected);
                    DisplayPackInDropPods(right, left, _rightSelected);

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
                            SubmitTransfer(left.Id, right.Id, _leftSelected, DropNote(left, right, _leftSelected) ?? PackNote(left, right, _leftSelected),
                                Packs(left, right));
                            SubmitTransfer(right.Id, left.Id, _rightSelected, DropNote(right, left, _rightSelected) ?? PackNote(right, left, _rightSelected),
                                Packs(right, left));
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

    private void SubmitTransfer(int fromId, int toId, Dictionary<int, long> selected, string? acceptedNote = null, bool pack = false)
    {
        var items = selected
            .Where(kvp => kvp.Value > 0)
            .Select(kvp => new CargoTransferItem(kvp.Key, kvp.Value))
            .ToList();

        if(items.Count == 0 || _uiState.GameClient is not { } client)
            return;
        _lastRejection = null;
        client.SubmitCommandAsync(new TransferCargoCommand(fromId, toId, items) { PackInDropPods = pack }).ContinueWith(task =>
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
        var (from, to) = (system?.GetEntity(fromId), system?.GetEntity(toId));
        SubmitTransfer(fromId, toId, selected, DropNote(from, to, selected) ?? PackNote(from, to, selected), Packs(from, to));
    }

    /// <summary>Dev autotest: ticks or clears the "Pack in drop pods" box.</summary>
    internal void AutotestPack(bool pack) => _packInDropPods = pack;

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
            lines.Add(item.PeoplePerPod > 0 ? $"{n} colonists ({item.Name})" : $"{Stringify.Quantity(n)} {item.Name}");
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
                + $"(one way down, {pods} drop {(pods == 1 ? "pod" : "pods")}). No Spaceport needed; "
                + "they cannot be lifted off again without a Spaceport.");
            if (SelectedPeople(from, selected))
                ImGui.TextWrapped($"Colonists land as far as {colony} has room for them (its infrastructure's support); the rest stay aboard.");
            if (SelectedPacked(from, selected))
                ImGui.TextWrapped($"Packed cargo unpacks into {colony}'s stores where it lands (over capacity if need be); the pod shells are left on the ground.");
        }
        else
        {
            var carried = ItemsById(from!).Values.Where(i => i.DropPods > 0 && i.Units > 0).GroupBy(i => i.Name)
                .Select(g => $"{Stringify.Quantity(g.Sum(i => i.Units))} {g.Key}").ToList();
            if (carried.Count > 0)
                ImGui.TextWrapped($"Drop pods: {GetName(from)} can drop prefab facilities, colonists and packed cargo onto {colony} from this orbit, "
                    + $"one way down ({string.Join(", ", carried)}). Add them with +.");
        }
        ImGui.PopStyleColor();
        // Cargo drop pods 1219: unpacked cargo cannot get down there: say what to do instead.
        if (others && UnpackedBlocked(from, to))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
            ImGui.TextWrapped($"Unpacked cargo cannot land on {colony}: there is no Spaceport there and no shuttles reach. "
                + "Drop a Prefab Spaceport first, or load cargo packed in drop pods (tick \"Pack in drop pods\" when loading).");
            ImGui.PopStyleColor();
        }
    }

    /// <summary>Cargo drop pods 1219: true when unpacked cargo cannot go from <paramref name="from"/> (in orbit) down onto <paramref name="to"/>.</summary>
    static bool UnpackedBlocked(EntitySnapshot? from, EntitySnapshot? to)
        => from != null && to != null && from.GetView<CargoStorageView>() is { } store && store.UnpackedCargoBlockedColonyIds.Contains(to.Id);

    /// <summary>True when cargo packed in drop pods is among <paramref name="selected"/>.</summary>
    static bool SelectedPacked(EntitySnapshot? from, Dictionary<int, long> selected)
    {
        if (from == null)
            return false;
        var items = ItemsById(from);
        return selected.Any(s => s.Value > 0 && items.TryGetValue(s.Key, out var item) && item.IsPacked);
    }

    /// <summary>
    /// Cargo drop pods 1219: true when <paramref name="from"/> is a colony loading onto <paramref name="to"/>, not a colony (a ship): its
    /// goods can be packed in drop pods on the way aboard.
    /// </summary>
    static bool LoadsOntoShip(EntitySnapshot? from, EntitySnapshot? to)
        => from != null && to != null && from.HasView<ColonyView>() && !to.HasView<ColonyView>();

    /// <summary>True when the goods going from <paramref name="from"/> to <paramref name="to"/> are packed in drop pods (the box is ticked and it is a load).</summary>
    bool Packs(EntitySnapshot? from, EntitySnapshot? to) => _packInDropPods && LoadsOntoShip(from, to);

    /// <summary>
    /// The selected goods that pack (the box ticked): "1,000 Iron" each, the goods' mass, the pods and the shell mass in all, as
    /// <see cref="DropPodPacking"/> packs them (whole packs, rounded up within what is there).
    /// </summary>
    (List<string> Lines, double GoodsKg, long Pods, long ShellKg, bool Others) SelectedPacking(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        var lines = new List<string>();
        double goodsKg = 0;
        long pods = 0, shellKg = 0;
        bool others = false;
        if (!Packs(from, to))
            return (lines, 0, 0, 0, false);
        var items = ItemsById(from!);
        foreach (var (id, asked) in selected)
        {
            if (asked <= 0 || !items.TryGetValue(id, out var item))
                continue;
            if (!item.CanPack)
            {
                others = true;
                continue;
            }
            var (_, units) = DropPodPacking.Packed(asked, item.Units, item.MassPerUnitKg);
            if (units <= 0)
                continue;
            lines.Add($"{Stringify.Quantity(units)} {item.Name}");
            goodsKg += units * item.MassPerUnitKg;
            pods += DropPodPacking.Pods(units, item.MassPerUnitKg);
            shellKg += DropPodPacking.ShellKg(units, item.MassPerUnitKg);
        }
        return (lines, goodsKg, pods, shellKg, others);
    }

    /// <summary>What the green line says once the engine takes a load packed in drop pods; null when nothing packs.</summary>
    string? PackNote(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        var (lines, _, pods, _, _) = SelectedPacking(from, to, selected);
        if (lines.Count == 0)
            return null;
        return $"Packing in drop pods: {string.Join(", ", lines)} going aboard {GetName(to)} ({pods} drop {(pods == 1 ? "pod" : "pods")}).";
    }

    /// <summary>
    /// Cargo drop pods 1219: the "Pack in drop pods" box under the trade lists when <paramref name="from"/> (a colony) loads onto
    /// <paramref name="to"/> (a ship), and, ticked, the pods and the overhead of what is selected.
    /// </summary>
    void DisplayPackInDropPods(EntitySnapshot? from, EntitySnapshot? to, Dictionary<int, long> selected)
    {
        if (!LoadsOntoShip(from, to))
            return;
        ImGui.Checkbox("Pack in drop pods", ref _packInDropPods);
        TutorialHighlight.Item("transfer-pack");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pack the goods loaded from " + GetName(from) + " into expendable drop pods.\n"
                + $"Packed cargo can be dropped from low orbit one way down onto a colony with no Spaceport (parachutes in air,\n"
                + "retro-rockets on low-gravity airless worlds), where it unpacks into the colony's stores.\n"
                + $"Each {DropPodPacking.KgPerPod:0} kg drop pod adds about {DropPodPacking.ShellShare * 100:0} per cent mass for its shell; in the hold\n"
                + $"the goods take {DropPodPacking.PackingVoidShare * 100:0} per cent more room for padding, plus the shells' own.");
        if (!_packInDropPods)
            return;
        var (lines, goodsKg, pods, shellKg, others) = SelectedPacking(from, to, selected);
        ImGui.PushStyleColor(ImGuiCol.Text, DropPodColour);
        if (lines.Count > 0)
            ImGui.TextWrapped($"Packed in drop pods: {string.Join(", ", lines)}: {pods} drop {(pods == 1 ? "pod" : "pods")}, "
                + $"{Stringify.Mass(goodsKg)} of goods + {Stringify.Mass(shellKg)} of pod shells ({DropPodPacking.ShellShare * 100:0} per cent more mass, and more hold space for padding and shells). "
                + "One way down onto a colony with no Spaceport; it unpacks where it lands.");
        else
            ImGui.TextWrapped($"Goods loaded from {GetName(from)} go aboard packed in drop pods ({DropPodPacking.KgPerPod:0} kg of goods to a pod, "
                + $"+{DropPodPacking.ShellShare * 100:0} per cent for the shells). Add goods with +.");
        if (others)
            ImGui.TextWrapped("Colonists and prefab facilities are drop pods already: they go aboard as they are.");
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
        else if (item.IsPacked)
            ImGui.SetTooltip($"Drop pod: cargo packed in expendable drop pods, {DropPodPacking.KgPerPod:0} kg of goods to a pod ({item.PodsFor(item.Units)} "
                + $"{(item.PodsFor(item.Units) == 1 ? "pod" : "pods")} for all {Stringify.Quantity(item.Units)}).\n"
                + "Dropped from low orbit one way down onto a colony with no Spaceport: aerobraking and parachutes where there is air,\n"
                + "retro-rockets on low-gravity airless worlds such as Luna or Ceres. It unpacks into the colony's stores where it lands;\n"
                + "the pod shells are left on the ground. Unloaded at any colony it unpacks the same way.");
        else
            ImGui.SetTooltip($"Drop pod: one {item.Name} comes down as {item.DropPods} drop {(item.DropPods == 1 ? "pod" : "pods")}.\n"
                + "Dropped from low orbit one way down onto a colony with no Spaceport: aerobraking and parachutes where there is air,\n"
                + "retro-rockets on low-gravity airless worlds such as Luna or Ceres. It cannot be lifted off again without a Spaceport.");
    }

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

        DisplayStorageList(entity, isLeft ? _leftSelected : _rightSelected, isLeft ? _leftFilter : _rightFilter);
    }

    /// <summary>Move goods cargo picker 1220: the search box, category combo and "In stock only" box over a store list.</summary>
    private static void DisplayFilterBar(CargoPickFilter filter, CargoStorageView storage)
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##transfer-search", "Search cargo...", ref filter.Search, 64);
        var categories = MoveGoodsCargoUi.Categories(MoveGoodsCargoUi.Rows(storage));
        string shown = string.IsNullOrEmpty(filter.Category) ? MoveGoodsCargoUi.AllCategories : filter.Category;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.5f);
        if(ImGui.BeginCombo("##transfer-category", shown))
        {
            foreach(var category in categories)
            {
                if(ImGui.Selectable(category, string.Equals(category, shown, System.StringComparison.OrdinalIgnoreCase)))
                    filter.Category = category == MoveGoodsCargoUi.AllCategories ? "" : category;
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.Checkbox("In stock only", ref filter.InStockOnly);
        ImGui.Separator();
    }

    private void DisplayStorageList(EntitySnapshot entity, Dictionary<int, long> selected, CargoPickFilter filter)
    {
        if(entity.GetView<CargoStorageView>() is not { } storage)
            return;

        DisplayFilterBar(filter, storage);
        bool any = false;
        foreach(var store in storage.Stores)
        {
            // Move goods cargo picker 1220: only the lines the filter keeps; a store with none left is not shown.
            // Lines already picked stay in the "Items to Transfer" list whatever the filter.
            var items = store.Items
                .Where(item => MoveGoodsCargoUi.Matches(MoveGoodsCargoUi.RowOf(item, store.TypeId, store.TypeName), filter))
                .ToList();
            if(items.Count == 0)
                continue;
            any = true;
            string header = store.TypeName + " Storage";
            if(ImGui.CollapsingHeader(header + "###" + store.TypeId, ImGuiTreeNodeFlags.DefaultOpen))
            {
                var contentSize = ImGui.GetContentRegionAvail();

                foreach(var item in items)
                {
                    if(ImGui.SmallButton("+###add" + item.Id))
                    {
                        if(!selected.ContainsKey(item.Id))
                            selected.Add(item.Id, 0);
                        // A new selection: the last answer was about something else.
                        _lastRejection = null;
                        _lastAccepted = null;
                    }
                    ImGui.SameLine();
                    string amount = item.Units.ToString();
                    var amountSize = ImGui.CalcTextSize(amount);
                    // Shorten a long name so it and its drop pod tag stop short of the amount.
                    var spacing = ImGui.GetStyle().ItemSpacing.X;
                    var room = contentSize.X - amountSize.X - spacing - ImGui.GetCursorPosX();
                    if (item.DropPods > 0)
                        room -= ImGui.CalcTextSize("[Drop pod]").X + spacing;
                    var shown = item.Name;
                    if (room > 0 && ImGui.CalcTextSize(shown).X > room)
                    {
                        while (shown.Length > 1 && ImGui.CalcTextSize(shown + "...").X > room)
                            shown = shown[..^1];
                        shown += "...";
                    }
                    ImGui.Text(shown);
                    if(ImGui.IsItemHovered() && item.Description.Length > 0)
                        DisplayHelpers.DescriptiveTooltip(item.Name, item.ItemKind, item.Description);
                    DropPodTag(item);
                    ImGui.SameLine();

                    ImGui.SetCursorPosX(contentSize.X - amountSize.X);
                    ImGui.Text(amount);

                }
            }
        }
        if(!any)
            ImGui.TextDisabled(storage.Stores.Count == 0 ? "No cargo." : "Nothing matches the filter.");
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
            if(ImGui.SmallButton("-###remove" + item.Id))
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
            ImGui.InputInt("###input" + item.Id, ref amount);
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
