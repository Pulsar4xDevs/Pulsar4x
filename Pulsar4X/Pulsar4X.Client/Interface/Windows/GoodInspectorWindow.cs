using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The good inspector: how to get a good, one hop back, and what takes it, one hop on. A name is a link to its own page, and
    /// Back and Forward walk the pages seen. One floating window, opened from any good's name (<see cref="Link"/>). For a colony
    /// it also gives the stock, the lines that can make it, and a Queue button.
    /// </summary>
    public sealed class GoodInspectorWindow : UniquePulsarGuiWindow<GoodInspectorWindow>
    {
        const string Title = "Good inspector";

        readonly GoodHistory _history = new();
        /// <summary>The place it was opened from; null follows the selected colony.</summary>
        int? _placeId;
        bool _showLocked;
        int _quantity = 1;
        string? _refusal;
        /// <summary>The sources folded the other way from how they start (the best one open, the rest closed).</summary>
        readonly HashSet<string> _toggled = new();
        /// <summary>Long storage lists (General holds many goods) show their first few until asked for the rest.</summary>
        bool _allContainers, _allHolds;
        const int StoragePreview = 12;

        GoodInfoView? _page;
        string? _readId;
        int? _readPlace;
        DateTime _readDate;
        double _readAt;

        private GoodInspectorWindow() { }

        internal static GoodInspectorWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<GoodInspectorWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new GoodInspectorWindow());
        }

        internal void Open(string goodId, int? placeId = null)
        {
            _placeId = placeId;
            _history.Go(goodId);
            SetActive(true);
        }

        /// <summary>
        /// A good's name that opens its page. <paramref name="placeId"/> is the colony or ship the name is shown for; null
        /// follows the selected colony. Plain text when there is no id.
        /// </summary>
        internal static void Link(string goodId, string name, int? placeId = null, Vector4? colour = null, float px = Kit.BodyPx, float width = 0)
        {
            if (goodId.Length == 0)
            {
                Kit.Label(name, colour, px);
                return;
            }
            if (Kit.Link($"{name}##good-{goodId}", colour, px, width))
                GetInstance().Open(goodId, placeId);
            Kit.Tip("How to get it, and what uses it.");
        }

        internal override void Display()
        {
            if (!IsActive || _history.Current is not { } goodId || _uiState.GameClient is not { } client) return;
            Read(client, goodId, _placeId ?? Navigation.SelectedColony()?.ColonyId);

            ImGui.SetNextWindowSize(new Vector2(560, 640), ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 8));
                Header(goodId);
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                if (ImGui.BeginChild("##good-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
                {
                    if (_page is { } page)
                        Page(page);
                    else
                        Kit.Small("Not a good with a recipe or a source of its own.");
                }
                ImGui.EndChild();
                ImGui.PopStyleColor();
                ImGui.PopStyleVar();
                Kit.PopFont();
            }
        }

        /// <summary>Reads the page when it or the place changes, and once a second while the clock runs.</summary>
        private void Read(IGameClient client, string goodId, int? placeId)
        {
            var date = client.Galaxy.Time.GameDateTime;
            bool moved = goodId != _readId || placeId != _readPlace;
            if (!moved && (date == _readDate || ImGui.GetTime() - _readAt < 1))
                return;
            if (goodId != _readId)
            {
                _toggled.Clear();
                _allContainers = _allHolds = false;
                _quantity = 1;
                _refusal = null;
            }
            _page = client.GetGoodInfo(goodId, placeId);
            (_readId, _readPlace, _readDate, _readAt) = (goodId, placeId, date, ImGui.GetTime());
        }

        private void Header(string goodId)
        {
            if (Kit.IconButton("##good-back", Kit.Glyph.ChevronLeft, "Back", size: 28, enabled: _history.CanBack))
                _history.Back();
            ImGui.SameLine(0, 2);
            if (Kit.IconButton("##good-forward", Kit.Glyph.ChevronRight, "Forward", size: 28, enabled: _history.CanForward))
                _history.Forward();
            ImGui.SameLine(0, 10);
            Kit.Title(_page?.Name ?? goodId, Kit.TitlePx + 2);
            const string showLocked = "Show locked";
            Kit.RightAlign(Kit.Measure(showLocked, Kit.BodyPx).X + 44);
            Kit.Toggle("##good-locked", showLocked, ref _showLocked);
            Kit.Tip("Also list the recipes and facilities that still need research.");
            Kit.Rule(4);
        }

        private void Page(GoodInfoView page)
        {
            if (page.Locked)
                Kit.Pill(GoodInspectorUi.Needs(page.UnlockedBy), Kit.Warning);
            if (page.Description.Length > 0)
                Kit.Wrapped(page.Description, Kit.Muted, Kit.SmallPx);
            Kit.Small(page.PlaceId != null ? $"{page.Stock:N0} in stock at {page.PlaceName}"
                : "Select a colony to see its stock and what its lines can make.", page.PlaceId != null ? Kit.Text : Kit.Faint);

            Storage(page);

            var sources = GoodInspectorUi.Sources(page, _showLocked);
            Kit.Eyebrow("How to get it");
            if (sources.Count == 0)
                Kit.Small(page.Sources.Count > 0 ? "Every way to get it still needs research: turn on Show locked."
                    : "No recipe, mine or market we know of gives it.");
            for (int i = 0; i < sources.Count; i++)
                Source(page, sources[i], i);

            var uses = GoodInspectorUi.Uses(page, _showLocked);
            Kit.Eyebrow(uses.Count > 0 ? $"Used in · {uses.Count}" : "Used in");
            if (uses.Count == 0)
                Kit.Small("Nothing we can make takes it.");
            foreach (var use in uses)
                Use(use);

            if (GoodInspectorUi.Hidden(page, _showLocked) is > 0 and var hidden)
                Kit.Small($"{hidden:N0} more still need research.", Kit.Faint);
        }

        /// <summary>Where the good is kept, and, for a storage container, what it can keep.</summary>
        private void Storage(GoodInfoView page)
        {
            if (page.StoredIn is { } stored)
            {
                Kit.Eyebrow("Stored in");
                Kit.Label(stored.Name);
                if (stored.Containers.Count > 0)
                    Links("Containers", stored.Containers, ref _allContainers);
            }
            if (page.Container is { } container)
            {
                Kit.Eyebrow($"Holds · {container.Name}");
                if (container.Holds.Count == 0)
                    Kit.Small("Nothing we know of is kept in it.");
                else
                    Links(null, container.Holds, ref _allHolds);
            }
        }

        /// <summary>Links to goods, flowing onto new lines; a long list shows <see cref="StoragePreview"/> and a "Show all" link.</summary>
        private void Links(string? lead, IReadOnlyList<GoodLinkView> goods, ref bool all)
        {
            float avail = ImGui.GetContentRegionAvail().X, used = 0;
            void Flow(float w)
            {
                if (used > 0 && used + w < avail) ImGui.SameLine(0, 12);
                else used = 0;
                used += w + 12;
            }
            if (lead != null)
            {
                Kit.Small(lead + ":", Kit.Faint);
                used = Kit.Measure(lead + ":", Kit.SmallPx).X + 12;
            }
            var shown = all ? goods : goods.Take(StoragePreview).ToList();
            foreach (var good in shown)
            {
                Flow(Kit.Measure(good.Name, Kit.BodyPx).X);
                Link(good.GoodId, good.Name, _placeId, good.Locked ? Kit.Faint : Kit.Text);
                if (good.Locked)
                    Kit.Tip(GoodInspectorUi.Needs(good.UnlockedBy));
            }
            if (goods.Count > StoragePreview)
            {
                string more = all ? "Show fewer" : $"Show all {goods.Count:N0}";
                Flow(Kit.Measure(more, Kit.SmallPx).X);
                if (Kit.Link(more + "##good-storage-" + (lead ?? "holds"), Kit.Muted, Kit.SmallPx))
                    all = !all;
            }
        }

        private void Source(GoodInfoView page, GoodSourceView source, int index)
        {
            string key = source.Kind + ":" + source.Name;
            // The best way for the colony starts open; with no colony, the first in the list.
            bool open = (source.Best || (index == 0 && page.PlaceId == null)) != _toggled.Contains(key);
            var ink = source.Locked ? Kit.Faint : Kit.Text;
            if (Kit.BeginCard("source-" + key, source.Best ? Kit.Success : null, padding: 12))
            {
                if (Kit.IconButton("##fold", open ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, open ? "Fold" : "Show the recipe", size: 22)
                    && !_toggled.Remove(key))
                    _toggled.Add(key);
                ImGui.SameLine(0, 6);
                Kit.Label(source.Name, ink);
                if (source.Best)
                {
                    ImGui.SameLine(0, 10);
                    Kit.Pill($"best at {page.PlaceName}", Kit.Success);
                }
                Kit.Wrapped(GoodInspectorUi.Summary(source), source.Locked ? Kit.Warning : source.RunsHere ? Kit.Muted : Kit.Faint, Kit.SmallPx);
                if (open)
                    Details(page, source, ink);
            }
            Kit.EndCard();
        }

        private void Details(GoodInfoView page, GoodSourceView source, Vector4 ink)
        {
            if (source.Facilities.Length > 0)
                Kit.Wrapped("Done by: " + source.Facilities, Kit.Muted, Kit.SmallPx);
            if (source.Inputs.Count > 0)
            {
                Kit.Eyebrow(source.PerBatch > 0 ? $"Takes, for {source.PerBatch:N0}" : "Takes");
                foreach (var input in source.Inputs)
                    Good(page, input, source.Points > 0, ink);
            }
            if (source.AlsoGives.Count > 0)
            {
                Kit.Eyebrow(source.PerBatch > 0 ? "Also gives" : "Gives");
                foreach (var output in source.AlsoGives)
                    Good(page, output, true, ink);
            }
            if (source.Points > 0)
                Kit.Small($"{source.Points:N0} industry points a batch", Kit.Faint);

            if (source.LineId.Length == 0 || page.PlaceId is not { } placeId)
                return;
            Kit.Rule(4);
            Kit.Stepper("good-quantity", ref _quantity, max: ushort.MaxValue);
            Kit.Tip("Batches.");
            ImGui.SameLine(0, 10);
            string what = source.PerBatch > 0 ? $"{_quantity * source.PerBatch:N0}" : $"{_quantity:N0} batches";
            if (Kit.Button($"Queue {what}##good-queue", Kit.Tone.Primary, Kit.Glyph.Plus))
                JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(placeId, source.LineId, source.DesignId, _quantity, false, source.SiteOnly), ref _refusal);
            Kit.Tip($"Adds a job to {source.Where} at {page.PlaceName}, the line your industry head would pick.");
            JobQueueRefusal.DrawRefusal(ref _refusal);
        }

        /// <summary>A recipe line: the good, how much of it, and what the place holds.</summary>
        private void Good(GoodInfoView page, GoodLinkView good, bool amounts, Vector4 ink)
        {
            Link(good.GoodId, good.Name, _placeId, good.Locked ? Kit.Faint : ink);
            if (amounts)
            {
                ImGui.SameLine(0, 8);
                Kit.Small($"{good.Amount:N0}");
            }
            if (good.Locked)
            {
                ImGui.SameLine(0, 8);
                Kit.Small(GoodInspectorUi.Needs(good.UnlockedBy), Kit.Warning);
            }
            else if (page.PlaceId != null)
            {
                ImGui.SameLine(0, 8);
                Kit.Small($"{good.Held:N0} in stock", Kit.Faint);
            }
        }

        private void Use(GoodUseView use)
        {
            // An engine can both burn a good and be built from it: two rows with one name.
            ImGui.PushID(use.Kind);
            Link(use.GoodId, use.Name, _placeId, use.Locked ? Kit.Faint : Kit.Text);
            ImGui.PopID();
            string detail = use.Kind;
            if (use.Amount > 0)
                detail += use.PerBatch > 1 ? $" · {use.Amount:N0} for {use.PerBatch:N0}" : $" · {use.Amount:N0} each";
            ImGui.SameLine(0, 8);
            Kit.Small(detail, Kit.Faint);
            if (use.Locked)
            {
                ImGui.SameLine(0, 8);
                Kit.Small(GoodInspectorUi.Needs(use.UnlockedBy), Kit.Warning);
            }
        }
    }
}
