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
    /// <summary>The Bodies page (every body you know, as tiles by survey) and a body's own page (survey steps, deposits, actions).</summary>
    public partial class MiningPanel
    {
        enum Show { All, Unsurveyed, Deposits, Yours }

        Show _show = Show.All;
        string _filter = "";

        // ---- Bodies ----------------------------------------------------------------------------------------------------

        private bool Shows(Site site, Show show)
        {
            string filter = _filter.Trim();
            if (filter.Length > 0 && !site.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                && !site.ColonyName.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                return false;
            return show switch
            {
                Show.Unsurveyed => site.Survey != null && !GeoSurveyUi.HasCrust(site.Survey),
                Show.Deposits => site.KnowsDeposits,
                Show.Yours => site.Colony != null,
                _ => true,
            };
        }

        private void BodiesPage(List<Site> sites, List<Surveyor> surveyors, IClientGalaxy galaxy)
        {
            // Search, then a chip per view with its count.
            ImGui.PushFont(Styles.MediumFont, Kit.BodyPx);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, 6));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.SetNextItemWidth(Math.Min(240, ImGui.GetContentRegionAvail().X));
            ImGui.InputTextWithHint("##mining-filter", "Find a body or colony", ref _filter, 64);
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(3);
            ImGui.PopFont();
            foreach (var (show, label, tip) in new[]
                     {
                         (Show.All, "All", "Every body you know of that can hold minerals."),
                         (Show.Unsurveyed, "Needs a survey", "Bodies whose crust is not surveyed yet: amounts are unknown or approximate."),
                         (Show.Deposits, "Deposits known", "Bodies with at least one mineral known."),
                         (Show.Yours, "Your colonies", "Bodies with a colony of yours on them."),
                     })
            {
                ImGui.SameLine(0, 8);
                if (Kit.Chip($"{label}##show-{show}", _show == show, sites.Count(s => Shows(s, show))))
                    _show = show;
                Kit.Tip(tip);
            }

            if (surveyors.Count == 0 && sites.Any(s => GeoSurveyUi.NeedsShipSurvey(s.Survey)))
                Kit.Callout("no-surveyors", Kit.Glyph.Scan, Kit.Warning, "You have no ship that can survey",
                    "A geo survey needs a ship with a Surface Surveyor (or a Crust Surveyor, after Crust Survey). Design one, then build it on a shipyard.",
                    null);

            var shown = sites.Where(s => Shows(s, _show)).ToList();
            if (shown.Count == 0)
            {
                Kit.Empty("bodies-none", Kit.Glyph.Globe, "No body matches",
                    _filter.Trim().Length > 0 ? "Nothing here by that name." : "Nothing in this view.", height: 110);
                return;
            }

            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 290));
            float tileW = (avail - (columns - 1) * 10) / columns;
            foreach (var system in shown.GroupBy(s => s.SystemId))
            {
                var list = system.OrderByDescending(s => s.Colony != null).ThenBy(s => SurveyRank(s.Survey)).ThenBy(s => KindRank(s.Body.Kind))
                    .ThenBy(s => s.Name, StringComparer.CurrentCulture).ToList();
                var worlds = list.Where(s => s.IsMajor).ToList();
                var small = list.Where(s => !s.IsMajor).ToList();
                Kit.Eyebrow($"{list[0].SystemName} · {worlds.Count} world{(worlds.Count == 1 ? "" : "s")}" + (small.Count > 0 ? $" · {small.Count} small bodies" : ""));
                for (int i = 0; i < worlds.Count; i++)
                {
                    if (i % columns != 0) ImGui.SameLine(0, 10);
                    BodyTile(worlds[i], surveyors, galaxy, tileW);
                }
                if (small.Count > 0)
                    SmallBodies(system.Key, small, surveyors, galaxy);
            }
        }

        readonly HashSet<string> _allSmall = new();

        /// <summary>
        /// Asteroids and comets of one system: too many for tiles, so a card with their survey counts, the ones worth a look
        /// (yours, deposits known, a survey under way) as rows, and the rest behind "List all".
        /// </summary>
        private void SmallBodies(string systemId, List<Site> small, List<Surveyor> surveyors, IClientGalaxy galaxy)
        {
            if (!Kit.BeginCard("small-" + systemId))
            {
                Kit.EndCard();
                return;
            }
            int asteroids = small.Count(s => s.Body.Kind == BodyKind.Asteroid);
            int comets = small.Count - asteroids;
            Kit.IconTile(Kit.Glyph.Grid, Kit.Muted, 36);
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            Kit.Title("Asteroids and comets");
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            int crust = small.Count(s => GeoSurveyUi.HasCrust(s.Survey));
            int surface = small.Count(s => GeoSurveyUi.HasRecon(s.Survey) && !GeoSurveyUi.HasCrust(s.Survey));
            int known = small.Count(s => s.KnowsDeposits);
            Kit.Small($"{asteroids:N0} asteroid{(asteroids == 1 ? "" : "s")}" + (comets > 0 ? $", {comets:N0} comet{(comets == 1 ? "" : "s")}" : "")
                      + $" · {crust:N0} crust surveyed · {surface:N0} surface only · {known:N0} with deposits known");
            ImGui.EndGroup();
            bool all = _allSmall.Contains(systemId);
            float bw = Kit.Measure(all ? "Show fewer" : "List all", Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine(ImGui.GetWindowWidth() - bw - 16);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3);
            if (Kit.Button((all ? "Show fewer" : "List all") + "##small-all-" + systemId, Kit.Tone.Ghost, all ? Kit.Glyph.Up : Kit.Glyph.Down))
            {
                if (all) _allSmall.Remove(systemId);
                else _allSmall.Add(systemId);
            }
            if (TutorialHighlight.On)
                TutorialHighlight.Item("mining-small-all");
            Kit.Tip(all ? "Only the ones with something to show." : $"Every one of the {small.Count:N0}, by survey state.");

            var rows = all ? small : small.Where(s => s.Colony != null || s.KnowsDeposits || GeoSurveyUi.StageProgressText(s.Survey).Length > 0).ToList();
            if (rows.Count == 0)
            {
                Kit.Small("None is surveyed or mined yet. List all to send a surveyor to one.", Kit.Faint);
                Kit.EndCard();
                return;
            }
            ImGui.Dummy(new Vector2(0, 0));
            var flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY;
            float rowH = 34;
            float height = Math.Min(rows.Count, 10) * rowH + 30;
            ImGui.PushStyleColor(ImGuiCol.TableRowBg, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, Kit.Alpha(Kit.Sunken, 0.6f));
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 4));
            if (ImGui.BeginTable("##small-table-" + systemId, 4, flags, new Vector2(0, height)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Body", ImGuiTableColumnFlags.None, 0.24f);
                ImGui.TableSetupColumn("Survey", ImGuiTableColumnFlags.None, 0.24f);
                ImGui.TableSetupColumn("Minerals", ImGuiTableColumnFlags.None, 0.36f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0.16f);
                ImGui.TableNextRow();
                HeaderCell("Body", "Click a name for its page.");
                HeaderCell("Survey", "How far your survey of it has come.");
                HeaderCell("Minerals", "The largest deposits known.");
                ImGui.TableNextColumn();
                unsafe
                {
                    var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
                    clipper.Begin(rows.Count, rowH);
                    while (clipper.Step())
                    {
                        for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            SmallRow(rows[i], surveyors, galaxy, rowH);
                    }
                    clipper.End();
                    clipper.Destroy();
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
            Kit.EndCard();
        }

        private void SmallRow(Site site, List<Surveyor> surveyors, IClientGalaxy galaxy, float rowH)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
            var tone = ToneColour(GeoSurveyUi.SummaryTone(site.Survey));
            Kit.Dot(tone, 3.5f);
            ImGui.SameLine(0, 6);
            ImGui.PushStyleColor(ImGuiCol.Text, site.Colony != null ? Kit.Accent : Kit.Text);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
            if (ImGui.Selectable($"{site.Name}##small-{site.Body.Id}", false))
                GoBody(site);
            ImGui.PopStyleColor(2);
            Kit.Tip($"{KindText(site.Body.Kind)}" + (site.Colony != null ? $" with your colony {site.ColonyName}" : "") + ". Open its page.");
            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5);
            Kit.Small(site.Survey == null ? "cannot be surveyed" : GeoSurveyUi.Summary(site.Survey), tone);
            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5);
            string minerals = TopMinerals(site, 3);
            Kit.Small(minerals.Length > 0 ? minerals : GeoSurveyUi.HasRecon(site.Survey) ? "none found" : "unknown", minerals.Length > 0 ? Kit.Text : Kit.Faint);
            ImGui.TableNextColumn();
            if (site.Mining is { NumberOfMines: > 0 } m)
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5);
                Kit.Small($"{m.NumberOfMines:N0} mines", Kit.Success);
            }
            else if (GeoSurveyUi.NeedsShipSurvey(site.Survey))
                SurveyButton(site, surveyors, small: true);
        }

        static int KindRank(BodyKind kind) => kind switch
        {
            BodyKind.Planet => 0,
            BodyKind.DwarfPlanet => 1,
            BodyKind.Moon => 2,
            _ => 3,
        };

        /// <summary>Survey order for tiles: bodies under way, then surface-only, then untouched, then done.</summary>
        static int SurveyRank(GeoSurveyView? v)
        {
            if (v == null) return 4;
            if (GeoSurveyUi.HasCrust(v)) return 3;
            if (GeoSurveyUi.StageProgressText(v).Length > 0) return 0;
            return GeoSurveyUi.HasRecon(v) ? 1 : 2;
        }

        static string TopMinerals(Site site, int count)
        {
            var rows = site.Deposits?.Deposits.Where(d => d.Access != DepositAccess.None).OrderByDescending(d => d.Amount).Take(count).ToList();
            if (rows == null || rows.Count == 0)
                return "";
            return string.Join(" · ", rows.Select(d => $"{d.Name} {(d.Access == DepositAccess.Partial ? "~" : "")}{Mass(d.Amount)}"));
        }

        private void BodyTile(Site site, List<Surveyor> surveyors, IClientGalaxy galaxy, float width)
        {
            var size = new Vector2(width, 134);
            var tone = ToneColour(GeoSurveyUi.SummaryTone(site.Survey));
            bool clicked = Kit.BeginTile("##body-" + site.Body.Id, size, out var min, out _, accent: site.Colony != null ? Kit.Accent : null);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("mining-body", site.Body.Id);
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(min + new Vector2(30, 30), 16, Kit.U32(Kit.Alpha(tone, 0.16f)));
            Kit.DrawGlyph(dl, Kit.Glyph.Globe, min + new Vector2(30, 30), 16, Kit.U32(tone));
            Kit.TextFit(min + new Vector2(56, 13), site.Name, width - 70, Kit.Text, Kit.BodyPx + 1);
            string sub = KindText(site.Body.Kind) + (site.Colony != null ? " · your colony " + site.ColonyName : "");
            Kit.TextFit(min + new Vector2(56, 32), sub, width - 70, site.Colony != null ? Kit.Accent : Kit.Faint, Kit.SmallPx);

            // The survey as a word beside a bar (half per ship stage), then what is known of its minerals.
            string summary = site.Survey == null ? "cannot be surveyed" : GeoSurveyUi.Summary(site.Survey);
            float barW = MathF.Min(90, width * 0.3f);
            Kit.TextFit(min + new Vector2(16, 56), summary, width - barW - 44, tone == Kit.Faint ? Kit.Muted : tone, Kit.SmallPx);
            Kit.DrawBar(dl, min + new Vector2(width - barW - 16, 61), new Vector2(barW, 5), GeoSurveyUi.OverallFill(site.Survey), tone);
            string minerals = TopMinerals(site, 3);
            if (minerals.Length > 0)
                Kit.TextFit(min + new Vector2(16, 75), minerals, width - 32, Kit.Text, Kit.SmallPx);

            // The footer: what is happening, or the one action that moves the survey on.
            float y = size.Y - 38;
            if (site.Mining is { NumberOfMines: > 0 } m)
                Kit.TextAt(min + new Vector2(16, y + 7), $"{m.NumberOfMines:N0} mines · {Mass(Dug(m))} a year", Kit.Success, Kit.SmallPx);
            else if (GeoSurveyUi.NeedsShipSurvey(site.Survey))
            {
                ImGui.SetCursorScreenPos(min + new Vector2(16, y));
                SurveyButton(site, surveyors, small: true);
                if (BuyChartButton(site, galaxy, small: true, sameLine: true))
                    clicked = false;
            }
            else if (site.Survey != null && !GeoSurveyUi.HasCrust(site.Survey))
                Kit.TextAt(min + new Vector2(16, y + 7), "needs Crust Survey for the next stage", Kit.Faint, Kit.SmallPx);
            else if (site.KnowsDeposits)
                Kit.TextAt(min + new Vector2(16, y + 7), "surveyed · no colony mines it", Kit.Faint, Kit.SmallPx);
            Kit.EndTile(min, size);
            if (clicked && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId))
                GoBody(site);
        }

        // ---- Survey actions --------------------------------------------------------------------------------------------

        /// <summary>"Survey" with a menu of your surveyor ships, those in the body's system first. Sends GeoSurveyCommand.</summary>
        private void SurveyButton(Site site, List<Surveyor> surveyors, bool small)
        {
            string popup = "##survey-with-" + site.Body.Id;
            bool any = surveyors.Count > 0;
            bool pressed = small
                ? Kit.Button($"Survey##survey-{site.Body.Id}", Kit.Tone.Secondary, Kit.Glyph.Scan, 0, 28, any, Kit.SmallPx + 1)
                : Kit.Button($"Survey with a ship##survey-{site.Body.Id}", Kit.Tone.Primary, Kit.Glyph.Scan, enabled: any);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("mining-survey", site.Body.Id);
            Kit.Tip(any
                ? $"Send a ship with a geo surveyor to {site.Name}. It works on the {GeoSurveyUi.NextStageName(site.Survey).ToLowerInvariant()} stage."
                : "You have no ship with a geo surveyor.");
            if (pressed)
                ImGui.OpenPopup(popup);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            if (ImGui.BeginPopup(popup))
            {
                Kit.Small($"SURVEY {site.Name.ToUpperInvariant()} WITH", Kit.Faint);
                foreach (var s in surveyors.OrderByDescending(s => s.Ship.SystemId == site.SystemId).ThenBy(s => s.Ship.Orders.Count).ThenBy(s => s.Ship.Name))
                {
                    bool here = s.Ship.SystemId == site.SystemId;
                    string where = here ? (s.Ship.Orders.Count == 0 ? "idle" : $"{s.Ship.Orders.Count} order(s) queued") : "in another system";
                    ImGui.BeginDisabled(!here);
                    if (ImGui.Selectable($"{s.Ship.Name}   ·   {where}##surveyor-{s.Ship.Id}", false, ImGuiSelectableFlags.None, new Vector2(300, 0)))
                    {
                        _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new GeoSurveyCommand(s.Ship.Id, site.Body.Id)));
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndDisabled();
                    if (!here)
                        Kit.Tip("A geo survey order works in the ship's own system. Move it to " + site.SystemName + " first.");
                    else if (s.Ship.Orders.Count > 0)
                        Kit.Tip("The survey is added after the orders it already has.");
                }
                ImGui.EndPopup();
            }
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }

        /// <summary>"Buy chart" when another office sells this body's geo survey and yours is not complete. True when drawn.</summary>
        private bool BuyChartButton(Site site, IClientGalaxy galaxy, bool small, bool sameLine)
        {
            if (GeoSurveyUi.HasCrust(site.Survey) || !IntelDisplay.TryBest(galaxy.GetSystem(site.SystemId), site.Body.Id, IntelKind.Geo, out var offer) || offer.Owned)
                return false;
            if (sameLine)
                ImGui.SameLine(0, 8);
            string ask = offer.Ask.ToString("N0", CultureInfo.InvariantCulture);
            bool pressed = small
                ? Kit.Button($"Buy chart · {ask}##chart-{site.Body.Id}", Kit.Tone.Ghost, Kit.Glyph.Box, 0, 28, px: Kit.SmallPx + 1)
                : Kit.Button($"Buy the geo chart · {ask}##chart-{site.Body.Id}", Kit.Tone.Secondary, Kit.Glyph.Box);
            Kit.Tip($"{offer.SellerName} sells its survey of {site.Name} for {ask}. Buying it gives you their survey at once.");
            if (pressed)
                _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new BuyIntelCommand(offer.ColonyId, offer.Subject, IntelKind.Geo)));
            return true;
        }

        // ---- A body ---------------------------------------------------------------------------------------------------

        private void BodyPage(Site site, List<Surveyor> surveyors, IClientGalaxy galaxy)
        {
            var tone = ToneColour(GeoSurveyUi.SummaryTone(site.Survey));
            Kit.IconTile(Kit.Glyph.Globe, tone, 48);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title(site.Name, Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"{KindText(site.Body.Kind)} in {site.SystemName}" + (site.Colony != null ? $" · your colony {site.ColonyName}" : " · no colony of yours"));
            ImGui.EndGroup();
            float mapW = Kit.Measure("Show on map", Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine(ImGui.GetWindowWidth() - mapW - 16);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 8);
            if (Kit.Button("Show on map##mining-map", Kit.Tone.Ghost, Kit.Glyph.ChevronRight))
                Navigation.Focus(site.Body.Id, site.SystemId);
            Kit.Tip("Centre the system map on " + site.Name + " and open its card.");

            SurveySection(site, surveyors, galaxy);

            if (site.Mining != null)
            {
                Kit.Eyebrow("Your mining here");
                ColonyCard(site, galaxy, compact: false, onBodyPage: true);
            }
            else
            {
                Kit.Eyebrow("Deposits");
                DepositsCard(site);
            }
        }

        /// <summary>A body's survey: its steps as tiles, and the actions that move it on. On the Mines page and the body's own.</summary>
        private void SurveySection(Site site, List<Surveyor> surveyors, IClientGalaxy galaxy)
        {
            Kit.Eyebrow("Survey");
            SurveySteps(site);
            if (site.Survey == null)
                return;
            bool needsShip = GeoSurveyUi.NeedsShipSurvey(site.Survey);
            if (needsShip)
                SurveyButton(site, surveyors, small: false);
            BuyChartButton(site, galaxy, small: false, sameLine: needsShip);
            if (GeoSurveyUi.IsCappedBelowCrust(site.Survey))
                Kit.Wrapped("Your ships can only take bodies to Surface. Research Crust Survey and fit a Crust Surveyor for exact amounts.", Kit.Warning, Kit.SmallPx);
        }

        /// <summary>One tile per survey step: sensor scan, surface, crust, then mantle and seabed when the body has them.</summary>
        private static void SurveySteps(Site site)
        {
            var v = site.Survey;
            if (v == null)
            {
                Kit.Small("This body cannot be geo-surveyed.", Kit.Faint);
                return;
            }
            int level = GeoSurveyUi.EffectiveLevel(v);
            double stage = v.HasSurveyStarted && GeoSurveyUi.NeedsShipSurvey(v) ? Math.Clamp(v.PercentComplete / 100.0, 0, 1) : 0;
            var steps = new List<(string Name, float Fill, bool Done, bool Blocked, string State, string How)>
            {
                ("Sensor scan", v.SensorScanned || level >= 1 ? 1f : (float)Math.Clamp(v.SensorElements / GeoSurveyUi.SensorGateElements, 0, 0.99),
                    v.SensorScanned || level >= 1, false,
                    v.SensorScanned || level >= 1 ? "done" : $"{v.SensorElements:0} of {GeoSurveyUi.SensorGateElements:0} elements",
                    "a ship's passive sensor"),
                ("Surface", level >= 1 ? 1f : (float)stage, level >= 1, false,
                    level >= 1 ? "done: rough amounts" : stage > 0 ? $"{stage * 100:0}% surveyed" : "not started",
                    "a Surface Surveyor ship"),
                ("Crust", level >= 2 ? 1f : level == 1 ? (float)stage : 0f, level >= 2, GeoSurveyUi.IsCappedBelowCrust(v),
                    level >= 2 ? "done: exact amounts" : GeoSurveyUi.IsCappedBelowCrust(v) ? "needs Crust Survey" : level == 1 && stage > 0 ? $"{stage * 100:0}% surveyed" : "after the surface",
                    "a Crust Surveyor ship"),
            };
            foreach (var layer in v.Layers ?? Array.Empty<GeoSurveyLayerView>())
                steps.Add((GeoSurveyUi.LayerTitle(layer.Layer), layer.IsComplete ? 1f : (float)(layer.PercentComplete / 100.0), layer.IsComplete, !layer.HasStarted,
                    layer.IsComplete ? "done" : layer.HasStarted ? $"{layer.PercentComplete:0}% surveyed" : "locked",
                    "a survey station here"));

            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Min(steps.Count, Math.Max(2, (int)((avail + 10) / 170)));
            // Even rows: four steps where three fit are two and two, not three and one.
            columns = (steps.Count + (steps.Count - 1) / columns) / ((steps.Count - 1) / columns + 1);
            float w = (avail - (columns - 1) * 10) / columns;
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                var size = new Vector2(w, 80);
                Kit.BeginTile($"##step-{i}", size, out var min, out _, fill: s.Done ? Vector4.Lerp(Kit.Surface, Kit.Success, 0.05f) : Kit.Surface);
                var dl = ImGui.GetWindowDrawList();
                var colour = s.Done ? Kit.Success : s.Blocked ? Kit.Warning : s.Fill > 0 ? Kit.Accent : Kit.Faint;
                var c = min + new Vector2(28, 28);
                if (s.Done)
                {
                    dl.AddCircleFilled(c, 13, Kit.U32(Kit.Alpha(Kit.Success, 0.2f)));
                    Kit.DrawGlyph(dl, Kit.Glyph.Check, c, 14, Kit.U32(Kit.Success));
                }
                else
                    Kit.DrawRing(dl, c, s.Fill, 14, 3, colour, (i + 1).ToString(CultureInfo.InvariantCulture));
                Kit.TextFit(min + new Vector2(52, 14), s.Name, w - 60, Kit.Text, Kit.BodyPx);
                Kit.TextFit(min + new Vector2(52, 33), s.State, w - 60, colour, Kit.SmallPx);
                Kit.TextFit(min + new Vector2(14, 56), "by " + s.How, w - 24, Kit.Muted, Kit.SmallPx);
                Kit.EndTile(min, size);
                Kit.Tip(s.Name + ": " + s.State + ". Done by " + s.How + ".");
            }
        }

        /// <summary>A body without a colony of yours: its deposits by layer, amount and accessibility.</summary>
        private static void DepositsCard(Site site)
        {
            if (!Kit.BeginCard("deposits-" + site.Body.Id))
            {
                Kit.EndCard();
                return;
            }
            if (GeoSurveyUi.MineralsArePartial(site.Survey))
                Kit.Small("Surface survey only: amounts are approximate (~). A crust survey gives exact figures.", Kit.Warning);
            var groups = GeoSurveyUi.GroupDeposits(site.Deposits?.Deposits, site.Survey).Where(g => g.Exists).ToList();
            if (groups.All(g => g.Rows.Count == 0))
            {
                Kit.Small(GeoSurveyUi.HasRecon(site.Survey) ? "No minerals found here." : "Nothing is known until the surface is surveyed.", Kit.Faint);
                Kit.EndCard();
                return;
            }
            double total = groups.SelectMany(g => g.Rows).Where(r => r.Access != DepositAccess.None).Sum(r => (double)r.Amount);
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 5));
            if (ImGui.BeginTable("##deposits-" + site.Body.Id, 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX))
            {
                ImGui.TableSetupColumn("Mineral", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.None, 0.45f);
                ImGui.TableSetupColumn("Accessibility", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableNextRow();
                HeaderCell("Mineral", "Each mineral known in the layers you have surveyed.");
                HeaderCell("Amount", "How much is in the ground. ~ marks a surface estimate.");
                HeaderCell("Accessibility", AccessHelp);
                foreach (var group in groups)
                {
                    if (groups.Count > 1)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        Kit.Small(group.Title.ToUpperInvariant() + (group.Rows.Count == 0 ? "  ·  " + LayerNote(group.Note) : ""), group.Locked ? Kit.Warning : Kit.Faint);
                    }
                    foreach (var row in group.Rows.OrderByDescending(r => r.Amount))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        Kit.Label(row.Name);
                        ImGui.TableNextColumn();
                        float barW = MathF.Max(40, ImGui.GetContentRegionAvail().X * 0.45f);
                        var p = ImGui.GetCursorScreenPos();
                        float lh = ImGui.GetTextLineHeight();
                        float share = total > 0 && row.Access != DepositAccess.None ? (float)(row.Amount / total) : 0;
                        Kit.DrawBar(ImGui.GetWindowDrawList(), p + new Vector2(0, lh * 0.5f - 3), new Vector2(barW, 6), share, Kit.Accent);
                        ImGui.Dummy(new Vector2(barW, lh));
                        ImGui.SameLine(0, 10);
                        Kit.Label(row.Access switch
                        {
                            DepositAccess.None => "unknown",
                            DepositAccess.Partial => "~" + Mass(row.Amount),
                            _ => Mass(row.Amount),
                        }, row.Access == DepositAccess.None ? Kit.Faint : Kit.Text);
                        Kit.Tip("The bar is its share of what is known here.");
                        ImGui.TableNextColumn();
                        Kit.Small($"{row.Accessibility:0.00} {Ease(row.Accessibility)}");
                        Kit.Tip(AccessHelp);
                    }
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
            Kit.Rule(6);
            Kit.Small("To mine here, found a colony on the body, then build mines on it in Production.", Kit.Faint);
            Kit.EndCard();
        }
    }
}
