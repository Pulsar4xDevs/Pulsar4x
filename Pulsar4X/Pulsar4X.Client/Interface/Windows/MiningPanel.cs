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
    /// The Mining &amp; Survey function (docs/design/ui-mining-window.md): your colonies' mines as cards (what they dig, what holds
    /// them back, what runs out), every body you know as tiles by how far it is surveyed, and a page per body with its survey
    /// steps, its deposits and the actions that move them on. Drawn with <see cref="Kit"/>, like the Production panel.
    /// </summary>
    public partial class MiningPanel : UniquePulsarGuiWindow<MiningPanel>
    {
        internal const string Title = "Mining & Survey";

        enum Page { Mines, Bodies, Body }

        /// <summary>A body, with your colony on it when you have one.</summary>
        sealed record Site(string SystemId, string SystemName, EntitySnapshot Body, EntitySnapshot? Colony)
        {
            public string Name => Body.GetView<NameView>()?.Name ?? "?";
            public string ColonyName => Colony?.GetView<NameView>()?.Name ?? "";
            public ColonyMiningView? Mining => Colony?.GetView<ColonyMiningView>();
            public MineralDepositsView? Deposits => Body.GetView<MineralDepositsView>();
            public GeoSurveyView? Survey => Body.GetView<GeoSurveyView>();
            public bool HasMines => Mining is { NumberOfMines: > 0 };
            public bool KnowsDeposits => Deposits is { Deposits.Count: > 0 };
            /// <summary>A planet, dwarf planet or moon: drawn as a tile. Asteroids and comets go in a list.</summary>
            public bool IsMajor => Body.Kind is BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon;
        }

        /// <summary>A ship of yours with a geo surveyor, and where it is.</summary>
        sealed record Surveyor(ShipSnapshot Ship, string FleetName);

        const string FactorHelp = "Mines dig at their rate times four factors: infrastructure, the mining power tier's share of demand, "
            + "the mining staff share, and food and water. Each is 100% when nothing is short.";
        const string AccessHelp = "Accessibility (0 to 1) is the share of a mine's rate it gets on this deposit. "
            + "Research raises it; the rates shown already include it.";

        Page _page = Page.Mines;
        int? _bodyId;
        readonly CommandRefusalNotice _notice = new();

        private MiningPanel() { }

        internal static MiningPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<MiningPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new MiningPanel());
        }

        /// <summary>Open on a body's page (or the body under a colony); with no body, or one this panel does not list, on the mines.</summary>
        internal void Open(int? bodyId)
        {
            if (bodyId is { } id)
            {
                if (_page != Page.Body)
                    _cameFrom = _page;
                _bodyId = id;
                _page = Page.Body;
            }
            else if (_page == Page.Body)
                _page = Page.Mines;
            SetActive(true);
        }

        /// <summary>Open on the bodies, showing those that still need a survey.</summary>
        internal void OpenSurvey()
        {
            _page = Page.Bodies;
            _show = Show.Unsurveyed;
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
        }

        private void Content(IClientGalaxy galaxy)
        {
            var sites = Sites(galaxy);
            var surveyors = Surveyors(galaxy);
            var body = sites.FirstOrDefault(s => s.Body.Id == _bodyId || s.Colony?.Id == _bodyId);
            if (_page == Page.Body && body == null)
                _page = Page.Mines;

            Header();
            if (_page == Page.Body)
                Crumbs(body!);
            else if (_page == Page.Bodies)
                Headlines(sites, surveyors);
            _notice.Draw(0);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##mining-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_page)
                {
                    case Page.Mines: MinesPage(sites, surveyors, galaxy); break;
                    case Page.Bodies: BodiesPage(sites, surveyors, galaxy); break;
                    case Page.Body: BodyPage(body!, surveyors, galaxy); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Header ------------------------------------------------------------------------------------------------

        private void Header()
        {
            var labels = new[] { "Mines", "Bodies" };
            var glyphs = new[] { Kit.Glyph.Pick, Kit.Glyph.Globe };
            Kit.Title(Title, Kit.HeroPx);
            if (_page == Page.Body)
                return;
            float width = 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            Kit.RightAlign(width);
            int view = _page == Page.Bodies ? 1 : 0;
            if (Kit.Segmented("mining-view", ref view, labels, glyphs))
                _page = view == 1 ? Page.Bodies : Page.Mines;
        }

        private void Crumbs(Site site)
        {
            if (Kit.Button("Back##mining-crumb", Kit.Tone.Ghost, Kit.Glyph.ChevronLeft))
                _page = _cameFrom;
            Kit.Tip(_cameFrom == Page.Bodies ? "Back to the bodies." : "Back to the mines.");
            ImGui.SameLine(0, 4);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7);
            Kit.Small($"/  {(_cameFrom == Page.Bodies ? "Bodies" : "Mines")}  /  {site.SystemName}  /  {site.Name}", Kit.Faint);
            Kit.Rule(4);
        }

        Page _cameFrom = Page.Mines;

        private void GoBody(Site site)
        {
            if (_page != Page.Body)
                _cameFrom = _page;
            _bodyId = site.Body.Id;
            _page = Page.Body;
        }

        private void Headlines(List<Site> sites, List<Surveyor> surveyors)
        {
            var mined = sites.Where(s => s.HasMines).ToList();
            int mines = mined.Sum(s => s.Mining!.NumberOfMines);
            double dug = mined.Sum(s => Dug(s.Mining!));
            var heldBack = mined.Where(s => s.Mining!.OutputFactor < FullRate).OrderBy(s => s.Mining!.OutputFactor).FirstOrDefault();
            var first = mined.SelectMany(s => s.Mining!.Minerals.Where(r => r.CanMine && r.YearsToDepletion is > 0).Select(r => (Site: s, Row: r)))
                .OrderBy(x => x.Row.YearsToDepletion).FirstOrDefault();
            var surveyable = sites.Where(s => s.Survey != null && s.IsMajor).ToList();
            var small = sites.Where(s => s.Survey != null && !s.IsMajor).ToList();
            int smallDone = small.Count(s => GeoSurveyUi.HasCrust(s.Survey));
            int crust = surveyable.Count(s => GeoSurveyUi.HasCrust(s.Survey));
            int underWay = surveyable.Count(s => !GeoSurveyUi.HasCrust(s.Survey) && GeoSurveyUi.StageProgressText(s.Survey).Length > 0);

            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            Kit.StatTile("kpi-mines", "Mines", mines == 0 ? "none" : mines == 1 ? "1 mine" : $"{mines:N0} mines",
                mines == 0 ? "build one in Production" : mined.Count == 1 ? $"at {mined[0].ColonyName}" : $"at {mined.Count} colonies",
                mines > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Pick, width);
            Kit.Tip("Mines are facilities: a factory line makes them and they are installed on a colony.");
            ImGui.SameLine(0, 10);

            string heldNote = heldBack != null
                ? $"{heldBack.ColonyName} at {Percent(heldBack.Mining!.OutputFactor)}: {WorstFactor(heldBack.Mining!).Name.ToLowerInvariant()}"
                : mines > 0 ? "every mine at full rate" : "nothing is dug yet";
            Kit.StatTile("kpi-dug", "Dug a year", mines > 0 ? Mass(dug) : "nothing", heldNote,
                heldBack != null ? Kit.Warning : mines > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Box, width);
            Kit.Tip(FactorHelp);
            if (columns == 4) ImGui.SameLine(0, 10);

            if (first.Row is { YearsToDepletion: { } years })
                Kit.StatTile("kpi-runs-out", "Runs out first", Years(years), $"{first.Row.Name} at {first.Site.Name}, at today's rate",
                    years < 5 ? Kit.Danger : years < 25 ? Kit.Warning : Kit.Success, Kit.Glyph.Clock, width);
            else
                Kit.StatTile("kpi-runs-out", "Runs out first", "nothing in sight", mines > 0 ? "no deposit you dig has a known end" : "no deposit is being dug",
                    Kit.Faint, Kit.Glyph.Clock, width);
            Kit.Tip("Years until a deposit you dig is empty, at what every colony on its body digs today.");
            ImGui.SameLine(0, 10);

            int surveyorCount = surveyors.Count;
            if (Kit.StatTile("kpi-survey", "Crust surveyed", $"{crust} of {surveyable.Count} worlds",
                    (underWay > 0 ? $"{underWay} under way · " : "") + (surveyorCount == 1 ? "1 surveyor ship" : $"{surveyorCount} surveyor ships"),
                    surveyorCount == 0 && crust < surveyable.Count ? Kit.Warning : Kit.Teal, Kit.Glyph.Scan, width, clickable: true))
            {
                _page = Page.Bodies;
                _show = Show.Unsurveyed;
            }
            Kit.Tip($"Planets, dwarf planets and moons whose crust is surveyed. Asteroids and comets: {smallDone:N0} of {small.Count:N0}. Click to see what still needs a survey.");
        }

        // ---- Data ----------------------------------------------------------------------------------------------------

        private static List<Site> Sites(IClientGalaxy galaxy)
        {
            var list = new List<Site>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                var colonies = new Dictionary<int, EntitySnapshot>();
                foreach (var e in system.Entities)
                    if (e.Kind == BodyKind.Colony && e.Relation == OwnerRelation.Owned && e.GetView<ColonyView>()?.PlanetEntityId is { } planet)
                        colonies.TryAdd(planet, e);
                foreach (var body in system.Entities)
                {
                    if (body.Kind is not (BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet))
                        continue;
                    colonies.TryGetValue(body.Id, out var colony);
                    var site = new Site(summary.SystemId, summary.Name, body, colony);
                    if (site.KnowsDeposits || site.Mining != null || site.Survey != null)
                        list.Add(site);
                }
            }
            return list;
        }

        private static List<Surveyor> Surveyors(IClientGalaxy galaxy)
        {
            var list = new List<Surveyor>();
            void Walk(FleetSnapshot fleet)
            {
                foreach (var ship in fleet.Ships)
                    if (ship.CanGeoSurvey && list.All(s => s.Ship.Id != ship.Id))
                        list.Add(new Surveyor(ship, fleet.Name));
                foreach (var sub in fleet.SubFleets)
                    Walk(sub);
            }
            foreach (var fleet in galaxy.Fleets)
                Walk(fleet);
            return list;
        }

        // ---- Words and numbers ---------------------------------------------------------------------------------------

        const double FullRate = 0.995;

        /// <summary>What the colony's mines dig in a year at today's factors, kg.</summary>
        static double Dug(ColonyMiningView mining) => mining.Minerals.Sum(r => (double)r.AnnualProduction) * mining.OutputFactor;

        static IEnumerable<(string Name, double Value)> Factors(ColonyMiningView m)
        {
            yield return ("Power", m.Power);
            yield return ("Staff", m.Staff);
            yield return ("Infrastructure", m.Infrastructure);
            yield return ("Food and water", m.Needs);
        }

        static (string Name, double Value) WorstFactor(ColonyMiningView m) => Factors(m).OrderBy(f => f.Value).First();

        static string Percent(double fraction) => (fraction * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

        /// <summary>A mineral mass (1 unit is 1 kg) in t, kt or Mt.</summary>
        static string Mass(double kg)
        {
            if (kg <= 0) return "0 t";
            double t = kg / 1000.0;
            if (t < 1) return $"{kg:N0} kg";
            if (t < 10_000) return $"{t:N0} t";
            if (t < 10_000_000) return $"{t / 1000:N1} kt";
            return $"{t / 1_000_000:N1} Mt";
        }

        static string Years(double years)
        {
            if (years < 1) return Math.Max(1, years * 365).ToString("0", CultureInfo.InvariantCulture) + " days";
            if (years >= 1000) return "1,000+ years";
            return years.ToString(years < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + (Math.Round(years, 1) == 1 ? " year" : " years");
        }

        static string Ease(double accessibility) => accessibility >= 0.7 ? "easy" : accessibility >= 0.4 ? "fair" : "hard";

        static string KindText(BodyKind kind) => kind switch
        {
            BodyKind.DwarfPlanet => "Dwarf planet",
            _ => kind.ToString(),
        };

        static Vector4 ToneColour(SurveyTone tone) => tone switch
        {
            SurveyTone.Good => Kit.Success,
            SurveyTone.Ok => Kit.Accent,
            SurveyTone.Bad => Kit.Warning,
            _ => Kit.Faint,
        };

        /// <summary>The colony's state in a few words and its colour.</summary>
        static (string Word, Vector4 Colour) ColonyState(ColonyMiningView m, IReadOnlyCollection<string> byProducts)
        {
            if (m.NumberOfMines == 0) return ("No mines", Kit.Faint);
            var dug = m.Minerals.Where(r => r.CanMine).ToList();
            if (dug.Count == 0) return ("Idle: nothing here they dig", Kit.Danger);
            if (dug.All(r => r.AvailableToMine == 0)) return ("Dug out", Kit.Danger);
            if (dug.Any(r => r.StoreRoom == 0 && !byProducts.Contains(r.Name))) return ("Store full", Kit.Danger);
            if (m.OutputFactor < FullRate) return ($"Held back to {Percent(m.OutputFactor)}", Kit.Warning);
            return ("Digging", Kit.Success);
        }

        /// <summary>
        /// A mineral row's state in a word, its colour, and why. <paramref name="dugAndByProducts"/> are minerals dug as a main
        /// product that another mine also brings up as a by-product; they count as dug, only the word and tip say so.
        /// </summary>
        internal static (string Word, Vector4 Colour, string Why) RowState(MineralMiningRow row, IReadOnlyCollection<string> byProducts,
            IReadOnlyCollection<string> dugAndByProducts, bool hasMines)
        {
            if (!row.CanMine)
                return ("Not dug", Kit.Faint, hasMines
                    ? $"No mine here digs {row.Name} from the {GeoSurveyUi.LayerTitle(row.Layer).ToLowerInvariant()}. Build a mine that lists it."
                    : $"There are no mines here. Build a mine that lists {row.Name}.");
            if (row.AvailableToMine == 0)
                return ("Dug out", Kit.Danger, $"Nothing of {row.Name} is left in the {GeoSurveyUi.LayerTitle(row.Layer).ToLowerInvariant()} here.");
            bool by = byProducts.Contains(row.Name);
            if (row.StoreRoom == 0)
                return by
                    ? ("Thrown away", Kit.Warning, $"The stores are full of {row.Name}. As a by-product it is dug all the same and what does not fit is lost.")
                    : ("Store full", Kit.Danger, $"The stores here cannot take more {row.Name}, so the mines stop digging it. Move some out or build storage.");
            if (row.StoreRoom == null)
                return ("No store", Kit.Danger, $"This colony has no storage for {row.Name}'s cargo type, so nothing of it is kept.");
            if (by)
                return ("By-product", Kit.Teal, $"{row.Name} comes up with another mineral, at a fraction of the main rate.");
            if (dugAndByProducts.Contains(row.Name))
                return ("Digging + by-product", Kit.Success,
                    $"The mines here dig {row.Name} directly, and other mines on this colony also bring it up as a by-product of what they dig, at a fraction of their main rate.");
            return ("Digging", Kit.Success, $"The mines here dig {row.Name}.");
        }
    }
}
