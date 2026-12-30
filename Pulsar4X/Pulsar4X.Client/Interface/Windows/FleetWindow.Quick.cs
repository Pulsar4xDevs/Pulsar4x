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
    /// Orders in two clicks (docs/design/ui-fleet-window.md): the top of the Summary tab carries the common verbs. A verb opens a
    /// target list under it (search, planets with their moons indented, a hint beside each); a click on a target is the
    /// order, with the default trip. The Orders tab keeps the full editors (trip options, goods, trade, bootstrap, plots).
    /// </summary>
    public partial class FleetWindow
    {
        enum QuickVerb { MoveTo, Survey, Refuel, Jump }

        QuickVerb _quickVerb;
        string _quickSearch = "";
        bool _quickFocus;
        Vector2 _quickAnchor;
        QuickVerb? _quickPending;

        /// <summary>Open a verb's target list on the next frame (for the dev autotest).</summary>
        internal void OpenQuickMoveTo() => _quickPending = QuickVerb.MoveTo;

        /// <summary>The verbs row: one button each, greyed with the reason when the unit cannot take it; More orders opens the editors.</summary>
        private void QuickOrders(IClientGalaxy galaxy)
        {
            int? commanded = orderShip?.Id ?? selectedFleet?.Id;
            if (commanded == null)
                return;
            if (!Kit.BeginCard("fleet-verbs", padding: 12))
            {
                Kit.EndCard();
                return;
            }
            QuickVerbs(galaxy, commanded.Value);
            Kit.EndCard();
        }

        private void QuickVerbs(IClientGalaxy galaxy, int commanded)
        {
            if (orderShip is { Automated: true })
            {
                Kit.Small(CrewText.AutomatedNoOrders, Kit.Faint);
                return;
            }

            // An empty chair takes plotted moves only: Move to plots the trip; the goal orders open their plotted editors.
            bool helm = orderShip != null && !ShipHasCaptain(orderShip);
            bool geo = orderShip != null ? orderShip.CanGeoSurvey : selectedFleet?.CanGeoSurvey == true;
            bool grav = orderShip != null ? orderShip.CanGravSurvey : selectedFleet?.CanGravSurvey == true;
            bool mine = orderShip != null ? orderShip.CanMineAsteroids : selectedFleet?.CanMineAsteroids == true;
            string? jumpRefusal = orderShip != null ? JumpDriveGate.Refusal(orderShip)
                : selectedFleet != null ? JumpDriveGate.Refusal(selectedFleet) : null;
            string? goalRefusal = CrewRules.OrderRefusal(orderShip);

            Kit.Small(helm ? "Give an order · no captain, so moves are plotted" : "Give an order", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);

            if (VerbButton("Move to", Kit.Glyph.ChevronRight, null, helm ? "Plot a trip to a body. Without a captain the ship flies it as plotted and does not replan."
                    : "Choose a body; the trip is planned for the best window. Trip options are on the Orders tab."))
                OpenTargets(QuickVerb.MoveTo);
            if (geo || grav)
            {
                NextVerb("Survey");
                if (helm)
                {
                    if (VerbButton("Survey", Kit.Glyph.Scan, null, "Without a captain a survey is plotted where the ship is: opens the plotted survey."))
                    {
                        // Where it is now when there is something to survey there, else the list of bodies.
                        geoPlotList = CurrentGeoSurveySite(galaxy) == null;
                        OpenEditor(geo ? IssueOrderType.GeoSurvey : IssueOrderType.GravSurvey, plot: true);
                    }
                }
                else if (VerbButton("Survey", Kit.Glyph.Scan, goalRefusal, "Choose a body or a place to survey; the ship goes there and surveys it."))
                    OpenTargets(QuickVerb.Survey);
                if (selectedFleet != null && orderShip == null)
                {
                    NextVerb("Survey system");
                    if (VerbButton("Survey system", Kit.Glyph.Galaxy, goalRefusal, "Survey every planet, moon and anomaly here. The Flag Officer assigns the surveyors, "
                            + "their escorts and who holds at the jump point. Needs a Flag Bridge with System reach."))
                        SubmitFleetCommand(new SurveySystemCommand(selectedFleet.Id));
                }
            }
            NextVerb("Refuel at");
            if (helm)
            {
                if (VerbButton("Refuel", Kit.Glyph.Bolt, null, "Without a captain refuelling is plotted at a colony in range: opens the plotted refuel."))
                    OpenEditor(IssueOrderType.RefuelAt, plot: true);
            }
            else if (VerbButton("Refuel at", Kit.Glyph.Bolt, goalRefusal, "Choose a colony; the ship goes there and fills its tanks."))
                OpenTargets(QuickVerb.Refuel);
            if (orderShip?.CanJump == true || selectedFleet?.AnyShipCanJump == true)
            {
                NextVerb("Jump");
                if (VerbButton("Jump", Kit.Glyph.Galaxy, jumpRefusal ?? goalRefusal, "Choose a jump point; the ship goes there and jumps."))
                    OpenTargets(QuickVerb.Jump);
            }
            if (mine && !helm)
            {
                NextVerb("Mine");
                if (VerbButton("Mine", Kit.Glyph.Pick, goalRefusal, "Mine surveyed asteroids in this system and haul the ore to the nearest colony that takes it."))
                    SubmitFleetCommand(new MineAsteroidsCommand(commanded));
            }
            NextVerb("More orders");
            if (Kit.Button("More orders", Kit.Tone.Ghost, Kit.Glyph.Menu, height: 28, px: Kit.SmallPx + 1))
            {
                ordersLayout.Reset();
                _selectOrdersTab = true;
            }
            Kit.Tip("Trade, haul, passengers, move goods, bootstrap, wait, and every trip option: the Orders tab.");

            if (_quickPending is { } pending)
            {
                _quickPending = null;
                _quickAnchor = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 4);
                OpenTargets(pending);
            }
            TargetPopup(galaxy, commanded, helm);
        }

        /// <summary>The next verb goes on this line when it fits, else on a new one: a narrow panel cuts none of them.</summary>
        static void NextVerb(string label) => Kit.SameLineIfFits(Kit.Measure(label, Kit.SmallPx + 1).X + Kit.SmallPx + 1 + 6 + 26);

        bool VerbButton(string label, Kit.Glyph glyph, string? refusal, string tip)
        {
            bool clicked = Kit.Button(label + "##quick", Kit.Tone.Secondary, glyph, height: 28, enabled: refusal == null, px: Kit.SmallPx + 1);
            if (clicked)
                _quickAnchor = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 4);
            Kit.Tip(refusal ?? tip);
            return clicked;
        }

        void OpenTargets(QuickVerb verb)
        {
            _quickVerb = verb;
            _quickSearch = "";
            _quickFocus = true;
            ImGui.OpenPopup("##quick-targets");
        }

        /// <summary>The Orders tab with the verb's editor open, for what needs more than a target.</summary>
        void OpenEditor(IssueOrderType type, bool plot)
        {
            ordersLayout.Reset();
            Choose(type, plot);
            _selectOrdersTab = true;
        }

        static string VerbTitle(QuickVerb verb) => verb switch
        {
            QuickVerb.MoveTo => "Move to",
            QuickVerb.Survey => "Survey",
            QuickVerb.Refuel => "Refuel at",
            _ => "Jump through",
        };

        /// <summary>The verb's targets, searchable: a click gives the order and closes the list.</summary>
        private void TargetPopup(IClientGalaxy galaxy, int commanded, bool helm)
        {
            ImGui.SetNextWindowPos(_quickAnchor, ImGuiCond.Appearing);
            ImGui.SetNextWindowSizeConstraints(new Vector2(360, 0), new Vector2(460, 480));
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
            if (ImGui.BeginPopup("##quick-targets"))
            {
                var system = galaxy.GetSystem(SubjectSystemId() ?? "");
                Kit.Label(VerbTitle(_quickVerb), Kit.Text, Kit.BodyPx + 1);
                if (_quickFocus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _quickFocus = false;
                }
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##quick-search", "Type to search", ref _quickSearch, 64);
                if (system == null)
                    Kit.Small("The unit's system is not known yet.", Kit.Faint);
                else
                {
                    var rows = Targets(system, _quickVerb, _quickSearch);
                    if (rows.Count == 0)
                        Kit.Small(_quickSearch.Length > 0 ? "Nothing matches." : _quickVerb switch
                        {
                            QuickVerb.Survey => "Nothing left to survey in this system.",
                            QuickVerb.Refuel => "No colony here to refuel at.",
                            QuickVerb.Jump => "No known jump point in this system. A grav survey finds them.",
                            _ => "Nothing to go to.",
                        }, Kit.Faint);
                    int? previewShip = orderShip?.Id ?? selectedFleet?.FlagshipId;
                    float listH = MathF.Min(rows.Count * 30f + 4, 360f);
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                    if (rows.Count > 0 && ImGui.BeginChild("##quick-list", new Vector2(0, listH)))
                    {
                        foreach (var row in rows)
                        {
                            var p = ImGui.GetCursorScreenPos();
                            float w = ImGui.GetContentRegionAvail().X;
                            if (ImGui.Selectable($"##qt-{row.Entity.Id}-{row.Grav}", false, ImGuiSelectableFlags.None, new Vector2(w, 26)))
                            {
                                Issue(commanded, row, helm);
                                ImGui.CloseCurrentPopup();
                            }
                            string name = NameOf(row.Entity);
                            float indent = row.Depth * 16f;
                            string hint = _quickVerb == QuickVerb.MoveTo ? MoveHint(previewShip, row.Entity, system) ?? "" : row.Note;
                            float hw = Kit.Measure(hint, Kit.SmallPx).X;
                            Kit.TextFit(p + new Vector2(6 + indent, 5), name, w - hw - 24 - indent, row.Depth == 0 ? Kit.Text : Kit.Muted, Kit.BodyPx);
                            Kit.TextAt(p + new Vector2(w - hw - 6, 7), hint, Kit.Faint, Kit.SmallPx);
                        }
                    }
                    if (rows.Count > 0)
                        ImGui.EndChild();
                    ImGui.PopStyleColor();
                    if (_quickVerb == QuickVerb.MoveTo)
                        Kit.Small("Planned for the best window. Trip options: More orders.", Kit.Faint);
                }
                ImGui.EndPopup();
            }
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
        }

        sealed record QuickTarget(EntitySnapshot Entity, int Depth, bool Grav, string Note, double Order);

        /// <summary>The verb's targets in the unit's system, planets in order out from the star and each one's moons under it.
        /// Asteroids and comets show only when searched for, so a belt does not bury the list.</summary>
        private List<QuickTarget> Targets(IClientSystem system, QuickVerb verb, string search)
        {
            var entities = system.Entities.Where(e => e.Relation != OwnerRelation.Hostile).ToList();
            var stars = entities.Where(e => e.Kind == BodyKind.Star).ToList();
            bool geo = orderShip != null ? orderShip.CanGeoSurvey : selectedFleet?.CanGeoSurvey == true;
            bool grav = orderShip != null ? orderShip.CanGravSurvey : selectedFleet?.CanGravSurvey == true;
            var rows = new List<QuickTarget>();
            foreach (var e in entities)
            {
                bool hit = search.Length == 0 || NameOf(e).Contains(search, StringComparison.CurrentCultureIgnoreCase);
                if (!hit) continue;
                if (search.Length == 0 && e.Kind is BodyKind.Asteroid or BodyKind.Comet)
                    continue;
                switch (verb)
                {
                    case QuickVerb.MoveTo:
                        if (e.HasView<BodyView>() && e.HasView<PositionView>())
                            rows.Add(Row(e, false, ""));
                        break;
                    case QuickVerb.Survey:
                        if (geo && GeoSurveyUi.NeedsShipSurvey(e.GetView<GeoSurveyView>()))
                            rows.Add(Row(e, false, grav ? "geo survey" : ""));
                        if (grav && e.GetView<GravSurveyView>() is { IsSurveyComplete: false })
                            rows.Add(Row(e, true, geo ? "grav survey" : ""));
                        break;
                    case QuickVerb.Refuel:
                        if (e.Kind == BodyKind.Colony && e.HasView<CargoStorageView>())
                            rows.Add(Row(e, false, e.Relation == OwnerRelation.Owned ? "yours" : "neutral"));
                        break;
                    case QuickVerb.Jump:
                        if (e.GetView<JumpPointView>() is { } jump)
                            rows.Add(Row(e, false, JumpPointUi.LeadsTo(jump, _uiState.GameClient?.Galaxy)));
                        break;
                }
            }
            return rows.OrderBy(r => r.Order).ThenBy(r => r.Depth).ThenBy(r => NameOf(r.Entity), StringComparer.CurrentCulture).ToList();

            QuickTarget Row(EntitySnapshot e, bool isGrav, string note)
            {
                // Its planet (the body under the star it sits on), for the order; moons and colonies indent under it.
                var root = e;
                int depth = 0;
                while (ParentIdOf(root) is { } parentId && system.GetEntity(parentId) is { } parent && parent.Kind != BodyKind.Star && depth < 4)
                {
                    root = parent;
                    depth++;
                }
                double order = e.Kind == BodyKind.Star ? -1 : stars.Count > 0 ? DistanceFromSun(root, stars) : 0;
                return new QuickTarget(e, depth, isGrav, note, order + (depth == 0 ? 0 : 1e-3));
            }
        }

        private void Issue(int commanded, QuickTarget target, bool helm)
        {
            int id = target.Entity.Id;
            switch (_quickVerb)
            {
                case QuickVerb.MoveTo:
                    tripTargetId = id;
                    SubmitFleetCommand(helm ? new GoToBodyCommand(commanded, id) : new MoveToBodyCommand(commanded, id));
                    break;
                case QuickVerb.Survey:
                    SubmitFleetCommand(target.Grav ? new GravSurveyCommand(commanded, id) : new GeoSurveyCommand(commanded, id));
                    break;
                case QuickVerb.Refuel:
                    SubmitFleetCommand(new RefuelAtCommand(commanded, id));
                    break;
                case QuickVerb.Jump:
                    SubmitFleetCommand(new JumpCommand(commanded, id));
                    break;
            }
        }
    }
}
