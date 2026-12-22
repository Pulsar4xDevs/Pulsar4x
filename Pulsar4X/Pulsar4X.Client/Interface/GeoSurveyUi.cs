using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>How a survey line should be coloured. The ImGui side maps this onto <c>Styles</c>.</summary>
    public enum SurveyTone
    {
        Neutral,
        Bad,
        Ok,
        Good,
    }

    /// <summary>One line of a body's per-layer survey readout (crust, mantle, seabed).</summary>
    public sealed record SurveyLayerRow(
        DepositLayer Layer,
        string Name,
        string State,
        SurveyTone Tone,
        bool Exists,
        bool Complete);

    /// <summary>A body's deposits (or a colony's mining rows) for one layer, plus the note that
    /// stands in for rows the faction is not allowed to see yet.</summary>
    public sealed record DepositGroup<T>(
        DepositLayer Layer,
        string Title,
        bool Exists,
        bool Locked,
        string Note,
        IReadOnlyList<T> Rows);

    /// <summary>
    /// Pure, ImGui-free helpers that turn the per-faction <see cref="GeoSurveyView"/> into the
    /// words and yes/no answers the survey screens show. Survey is tiered: level 0 unsurveyed,
    /// 1 Surface, 2 Crust. A ship can raise a body up to the level of its scanners (Surface Surveyor 1, Crust Surveyor 2); <see cref="GeoSurveyView.ShipTierCap"/> is the best the faction can field;
    /// mantle and seabed are surveyed by facilities and arrive in <see cref="GeoSurveyView.Layers"/>.
    /// The old "IsSurveyComplete" really meant "crust done", so it is no longer a good test for
    /// "does this body still need a ship" or "can the player see its basics".
    /// </summary>
    public static partial class GeoSurveyUi
    {
        public const int ReconLevel = 1;
        public const int CrustLevel = 2;

        public const string LockedNote = "Locked: not surveyed (needs a survey station)";

        // ---- level and cap -------------------------------------------------------------

        /// <summary>The faction's crust level, never below 2 when the view says the survey is complete.</summary>
        public static int EffectiveLevel(GeoSurveyView? view)
        {
            if (view == null) return 0;
            int level = Math.Max(0, view.Level);
            if (view.IsSurveyComplete) level = Math.Max(level, CrustLevel);
            return Math.Min(level, CrustLevel);
        }

        /// <summary>The highest level a ship can take this body to, kept within 1..2.</summary>
        public static int ShipCap(GeoSurveyView? view)
            => view == null ? ReconLevel : Math.Clamp(view.ShipTierCap, ReconLevel, CrustLevel);

        public static string LevelName(int level) => level switch
        {
            <= 0 => "Unsurveyed",
            1 => "Surface",
            _ => "Crust",
        };

        // ---- what the player may see ---------------------------------------------------

        /// <summary>Surface (level 1) or better: gravity, temperature, atmosphere and partial minerals are readable.</summary>
        public static bool HasRecon(GeoSurveyView? view) => EffectiveLevel(view) >= ReconLevel;

        /// <summary>Crust (level 2): the full crust deposit amounts and the faction's own geo chart is not worth buying.</summary>
        public static bool HasCrust(GeoSurveyView? view) => EffectiveLevel(view) >= CrustLevel;

        /// <summary>A surface-only body shows its minerals with approximate amounts.</summary>
        public static bool MineralsArePartial(GeoSurveyView? view) => EffectiveLevel(view) == ReconLevel;

        /// <summary>Mineral info is shown from Surface on.</summary>
        public static bool ShowMinerals(GeoSurveyView? view) => HasRecon(view);

        /// <summary>A colony can be founded from Surface on, or once the faction's passive sensors have scanned the body.</summary>
        public static bool CanFoundColony(GeoSurveyView? view) => HasRecon(view) || (view?.SensorScanned ?? false);

        /// <summary>Resolution elements a first sensor scan needs across a body's disc (the engine's PlanetScan.GateElements).</summary>
        public const double SensorGateElements = 100;

        /// <summary>
        /// The first-scan line (docs/plans/sensor-rework.md): "Sensor-scanned: body type, …" once done, else
        /// "Needs a sensor scan: best n = 12 of 100 resolution elements, quality 80 %" so the player knows how close a
        /// ship with a passive sensor must come. Empty for a body that cannot be surveyed.
        /// </summary>
        public static string SensorScanText(GeoSurveyView? view)
        {
            if (view == null)
                return "";
            if (view.SensorScanned)
                return "Sensor-scanned" + (view.SensorKnown.Length > 0 ? ": " + view.SensorKnown : "");
            string best = view.SensorElements > 0
                ? string.Format(CultureInfo.InvariantCulture, "best n = {0:0.#} of {1:0} resolution elements, quality {2:0} %", view.SensorElements, SensorGateElements, view.SensorQuality * 100)
                : "no sensor has resolved it yet";
            return "Needs a sensor scan: " + best + ". Bring a ship with a passive sensor close enough to resolve its disc.";
        }

        // ---- ship orders ---------------------------------------------------------------

        /// <summary>True while a ship can still raise this body's level (below the faction's cap).</summary>
        public static bool NeedsShipSurvey(GeoSurveyView? view)
            => view != null && EffectiveLevel(view) < ShipCap(view);

        /// <summary>True once the body has reached everything a ship can do with today's tech.</summary>
        public static bool DoneAtShipCap(GeoSurveyView? view)
            => view != null && EffectiveLevel(view) >= ShipCap(view);

        /// <summary>Done at the cap, but a better survey tech would unlock another stage.</summary>
        public static bool IsCappedBelowCrust(GeoSurveyView? view)
            => DoneAtShipCap(view) && EffectiveLevel(view) < CrustLevel;

        /// <summary>The stage a ship works on next: "Surface" or "Crust"; empty when nothing remains.</summary>
        public static string NextStageName(GeoSurveyView? view)
            => view == null || EffectiveLevel(view) >= CrustLevel ? "" : LevelName(EffectiveLevel(view) + 1);

        /// <summary>
        /// A one-line note for the survey order picker when some listed body has reached the
        /// faction's ship scanner cap below crust (Surface Surveyor only, before Crust Survey
        /// is researched). Null when there is nothing to explain. This is not a mixed-fleet
        /// assignment rule: a body already at Surface is not finished if a Crust Surveyor
        /// can still raise it.
        /// </summary>
        public static string? TierNote(IEnumerable<GeoSurveyView?> bodies)
        {
            if (bodies.Any(IsCappedBelowCrust))
                return "Ships here can only take a body to Surface level. Research Crust Survey and fit a Crust Surveyor for the next stage; bodies already at Surface still need a Crust Surveyor.";
            return null;
        }

        // ---- summary text --------------------------------------------------------------

        /// <summary>Short status for a body card or table: what has been done and what is under way.</summary>
        public static string Summary(GeoSurveyView? view)
        {
            if (view == null) return "Not surveyable";
            int level = EffectiveLevel(view);
            string stagePart = StageProgressText(view);
            string layers = CompletedLayersText(view);
            string text = level switch
            {
                <= 0 => stagePart.Length > 0 ? "In progress " + stagePart : "Not started",
                _ => LevelName(level) + (layers.Length > 0 ? " + " + layers : ""),
            };
            if (level >= ReconLevel && level < CrustLevel)
            {
                if (stagePart.Length > 0 && NeedsShipSurvey(view)) text += ", crust " + stagePart;
                else if (IsCappedBelowCrust(view)) text += " (ship tier cap)";
            }
            return text;
        }

        public static SurveyTone SummaryTone(GeoSurveyView? view)
        {
            if (view == null) return SurveyTone.Neutral;
            int level = EffectiveLevel(view);
            if (level >= CrustLevel) return SurveyTone.Good;
            if (level >= ReconLevel || view.HasSurveyStarted) return SurveyTone.Ok;
            return SurveyTone.Bad;
        }

        /// <summary>"40%" for the current ship stage, or empty when no stage is under way.</summary>
        public static string StageProgressText(GeoSurveyView? view)
        {
            if (view == null || !view.HasSurveyStarted || view.PercentComplete <= 0) return "";
            if (EffectiveLevel(view) >= CrustLevel) return "";
            return Percent(view.PercentComplete);
        }

        /// <summary>Compact cell for the system table: "-", "Su", "Su 40%", "C", "C+M+S", "Surveyable".</summary>
        public static string Badge(GeoSurveyView? view)
        {
            if (view == null) return "";
            int level = EffectiveLevel(view);
            string stage = StageProgressText(view);
            if (level <= 0) return stage.Length > 0 ? "- " + stage : "Surveyable";
            string text = level >= CrustLevel ? "C" : "Su";
            var done = Layers(view).Where(l => l.IsComplete).Select(l => l.Layer).ToList();
            if (done.Contains(DepositLayer.Mantle)) text += "+M";
            if (done.Contains(DepositLayer.Seabed)) text += "+S";
            if (level < CrustLevel && stage.Length > 0 && NeedsShipSurvey(view)) text += " " + stage;
            else if (IsCappedBelowCrust(view)) text += " (cap)";
            return text;
        }

        /// <summary>The hover text behind <see cref="Badge"/>: level, ship cap and every layer.</summary>
        public static string Tooltip(GeoSurveyView? view)
        {
            if (view == null) return "This body cannot be surveyed.";
            var lines = new List<string>
            {
                "Geological survey: " + LevelName(EffectiveLevel(view)),
                "Best survey scanner you can field: " + LevelName(ShipCap(view)) + (ShipCap(view) >= CrustLevel ? " (needs a Crust Surveyor)" : " (Surface Surveyor)"),
            };
            if (EffectiveLevel(view) < ReconLevel)
                lines.Add(SensorScanText(view));
            foreach (var row in LayerRows(view))
                lines.Add(row.Name + ": " + row.State);
            if (IsCappedBelowCrust(view))
                lines.Add("Research Crust Survey and fit a Crust Surveyor to take this body further with ships.");
            return string.Join("\n", lines);
        }

        /// <summary>0..1 fill for the survey bar: half per ship stage, crust being the second half.</summary>
        public static float OverallFill(GeoSurveyView? view)
        {
            if (view == null) return 0f;
            int level = EffectiveLevel(view);
            if (level >= CrustLevel) return 1f;
            double stage = view.HasSurveyStarted && view.PointsRequired > 0
                ? Math.Clamp(view.PercentComplete / 100.0, 0, 1)
                : 0;
            if (!NeedsShipSurvey(view)) stage = 0;
            return (float)((level + stage) / CrustLevel);
        }

        // ---- layers --------------------------------------------------------------------

        public static string LayerTitle(DepositLayer layer) => layer switch
        {
            DepositLayer.Mantle => "Mantle",
            DepositLayer.Seabed => "Seabed",
            _ => "Crust",
        };

        private static IReadOnlyList<GeoSurveyLayerView> Layers(GeoSurveyView? view)
            => view?.Layers ?? Array.Empty<GeoSurveyLayerView>();

        private static GeoSurveyLayerView? LayerOf(GeoSurveyView? view, DepositLayer layer)
            => Layers(view).FirstOrDefault(l => l.Layer == layer);

        /// <summary>Does the body have this layer at all? Crust always; mantle and seabed only when listed.</summary>
        public static bool LayerExists(GeoSurveyView? view, DepositLayer layer)
            => layer == DepositLayer.Crust || LayerOf(view, layer) != null;

        /// <summary>Is the faction's survey of this layer finished?</summary>
        public static bool LayerKnown(GeoSurveyView? view, DepositLayer layer)
            => layer == DepositLayer.Crust ? HasCrust(view) : LayerOf(view, layer)?.IsComplete == true;

        /// <summary>Crust, then mantle and seabed. A layer the body lacks reads "No mantle" / "No ocean".</summary>
        public static IReadOnlyList<SurveyLayerRow> LayerRows(GeoSurveyView? view)
        {
            var rows = new List<SurveyLayerRow> { CrustRow(view) };
            rows.Add(FacilityLayerRow(view, DepositLayer.Mantle, "No mantle"));
            rows.Add(FacilityLayerRow(view, DepositLayer.Seabed, "No ocean"));
            return rows;
        }

        private static SurveyLayerRow CrustRow(GeoSurveyView? view)
        {
            int level = EffectiveLevel(view);
            string stage = StageProgressText(view);
            if (level >= CrustLevel)
                return new SurveyLayerRow(DepositLayer.Crust, "Crust", "Surveyed", SurveyTone.Good, true, true);
            if (level == ReconLevel)
            {
                string state = "Surface done";
                if (IsCappedBelowCrust(view)) state += "; needs Crust Survey tech and a Crust Surveyor";
                else if (stage.Length > 0) state += "; crust " + stage;
                else state += "; crust not started";
                return new SurveyLayerRow(DepositLayer.Crust, "Crust", state, SurveyTone.Ok, true, false);
            }
            return stage.Length > 0
                ? new SurveyLayerRow(DepositLayer.Crust, "Crust", "Surface " + stage, SurveyTone.Ok, true, false)
                : new SurveyLayerRow(DepositLayer.Crust, "Crust", "Not surveyed", SurveyTone.Bad, true, false);
        }

        private static SurveyLayerRow FacilityLayerRow(GeoSurveyView? view, DepositLayer layer, string absent)
        {
            string name = LayerTitle(layer);
            var info = LayerOf(view, layer);
            if (info == null)
                return new SurveyLayerRow(layer, name, absent, SurveyTone.Neutral, false, false);
            if (info.IsComplete)
                return new SurveyLayerRow(layer, name, "Surveyed", SurveyTone.Good, true, true);
            if (info.HasStarted && info.PercentComplete > 0)
                return new SurveyLayerRow(layer, name, Percent(info.PercentComplete) + " surveyed", SurveyTone.Ok, true, false);
            return new SurveyLayerRow(layer, name, LockedNote, SurveyTone.Bad, true, false);
        }

        private static string CompletedLayersText(GeoSurveyView view)
        {
            var names = new List<string>();
            if (LayerOf(view, DepositLayer.Mantle)?.IsComplete == true) names.Add("Mantle");
            if (LayerOf(view, DepositLayer.Seabed)?.IsComplete == true) names.Add("Seabed");
            return string.Join(" + ", names);
        }

        private static string Percent(double value)
            => Math.Clamp(value, 0, 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        // ---- deposits ------------------------------------------------------------------

        private static readonly DepositLayer[] LayerOrder = { DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed };

        /// <summary>
        /// Splits a body's deposit rows by layer. Mantle and seabed rows only exist once surveyed, so a
        /// layer the body has with no rows reads Locked until its survey completes.
        /// </summary>
        public static IReadOnlyList<DepositGroup<MineralDepositRow>> GroupDeposits(
            IEnumerable<MineralDepositRow>? deposits, GeoSurveyView? geo)
        {
            var all = (deposits ?? Enumerable.Empty<MineralDepositRow>()).ToList();
            return GroupByLayer(all, r => r.Layer, r => r.Name, geo);
        }

        /// <summary>The colony mining rows split the same way as <see cref="GroupDeposits"/>.</summary>
        public static IReadOnlyList<DepositGroup<MineralMiningRow>> GroupMining(
            IEnumerable<MineralMiningRow>? rows, GeoSurveyView? geo)
        {
            var all = (rows ?? Enumerable.Empty<MineralMiningRow>()).ToList();
            return GroupByLayer(all, r => r.Layer, r => r.Name, geo);
        }

        private static IReadOnlyList<DepositGroup<T>> GroupByLayer<T>(
            List<T> all, Func<T, DepositLayer> layerOf, Func<T, string> nameOf, GeoSurveyView? geo)
        {
            var groups = new List<DepositGroup<T>>(3);
            foreach (var layer in LayerOrder)
            {
                var rows = all.Where(r => layerOf(r) == layer).OrderBy(nameOf, StringComparer.OrdinalIgnoreCase).ToList();
                bool exists = layer == DepositLayer.Crust || LayerExists(geo, layer) || rows.Count > 0;
                bool locked = rows.Count == 0 && exists && !LayerKnown(geo, layer);
                string note = "";
                if (rows.Count == 0)
                {
                    if (!exists)
                        note = layer == DepositLayer.Seabed ? "No ocean" : "No mantle";
                    else if (locked)
                        note = layer == DepositLayer.Crust
                            ? (HasRecon(geo) ? "No minerals detected" : "Not surveyed")
                            : LockedNote;
                    else
                        note = "No minerals found";
                    // A crust that has a surface survey but no rows is empty, not locked.
                    if (layer == DepositLayer.Crust && HasRecon(geo)) locked = false;
                }
                groups.Add(new DepositGroup<T>(layer, LayerTitle(layer), exists, locked, note, rows));
            }
            return groups;
        }

        public static string AmountText(MineralDepositRow deposit)
        {
            string amount = deposit.Amount.ToString("N0", CultureInfo.InvariantCulture);
            return deposit.Access switch
            {
                DepositAccess.None => "Unknown",
                DepositAccess.Partial => "~" + amount,
                _ => amount,
            };
        }

        /// <summary>Amount a colony can still mine; "Not surveyed" when the survey data cannot resolve it.</summary>
        public static string AvailableToMineText(MineralMiningRow row)
            => row.AvailableToMine is { } amount ? amount.ToString("N0", CultureInfo.InvariantCulture) : "Not surveyed";
    }
}
