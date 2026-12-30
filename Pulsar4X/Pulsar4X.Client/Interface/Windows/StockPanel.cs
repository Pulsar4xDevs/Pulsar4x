using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Stock &amp; Logistics function (docs/design/ui-stock-window.md): what each colony and ship holds, how full its stores
    /// are, and what its stock rules are doing in words (making, buying, selling, short with no head to act); a page per good
    /// with its rule slider and what each handle does; and the relocations and hauls under way. Drawn with <see cref="Kit"/>.
    /// </summary>
    public partial class StockPanel : UniquePulsarGuiWindow<StockPanel>
    {
        internal const string Title = "Stock & Logistics";

        enum Page { Stock, Good, Hauls }

        /// <summary>A colony or ship of yours with cargo stores.</summary>
        sealed record Place(string SystemId, string SystemName, EntitySnapshot Entity, CargoStorageView Cargo)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool IsColony => Entity.Kind == BodyKind.Colony;
        }

        /// <summary>
        /// One good at one place: what is held (summed over stores and instances) and, at a colony, its warehouse row (the
        /// rule, queued, listing). A ruled good with none held has no item.
        /// </summary>
        sealed record Good(string CargoId, string Name, string Kind, long Units, long Escrow, double MassKg, double Volume,
            CargoItemView? Item, WarehouseStockRow Row)
        {
            public bool HasRule => Row.HasRule;

            /// <summary>A good the colony's market could trade, neither held nor ruled: hidden until searched for.</summary>
            public bool Tradable => Item == null && !HasRule && Units == 0;
        }

        Page _page = Page.Stock;
        int? _placeId;
        string? _cargoId;
        string? _warehouseRefusal;
        readonly CommandRefusalNotice _notice = new();

        private StockPanel() { }

        internal static StockPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<StockPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new StockPanel());
        }

        /// <summary>Open on the Hauls view.</summary>
        internal void OpenHauls()
        {
            _page = Page.Hauls;
            SetActive(true);
        }

        /// <summary>Open on a colony's or ship's stock (or the last one shown).</summary>
        internal void Open(int? entityId)
        {
            _page = Page.Stock;
            if (entityId is { } id)
                _placeId = id;
            SetActive(true);
        }

        /// <summary>Open on one good's page at a colony or ship.</summary>
        internal void OpenGood(int placeId, string cargoId)
        {
            _placeId = placeId;
            _cargoId = cargoId;
            _page = Page.Good;
            SetActive(true);
        }

        /// <summary>Dev autotest: type into the goods search box.</summary>
        internal void AutotestSearch(string text) => _search = text;

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content(galaxy);
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
            IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
            MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
        }

        string? _seatRefusal;

        private void Content(IClientGalaxy galaxy)
        {
            var places = Places(galaxy);
            var offices = HaulOffices(galaxy);
            var place = places.FirstOrDefault(p => p.Entity.Id == _placeId) ?? places.FirstOrDefault();
            _placeId = place?.Entity.Id;
            Good? good = null;
            if (_page == Page.Good)
            {
                good = place == null ? null : Goods(place).FirstOrDefault(g => g.CargoId == _cargoId);
                if (good == null)
                    _page = Page.Stock;
            }

            Header(offices.Sum(o => o.Count));
            if (_page == Page.Good)
                Crumbs(place!, good!);
            else
                Headlines(places, offices);
            _notice.Draw(0);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##stock-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_page)
                {
                    case Page.Stock: StockPage(places, place, galaxy); break;
                    case Page.Good: GoodPage(place!, good!, galaxy); break;
                    case Page.Hauls: HaulsPage(offices, galaxy); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Header ------------------------------------------------------------------------------------------------

        private void Header(int hauls)
        {
            Kit.Title(Title, Kit.HeroPx);
            if (_page == Page.Good)
                return;
            var labels = new[] { "Stock", hauls > 0 ? $"Hauls · {hauls}" : "Hauls" };
            var glyphs = new[] { Kit.Glyph.Box, Kit.Glyph.Rocket };
            float width = 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            Kit.RightAlign(width);
            int view = _page == Page.Hauls ? 1 : 0;
            // Kit.Segmented reports "stock-view:<label>"; the tutorial's ids for these two are reported below as well.
            var before = ImGui.GetCursorScreenPos();
            if (Kit.Segmented("stock-view", ref view, labels, glyphs))
                _page = view == 1 ? Page.Hauls : Page.Stock;
            if (TutorialHighlight.On)
            {
                float first = Kit.Measure(labels[0], Kit.BodyPx).X + 28 + Kit.BodyPx + 6;
                ImGui.SetCursorScreenPos(before + new Vector2(3, 3));
                ImGui.Dummy(new Vector2(first, 24));
                TutorialHighlight.Item("stock-section:goods");
                ImGui.SetCursorScreenPos(before + new Vector2(3 + first, 3));
                ImGui.Dummy(new Vector2(width - first - 6, 24));
                TutorialHighlight.Item("stock-section:hauls");
                ImGui.SetCursorScreenPos(before);
                ImGui.Dummy(new Vector2(width, 30));
            }
        }

        private void Crumbs(Place place, Good good)
        {
            if (Kit.Button("Back##stock-crumb", Kit.Tone.Ghost, Kit.Glyph.ChevronLeft))
                _page = Page.Stock;
            Kit.Tip($"Back to {place.Name}'s stock.");
            ImGui.SameLine(0, 4);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7);
            Kit.Small($"/  Stock  /  {place.Name}  /  {good.Name}", Kit.Faint);
            Kit.Rule(4);
        }

        private void Headlines(List<Place> places, List<(string SystemId, EntitySnapshot Office, int Count)> offices)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            // The fullest colony warehouse store (a ship's full fuel tank is not a problem).
            var fullest = places.Where(p => p.IsColony).SelectMany(p => p.Cargo.Stores.Where(s => s.MaxVolume > 0).Select(s => (Place: p, Store: s)))
                .OrderByDescending(x => Fill(x.Store)).FirstOrDefault();
            if (fullest.Store != null)
            {
                double fill = Fill(fullest.Store);
                if (Kit.StatTile("kpi-store", "Fullest store", $"{fullest.Store.TypeName} {Percent(fill)}",
                        $"at {fullest.Place.Name} · {Volume(fullest.Store.MaxVolume - fullest.Store.FreeVolume)} of {Volume(fullest.Store.MaxVolume)}",
                        fill >= 0.95 ? Kit.Danger : fill >= 0.8 ? Kit.Warning : Kit.Success, Kit.Glyph.Box, width, clickable: true))
                {
                    _placeId = fullest.Place.Entity.Id;
                    _page = Page.Stock;
                }
                Kit.Tip("The fullest warehouse store of all your colonies. A full store takes nothing more: mines stop, deliveries wait. Click to see it.");
            }
            else
                Kit.StatTile("kpi-store", "Fullest store", "no stores", "no colony of yours has a warehouse", Kit.Faint, Kit.Glyph.Box, width);
            ImGui.SameLine(0, 10);

            // Goods under a Make or Buy level.
            var shortGoods = places.Where(p => p.IsColony).SelectMany(p => Goods(p).Where(Below).Select(g => (Place: p, Good: g))).ToList();
            var firstShort = shortGoods.FirstOrDefault();
            bool anyTarget = places.Any(p => p.IsColony && p.Cargo.StockRules.Any(r => r.Min != null || r.MarketMin != null));
            if (Kit.StatTile("kpi-short", "Below target", shortGoods.Count == 0 ? "nothing" : shortGoods.Count == 1 ? "1 good" : $"{shortGoods.Count} goods",
                    firstShort.Good != null ? $"{firstShort.Good.Name} at {firstShort.Place.Name}: {Units(firstShort.Good.Units)} of {Units(Target(firstShort.Good.Row))}"
                        : anyTarget ? "every rule's Make and Buy are met" : "no Make or Buy rules yet",
                    shortGoods.Count > 0 ? Kit.Warning : anyTarget ? Kit.Success : Kit.Faint, Kit.Glyph.Down, width, clickable: shortGoods.Count > 0))
            {
                _placeId = firstShort.Place.Entity.Id;
                _page = Page.Stock;
                _show = Show.Short;
            }
            Kit.Tip("Goods held under their Make or Buy level. Click to see them.");
            if (columns == 4) ImGui.SameLine(0, 10);

            // Rules that nobody acts on.
            var colonies = places.Where(p => p.IsColony).ToList();
            int rules = colonies.Sum(p => p.Cargo.StockRules.Count(r => WarehouseStockUi.HasRule(r.MarketMin, r.IndustryMin, r.IndustryMax, r.MarketMax)));
            var idle = colonies.Select(p => (Place: p, Why: IdleWhy(p))).FirstOrDefault(x => x.Why != null);
            if (Kit.StatTile("kpi-rules", "Stock rules", rules == 0 ? "none" : rules == 1 ? "1 rule" : $"{rules} rules",
                    idle.Why != null ? $"{idle.Place.Name}: {idle.Why}" : rules == 0 ? "click a good to set one" : "every rule has its head",
                    idle.Why != null ? Kit.Warning : rules > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Gear, width, clickable: idle.Why != null))
            {
                _placeId = idle.Place.Entity.Id;
                _page = Page.Stock;
            }
            Kit.Tip("A rule's Make and Recycle are orders to the industry head; Buy and Sell to the market head. Without the head, they do nothing. Mines, farms and other producers that run on their own follow Make without a head.");
            ImGui.SameLine(0, 10);

            int relocations = offices.Sum(o => o.Office.GetView<MarketView>()?.Goods.Count(g => g.Relocation) ?? 0);
            int hauls = offices.Sum(o => o.Count) - relocations;
            if (Kit.StatTile("kpi-hauls", "Under way", hauls + relocations == 0 ? "nothing" : $"{hauls} {(hauls == 1 ? "haul" : "hauls")}",
                    relocations > 0 ? $"and {relocations} {(relocations == 1 ? "relocation" : "relocations")} of people" : "no relocations",
                    hauls + relocations > 0 ? Kit.Teal : Kit.Faint, Kit.Glyph.Rocket, width, clickable: true))
                _page = Page.Hauls;
            Kit.Tip("Shipments sealed at market offices you can see, and people moving between colonies. Click for the list.");
        }

        /// <summary>Why a colony's rules sit idle, in a few words, or null when every bound has its head.</summary>
        static string? IdleWhy(Place place)
        {
            var rules = place.Cargo.StockRules;
            bool industryRules = rules.Any(StockRuleOwnerUi.NeedsIndustryHead);
            bool marketRules = rules.Any(r => r.MarketMin != null || r.MarketMax != null);
            if (industryRules && !place.Cargo.IndustrySeatFilled && marketRules && !place.Cargo.MarketSeatFilled)
                return "no industry or market head";
            if (industryRules && !place.Cargo.IndustrySeatFilled)
                return "Make rules idle, no industry head";
            if (marketRules && !place.Cargo.MarketSeatFilled)
                return "Buy and Sell idle, no market head";
            return null;
        }

        // ---- Data ----------------------------------------------------------------------------------------------------

        private static List<Place> Places(IClientGalaxy galaxy)
        {
            var list = new List<Place>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.Kind != BodyKind.Colony && e.Kind != BodyKind.Ship) continue;
                    if (e.GetView<CargoStorageView>() is not { Stores.Count: > 0 } cargo) continue;
                    list.Add(new Place(summary.SystemId, summary.Name, e, cargo));
                }
            }
            // Colonies first, then ships; by system, then name.
            return list.OrderBy(p => !p.IsColony).ThenBy(p => p.SystemName, StringComparer.CurrentCulture)
                .ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>Every good held or ruled at a place, by name.</summary>
        private static List<Good> Goods(Place place)
        {
            var held = new Dictionary<string, (long Units, long Escrow, double Mass, double Volume, CargoItemView Item)>();
            foreach (var store in place.Cargo.Stores)
                foreach (var item in store.Items)
                {
                    string id = item.CargoId.Length > 0 ? item.CargoId : item.Name;
                    held[id] = held.TryGetValue(id, out var h)
                        ? (h.Units + item.Units, h.Escrow + item.UnitsInEscrow, h.Mass + item.MassStoredKg, h.Volume + item.VolumeStored, h.Item)
                        : (item.Units, item.UnitsInEscrow, item.MassStoredKg, item.VolumeStored, item);
                }
            var list = new List<Good>();
            // At a colony, also every good its market could trade, so a rule can be set on a good not held yet.
            var tradable = place.IsColony ? place.Entity.GetView<MarketView>()?.Addable : null;
            foreach (var row in WarehouseStockUi.Rows(place.Cargo, tradable))
            {
                if (held.TryGetValue(row.CargoId, out var h))
                    list.Add(new Good(row.CargoId, row.Name, h.Item.ItemKind ?? "", h.Units, h.Escrow, h.Mass, h.Volume, h.Item, row));
                else
                    list.Add(new Good(row.CargoId, row.Name, row.ItemKind, row.Stock, 0, row.Stock * (double)row.MassPerUnitKg, 0, null, row));
            }
            return list;
        }

        /// <summary>Every market office with relocations or hauls the faction can see: yours first, then other factions' that grant you trade.</summary>
        private static List<(string SystemId, EntitySnapshot Office, int Count)> HaulOffices(IClientGalaxy galaxy)
        {
            var list = new List<(string, EntitySnapshot, int)>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Kind != BodyKind.Colony) continue;
                    int relocations = e.GetView<MarketView>()?.Goods.Count(g => g.Relocation) ?? 0;
                    int hauls = e.GetView<IntelBookView>()?.Rows.Count(r => r.Kind == IntelKind.Haul) ?? 0;
                    if (relocations + hauls > 0)
                        list.Add((summary.SystemId, e, relocations + hauls));
                }
            }
            return list.OrderBy(o => o.Item2.Relation != OwnerRelation.Owned).ToList();
        }

        // ---- Words and numbers ---------------------------------------------------------------------------------------

        static double Fill(CargoTypeStoreView store) => store.MaxVolume <= 0 ? 0 : Math.Clamp((store.MaxVolume - store.FreeVolume) / store.MaxVolume, 0, 1);

        static string Percent(double fraction) => (fraction * 100).ToString(fraction > 0 && fraction < 0.01 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";

        static string Units(long units) => units.ToString("N0", CultureInfo.CurrentCulture);

        static string Mass(double kg) => kg <= 0 ? "0 kg" : Stringify.Mass(kg, "0.#");

        static string Volume(double m3) => Stringify.VolumeLtr(m3, "0.#");

        /// <summary>The higher of Make and Buy: what the colony means to hold at least.</summary>
        static long Target(WarehouseStockRow row) => Math.Max(row.Min ?? 0, row.MarketMin ?? 0);

        static bool Below(Good good) => (good.Row.Min is { } make && good.Units < make && !good.Row.PassivePaused) || (good.Row.MarketMin is { } buy && good.Units < buy);

        /// <summary>
        /// What a colony's rule is doing about a good now, in a word or two, its colour, and the sentence behind it. Grey
        /// when nothing needs doing; a colour only with words that say what is off.
        /// </summary>
        static (string Word, Vector4 Colour, string Why) State(Place place, Good good)
        {
            var row = good.Row;
            if (!place.IsColony || !row.HasRule)
                return ("", Kit.Faint, "");
            bool industry = place.Cargo.IndustrySeatFilled, market = place.Cargo.MarketSeatFilled;
            long units = good.Units;

            var passive = StockRuleOwnerUi.PassiveState(row, units);
            if (passive is { Paused: false } producing && !(row.MarketMin is { } short_ && units < short_))
                return (producing.Word, Kit.Accent, producing.Why);
            if (passive == null && row.Min is { } make && units < make)
            {
                long gap = make - units;
                if (!industry)
                    return ("Short · no industry head", Kit.Warning, $"{Units(gap)} under Make. Nobody runs industry here, so nothing is queued.");
                if (row.Queued > 0)
                    return ("Making", Kit.Accent, $"{Units(gap)} under Make; {Units(row.Queued)} queued in Production.");
                return ("Short", Kit.Warning, $"{Units(gap)} under Make and nothing queued yet: the industry head queues it at the next pass, if a line here makes it.");
            }
            if (row.MarketMin is { } buy && units < buy)
            {
                long gap = buy - units;
                return row.ListingState switch
                {
                    StockListingState.Listed => ("Buying", Kit.Accent, $"{Units(gap)} under Buy; the market head bids for it."),
                    StockListingState.NoSlot => ("Short · no market slot", Kit.Warning, $"{Units(gap)} under Buy, but every market slot is taken by goods ranked higher."),
                    _ when !market => ("Short · no market head", Kit.Warning, $"{Units(gap)} under Buy. Nobody runs the market here, so nothing is bought."),
                    _ => ("Short", Kit.Warning, $"{Units(gap)} under Buy; the market lists it at its next pass."),
                };
            }
            if (row.Max is { } sell && units > sell)
            {
                long over = units - sell;
                return row.ListingState switch
                {
                    StockListingState.Listed => ("Selling", Kit.Success, $"{Units(over)} over Sell; listed on the market."),
                    StockListingState.NoSlot => ("Over · no market slot", Kit.Warning, $"{Units(over)} over Sell, but every market slot is taken by goods ranked higher."),
                    _ when !market => ("Over · no market head", Kit.Warning, $"{Units(over)} over Sell. Nobody runs the market here, so nothing is sold."),
                    _ => ("Over", Kit.Muted, $"{Units(over)} over Sell; the market lists it at its next pass."),
                };
            }
            if (row.IndustryMax is { } recycle && units > recycle)
                return industry
                    ? ("Recycling", Kit.Teal, $"{Units(units - recycle)} over Recycle; the industry head breaks it down.")
                    : ("Over · no industry head", Kit.Warning, $"{Units(units - recycle)} over Recycle. Nobody runs industry here, so nothing is recycled.");
            if (passive is { } held)
                return (held.Word, held.Paused ? Kit.Teal : Kit.Accent, held.Why);
            return ("On target", Kit.Faint, "Held between the rule's bounds: nothing to do.");
        }

        /// <summary>"make 50 · buy 20 · sell above 100 · recycle above 5", leaving out what is unset.</summary>
        internal static string RuleText(StockRuleView rule)
            => RuleText(rule.Min, rule.MarketMin, rule.Max, rule.IndustryMax);

        static string RuleText(WarehouseStockRow row) => RuleText(row.Min, row.MarketMin, row.Max, row.IndustryMax);

        static string RuleText(long? make, long? buy, long? sell, long? recycle)
        {
            var parts = new List<string>();
            if (make is { } m) parts.Add($"make {m:N0}");
            if (buy is { } b) parts.Add($"buy {b:N0}");
            if (sell is { } s) parts.Add($"sell above {s:N0}");
            if (recycle is { } r) parts.Add($"recycle above {r:N0}");
            return string.Join(" · ", parts);
        }
    }
}
