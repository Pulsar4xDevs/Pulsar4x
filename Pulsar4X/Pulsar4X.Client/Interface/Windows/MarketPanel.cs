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
    /// The Market function (docs/design/ui-market-window.md): each market office you can see, your own first, with its
    /// head, its supply order and its listings in words; a page per good with its prices, chart, the listing as a sentence
    /// and its editor (or Buy at another faction's office), and the same good at every other office; every good across
    /// offices; and the intel the market head reads. Drawn with <see cref="Kit"/>.
    /// </summary>
    public partial class MarketPanel : UniquePulsarGuiWindow<MarketPanel>
    {
        internal const string Title = "Market";

        enum Page { Office, Good, ByGood, Intel }

        /// <summary>A market office: a colony with a logistics office, yours or another faction's that you can see.</summary>
        sealed record Office(string SystemId, string SystemName, EntitySnapshot Entity, MarketView Market)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool Own => Entity.Relation == OwnerRelation.Owned;
            public ColonyView? Colony => Entity.GetView<ColonyView>();
            public bool HeadSeated => Colony is { } c && MarketSeatUi.IsSeated(c.MarketHeadId);
            public List<MarketGoodView> Listed => Market.Goods.Where(g => !g.Relocation).OrderBy(g => g.Name, StringComparer.CurrentCulture).ToList();
            public int Slots => MarketTabDisplay.OfficeSlots(Market);
            /// <summary>Whose office it is, in a few words: "Your office" or "Americas Compact's office".</summary>
            public string Whose => Own ? "Your market office" : $"{Owner}'s office";
            public string Owner => Own ? "you" : FactionName(Entity);
        }

        Page _page = Page.Office;
        int? _officeId;
        string? _cargoId;
        string _search = "";
        string? _seatRefusal;
        readonly CommandRefusalNotice _notice = new();

        private MarketPanel() { }

        internal static MarketPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<MarketPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new MarketPanel());
        }

        /// <summary>Open on an office, and on one good's page there when given.</summary>
        internal void Open(int? officeId, string? cargoId = null)
        {
            if (officeId is { } id)
                _officeId = id;
            if (cargoId != null)
            {
                _cargoId = cargoId;
                _page = Page.Good;
                if (officeId is { } office)
                    MarketTabDisplay.Select(office, cargoId);
            }
            else if (_page == Page.Good)
                _page = Page.Office;
            SetActive(true);
        }

        /// <summary>Show a page by its switch label: Offices, By good or Intel (for the dev autotest).</summary>
        internal void ShowPage(string label)
        {
            _page = label switch { "By good" => Page.ByGood, "Intel" => Page.Intel, _ => Page.Office };
            SetActive(true);
        }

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
            // The seat chooser and the appraisal are top-level windows drawn from here.
            MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
            MarketAppraisalDisplay.DrawWindow();
        }

        private void Content(IClientGalaxy galaxy)
        {
            var offices = Offices(galaxy);
            Header();
            if (offices.Count == 0)
            {
                Kit.Empty("market-none", Kit.Glyph.Coins, "No market office in sight",
                    "A colony with logistics has a market: build a Colony Admin with Logistic Capacity in Production. Other factions' offices show here when you can see them.",
                    null, 150);
                return;
            }
            var office = offices.FirstOrDefault(o => o.Entity.Id == _officeId) ?? offices.FirstOrDefault(o => o.Own) ?? offices[0];
            _officeId = office.Entity.Id;

            if (_page == Page.Good)
            {
                if (_cargoId == null || !HasGood(office, _cargoId))
                    _page = Page.Office;
            }

            if (_page == Page.Good)
                Crumbs(office, GoodName(office, _cargoId!));
            else
                Headlines(offices, office);
            _notice.Draw(0);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##market-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_page)
                {
                    case Page.Office: OfficePage(offices, office, galaxy); break;
                    case Page.Good: GoodPage(offices, office, _cargoId!, galaxy); break;
                    case Page.ByGood: ByGoodPage(offices); break;
                    case Page.Intel: IntelPage(offices, office, galaxy); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Header ------------------------------------------------------------------------------------------------

        static readonly string[] PageLabels = { "Offices", "By good", "Intel" };
        static readonly Kit.Glyph[] PageGlyphs = { Kit.Glyph.Coins, Kit.Glyph.List, Kit.Glyph.Search };

        private void Header()
        {
            Kit.Title(Title, Kit.HeroPx);
            if (_page == Page.Good)
                return;
            float width = 6 + PageLabels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            Kit.RightAlign(width);
            int view = _page switch { Page.ByGood => 1, Page.Intel => 2, _ => 0 };
            if (Kit.Segmented("market-view", ref view, PageLabels, PageGlyphs))
                _page = view switch { 1 => Page.ByGood, 2 => Page.Intel, _ => Page.Office };
        }

        private void Crumbs(Office office, string goodName)
        {
            if (Kit.Button("Back##market-crumb", Kit.Tone.Ghost, Kit.Glyph.ChevronLeft))
                _page = Page.Office;
            Kit.Tip($"Back to {office.Name}'s market.");
            ImGui.SameLine(0, 4);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7);
            Kit.Small($"/  Market  /  {office.Name}  /  {goodName}", Kit.Faint);
            Kit.Rule(4);
        }

        // ---- Headlines ---------------------------------------------------------------------------------------------

        private void Headlines(List<Office> offices, Office selected)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;
            var own = offices.Where(o => o.Own).ToList();
            var home = selected.Own ? selected : own.FirstOrDefault();

            // Listings: slots used at your offices.
            if (own.Count == 0)
                Kit.StatTile("kpi-listings", "Your listings", "no office", "build a Colony Admin with Logistic Capacity", Kit.Faint, Kit.Glyph.Coins, width);
            else
            {
                int used = own.Sum(o => o.Slots), cap = own.Sum(o => o.Market.Capacity);
                if (Kit.StatTile("kpi-listings", "Your listings", $"{used} of {cap}",
                        used == 0 ? "nothing listed: open a good to list it" : own.Count == 1 ? $"at {own[0].Name} · {cap - used} free" : $"at {own.Count} offices · {cap - used} free",
                        used == 0 ? Kit.Faint : used >= cap ? Kit.Warning : Kit.Accent, Kit.Glyph.Coins, width, clickable: home != null))
                {
                    _officeId = home!.Entity.Id;
                    _page = Page.Office;
                }
                Kit.Tip("Goods your offices list to buy or sell, of the slots they have. A full office lists nothing more.");
            }
            ImGui.SameLine(0, 10);

            // Market head: who prices your listings and works the Buy and Sell rules.
            var empty = own.FirstOrDefault(o => !o.HeadSeated);
            if (own.Count == 0)
                Kit.StatTile("kpi-head", "Market head", "none", "a head needs an office to run", Kit.Faint, Kit.Glyph.Person, width);
            else if (empty != null)
            {
                if (Kit.StatTile("kpi-head", "Market head", "Nobody", $"{empty.Name}'s prices are typed by hand",
                        Kit.Warning, Kit.Glyph.Person, width, clickable: true))
                {
                    _officeId = empty.Entity.Id;
                    _page = Page.Office;
                }
                Kit.Tip("An office without a head lists only the prices you type, and its colony's Buy and Sell stock rules do nothing. Click to appoint one.");
            }
            else
            {
                var head = home!;
                Kit.StatTile("kpi-head", "Market head", head.Colony?.MarketHeadName ?? "Seated",
                    own.Count == 1 ? $"runs {head.Name}" : $"every one of your {own.Count} offices has one", Kit.Success, Kit.Glyph.Person, width);
                Kit.Tip("The head prices your listings and works the Buy and Sell stock rules.");
            }
            if (columns == 4) ImGui.SameLine(0, 10);

            // Other factions' offices you can trade with.
            var foreign = offices.Where(o => !o.Own).ToList();
            int open = foreign.Count(o => o.Market.ExchangeOpen);
            int forSale = foreign.Where(o => o.Market.ExchangeOpen).Sum(o => o.Listed.Count(g => g.SellQuantity > 0));
            if (Kit.StatTile("kpi-partners", "Trading partners", foreign.Count == 0 ? "none" : open == 1 ? "1 office" : $"{open} offices",
                    foreign.Count == 0 ? "no other faction's office in sight"
                        : open < foreign.Count ? $"{forSale} listings for sale · {foreign.Count - open} not mutual" : $"{forSale} listings for sale",
                    open > 0 ? Kit.Teal : Kit.Faint, Kit.Glyph.Globe, width, clickable: foreign.Count > 0))
                _page = Page.ByGood;
            Kit.Tip("Other factions' offices whose books you can see. Where trade is mutual you can buy from them. Click to compare prices by good.");
            ImGui.SameLine(0, 10);

            // The supply order at the selected (or first) office of yours.
            if (home == null)
                Kit.StatTile("kpi-supply", "Supply order", "none", "orders need an office of yours", Kit.Faint, Kit.Glyph.Layers, width);
            else
            {
                var goal = Supply(home);
                if (Kit.StatTile("kpi-supply", "Supply order", goal?.Name ?? "none",
                        goal != null ? $"{home.Name}: {goal.Status.ToLowerInvariant()}" : "your offices trade only by hand",
                        goal != null ? Kit.Accent : Kit.Faint, Kit.Glyph.Layers, width, clickable: true))
                {
                    _officeId = home.Entity.Id;
                    _page = Page.Office;
                }
                Kit.Tip("Run markets, Balance or Stockpile: a standing order that keeps your offices' books posted. Click to set one.");
            }
        }

        // ---- Data ----------------------------------------------------------------------------------------------------

        private static List<Office> Offices(IClientGalaxy galaxy)
        {
            var list = new List<Office>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Kind != BodyKind.Colony) continue;
                    if (e.GetView<MarketView>() is not { } market) continue;
                    list.Add(new Office(summary.SystemId, summary.Name, e, market));
                }
            }
            return list.OrderBy(o => !o.Own).ThenBy(o => o.SystemName, StringComparer.CurrentCulture)
                .ThenBy(o => o.Name, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>The supply order the office's colony is running, or null.</summary>
        static GoalSnapshot? Supply(Office office)
            => office.Entity.GetView<OrdersView>()?.goal is { Name: "Run markets" or "Balance" or "Stockpile" } goal ? goal : null;

        /// <summary>The faction that owns another faction's office, by name ("another faction" when unknown).</summary>
        static string FactionName(EntitySnapshot entity)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            string name = galaxy == null ? "" : ForeignEntities.FactionName(galaxy.Stances, entity.FactionId);
            return name is { Length: > 0 } ? name : "another faction";
        }

        static bool HasGood(Office office, string cargoId)
            => office.Market.Goods.Any(g => g.CargoId == cargoId && !g.Relocation)
               || (office.Own && office.Market.Addable.Any(c => c.CargoId == cargoId));

        static string GoodName(Office office, string cargoId)
            => office.Market.Goods.FirstOrDefault(g => g.CargoId == cargoId)?.Name
               ?? office.Market.Addable.FirstOrDefault(c => c.CargoId == cargoId)?.Name ?? cargoId;

        static bool Matches(string text, string search)
            => search.Length == 0 || text.Contains(search, StringComparison.CurrentCultureIgnoreCase);

        // ---- Formatting ----------------------------------------------------------------------------------------------

        static string Money(decimal amount) => Stringify.Money(amount, 2, CultureInfo.CurrentCulture);
        static string Qty(long units) => units.ToString("N0", CultureInfo.CurrentCulture);

        /// <summary>The listing as a sentence: "Sells up to 1,000 at $2.50 · buys up to 500 at $2.00 · keeps 200".</summary>
        static string ListingText(MarketGoodView good, bool own)
        {
            var parts = new List<string>();
            if (good.SellQuantity > 0)
                parts.Add($"{(own ? "sells" : "sells")} up to {Qty(good.SellQuantity)} at {Money(good.Ask)}");
            if (good.BuyQuantity > 0)
                parts.Add($"buys up to {Qty(good.BuyQuantity)} at {Money(good.Bid)}");
            if (good.Reserve > 0)
                parts.Add($"keeps {Qty(good.Reserve)}");
            if (parts.Count == 0)
                return "listed, neither buying nor selling";
            string text = string.Join(" · ", parts);
            return char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
        }
    }
}
