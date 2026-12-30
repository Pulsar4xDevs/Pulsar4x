using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>A yard's refits, shown as a diff of the ship's parts, and a line's facility upgrade, shown as now against after.</summary>
    public partial class ProductionPanel
    {
        int _refitShipId;
        string? _refitTargetId;
        string? _refitKey;
        readonly HashSet<int> _refitRemove = new();
        readonly HashSet<int> _refitMount = new();
        bool _hideObsoleteRefit = true;
        readonly CommandRefusalNotice _refitNotice = new();
        string? _upgradeDesignId;
        bool _hideObsoleteUpgrades = true;
        readonly CommandRefusalNotice _upgradeNotice = new();

        private void ResetRefitParts()
        {
            _refitTargetId = null;
            _refitKey = null;
            _refitRemove.Clear();
            _refitMount.Clear();
        }

        /// <summary>A numbered step heading: a circled number, a title and a line of help.</summary>
        static void Step(int number, string title, string help, bool done)
        {
            ImGui.Dummy(new Vector2(0, 4));
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            var c = p + new Vector2(13, 13);
            dl.AddCircleFilled(c, 13, Kit.U32(done ? Kit.Accent : Kit.SurfaceHover));
            if (done)
                Kit.DrawGlyph(dl, Kit.Glyph.Check, c, 13, Kit.U32(Kit.Canvas));
            else
            {
                string n = number.ToString();
                dl.AddText(Styles.MediumFont, Kit.BodyPx, c - Kit.Measure(n, Kit.BodyPx) * 0.5f, Kit.U32(Kit.Text), n);
            }
            ImGui.Dummy(new Vector2(26, 26));
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            Kit.Title(title);
            if (help.Length > 0)
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Small(help, Kit.Faint);
            }
            ImGui.EndGroup();
        }

        // ---- Refit -----------------------------------------------------------------------------------------------------

        private void RefitPage(Place place)
        {
            int entityId = place.Entity.Id;
            var line = place.Lines.First(l => l.Id == _lineId);
            var industry = place.Industry!;
            Kit.IconTile(Kit.Glyph.Wrench, Kit.Violet, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title($"Refit a ship at {line.Name}", Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"The yard takes parts off and mounts new ones from the warehouse at {line.RefitPointsPerDay:N0} refit pts/day.");
            if (line.IsShipyard)
                LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line));
            ImGui.EndGroup();

            if (line.RefitPointsPerDay <= 0)
            {
                Kit.Callout("refit-none", Kit.Glyph.Warning, Kit.Warning, "This yard cannot refit", "It has no refit rate.", null);
                return;
            }

            var ship = line.RefitShips.FirstOrDefault(s => s.EntityId == _refitShipId);
            Step(1, "Which ship", "Ships of yours in transfer range of the yard.", ship != null);
            if (line.RefitShips.Count == 0)
            {
                Kit.Empty("refit-noships", Kit.Glyph.Rocket, "No ship in range", $"Move a ship to {place.Name} to refit it.", height: 100);
                return;
            }
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 230));
            float tileW = (avail - (columns - 1) * 10) / columns;
            for (int i = 0; i < line.RefitShips.Count; i++)
            {
                var candidate = line.RefitShips[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                var size = new Vector2(tileW, 70);
                if (Kit.BeginTile("##refit-ship-" + candidate.EntityId, size, out var min, out _, candidate.EntityId == _refitShipId)
                    && candidate.EntityId != _refitShipId)
                {
                    _refitShipId = candidate.EntityId;
                    ResetRefitParts();
                }
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("production-refit-ship", candidate.EntityId);
                Kit.Tip(candidate.OverSlip ? candidate.SlipReason : $"{candidate.Name}, {candidate.Parts.Count} parts.");
                var dl = ImGui.GetWindowDrawList();
                Kit.DrawGlyph(dl, Kit.Glyph.Rocket, min + new Vector2(24, 35), 18, Kit.U32(candidate.OverSlip ? Kit.Danger : Kit.Violet));
                Kit.TextFit(min + new Vector2(44, 15), candidate.Name, tileW - 60, Kit.Text, Kit.BodyPx);
                Kit.TextAt(min + new Vector2(44, 37), $"{Mass(candidate.Mass)} · {(candidate.OverSlip ? "too heavy for the slip" : "fits the slip")}",
                    candidate.OverSlip ? Kit.Danger : Kit.Faint, Kit.SmallPx);
                Kit.EndTile(min, size);
            }
            if (ship == null)
                return;

            var target = line.RefitTargets.FirstOrDefault(t => t.DesignId == _refitTargetId);
            Step(2, "Refit to", "Pick a design to tick the parts for you, or pick the parts by hand.", true);
            if (ObsoleteDesignUi.AnyObsolete(line.RefitTargets, t => t.IsObsolete))
            {
                bool show = !_hideObsoleteRefit;
                if (Kit.Toggle("##show-obsolete-refit", "Show obsolete", ref show))
                    _hideObsoleteRefit = !show;
            }
            var targets = ObsoleteDesignUi.Visible(line.RefitTargets, t => t.IsObsolete, _hideObsoleteRefit);
            for (int i = 0; i <= targets.Count; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, 10);
                var size = new Vector2(tileW, 74);
                var t = i == 0 ? null : targets[i - 1];
                bool selected = t == null ? _refitTargetId == null : _refitTargetId == t.DesignId;
                bool clicked = Kit.BeginTile("##refit-target-" + (t?.DesignId ?? "hand"), size, out var min, out _, selected);
                if (t != null && TutorialHighlight.On)
                    TutorialHighlight.Item("production-refit-target:" + t.DesignId);
                if (clicked && !selected && (t == null || !t.IsObsolete))
                {
                    if (t == null)
                        ResetRefitParts();
                    else
                    {
                        _refitTargetId = t.DesignId;
                        _refitKey = null;
                    }
                }
                Kit.TextFit(min + new Vector2(14, 12), t == null ? "Pick the parts by hand" : ObsoleteDesignUi.Label(t.Name, t.IsObsolete), tileW - 28,
                    t is { IsObsolete: true } ? Kit.Faint : Kit.Text, Kit.BodyPx);
                if (t == null)
                    Kit.TextAt(min + new Vector2(14, 34), "keep the design, choose each part", Kit.Faint, Kit.SmallPx);
                else
                {
                    var counts = RefitDesignDiff.Compute(t, ship.Parts, line.RefitCargo);
                    int build = counts.Missing.Sum(m => m.Count);
                    ImGui.SetCursorScreenPos(min + new Vector2(14, 38));
                    Kit.Pill($"{counts.RemoveInstanceIds.Count} off", Kit.Danger, glyph: Kit.Glyph.Minus);
                    ImGui.SameLine(0, 6);
                    Kit.Pill($"{counts.MountInstanceIds.Count + build} on", Kit.Success, glyph: Kit.Glyph.Plus);
                    if (build > 0)
                    {
                        ImGui.SameLine(0, 6);
                        Kit.Pill($"{build} to build", Kit.Warning);
                    }
                }
                Kit.EndTile(min, size);
            }

            RefitDesignDiffResult? diff = target == null ? null : RefitDesignDiff.Compute(target, ship.Parts, line.RefitCargo);
            if (target != null && diff != null)
            {
                string key = ship.EntityId + "|" + target.DesignId + "|" + string.Join(",", ship.Parts.Select(p => p.ComponentId))
                             + "|" + string.Join(",", line.RefitCargo.Select(p => p.ComponentId));
                if (_refitKey != key)
                {
                    _refitRemove.Clear();
                    _refitMount.Clear();
                    _refitRemove.UnionWith(diff.RemoveInstanceIds);
                    _refitMount.UnionWith(diff.MountInstanceIds);
                    _refitKey = key;
                }
            }

            Step(3, "Parts", target != null ? $"Ticked to match {target.Name}. Click a part to change it." : "Click a part to take it off or mount it.", true);
            float half = (ImGui.GetContentRegionAvail().X - 10) / 2;
            ImGui.BeginGroup();
            DiffColumn("off", $"Coming off {ship.Name}", ship.Parts, _refitRemove, Kit.Danger, Kit.Glyph.Minus, half, $"{ship.Name} has no parts.");
            ImGui.EndGroup();
            ImGui.SameLine(0, 10);
            ImGui.BeginGroup();
            DiffColumn("on", "Going on, from the warehouse", line.RefitCargo, _refitMount, Kit.Success, Kit.Glyph.Plus, half, "No ship parts in the warehouse here.");
            if (diff is { Missing.Count: > 0 })
                RefitMissing(entityId, industry, diff.Missing, half);
            ImGui.EndGroup();

            // Commit.
            var removeIds = ship.Parts.Where(p => _refitRemove.Contains(p.ComponentId)).Select(p => p.ComponentId).ToList();
            var mountIds = line.RefitCargo.Where(p => _refitMount.Contains(p.ComponentId)).Select(p => p.ComponentId).ToList();
            long cost = ship.Parts.Where(p => _refitRemove.Contains(p.ComponentId)).Sum(p => p.Cost)
                        + line.RefitCargo.Where(p => _refitMount.Contains(p.ComponentId)).Sum(p => p.Cost);
            var awaited = diff?.Missing;
            var reasons = new List<string>();
            if (ship.OverSlip)
                reasons.Add((ship.SlipReason.Length > 0 ? ship.SlipReason : "That ship is over this slip.") + $" Ship {Mass(ship.Mass)}, slip {Mass(line.SlipSize)}.");
            if (target is { IsObsolete: true })
                reasons.Add(ObsoleteDesignUi.QueueRefusal);
            if (!RefitJobDisplay.HasWork(removeIds, mountIds, awaited))
                reasons.Add("Nothing to change: click a part to take off or mount.");

            Step(4, "Queue it", "", false);
            if (Kit.BeginCard("refit-commit", Kit.Accent, padding: 18))
            {
                ImGui.BeginGroup();
                Kit.Label($"{removeIds.Count} off · {mountIds.Count + (awaited?.Sum(m => m.Count) ?? 0)} on · {cost:N0} refit pts", Kit.Text);
                Kit.Small($"{Days((double)cost / line.RefitPointsPerDay)} at {line.RefitPointsPerDay:N0} a day"
                          + (awaited is { Count: > 0 } ? ", once the parts still to build are here." : "."));
                foreach (var reason in reasons)
                    Kit.Label(reason, Kit.Danger, Kit.SmallPx);
                ImGui.EndGroup();
                string label = $"Queue refit: {ship.Name}{(target != null ? " to " + target.Name : "")}";
                float bw = Kit.Measure(label, Kit.BodyPx + 1).X + 50;
                ImGui.SameLine(ImGui.GetWindowWidth() - bw - 18);
                if (Kit.Button(label + "##refit-queue", Kit.Tone.Primary, Kit.Glyph.Wrench, bw, 40, reasons.Count == 0, Kit.BodyPx + 1))
                {
                    _refitNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new QueueShipRefitCommand(
                        entityId, line.Id, ship.EntityId, removeIds, mountIds, target?.DesignId,
                        MountDesignIds: RefitJobDisplay.MountDesignIds(awaited))));
                    ResetRefitParts();
                }
                Kit.Tip(reasons.Count > 0 ? string.Join("\n", reasons) : $"Adds the refit to {line.Name}'s queue. {ship.Name} must stay in range.");
                _refitNotice.Draw(entityId);
            }
            Kit.EndCard();
        }

        /// <summary>One side of the refit diff: each part a row that toggles, ticked rows tinted and first.</summary>
        private static void DiffColumn(string id, string title, IReadOnlyList<RefitPartView> parts, HashSet<int> ticked, Vector4 colour, Kit.Glyph glyph, float width, string empty)
        {
            int count = parts.Count(p => ticked.Contains(p.ComponentId));
            Kit.Label($"{title} · {count}", colour, Kit.SmallPx + 1);
            if (parts.Count == 0)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
                Kit.Wrapped(empty, Kit.Faint, Kit.SmallPx);
                ImGui.PopTextWrapPos();
                ImGui.Dummy(new Vector2(width, 0));
                return;
            }
            var dl = ImGui.GetWindowDrawList();
            foreach (var part in parts.OrderByDescending(p => ticked.Contains(p.ComponentId)).ThenBy(p => p.Name))
            {
                bool on = ticked.Contains(part.ComponentId);
                var p = ImGui.GetCursorScreenPos();
                var size = new Vector2(width, 30);
                if (ImGui.InvisibleButton($"##{id}-{part.ComponentId}", size))
                {
                    if (on) ticked.Remove(part.ComponentId);
                    else ticked.Add(part.ComponentId);
                }
                bool hover = ImGui.IsItemHovered();
                dl.AddRectFilled(p, p + size, Kit.U32(on ? Kit.Alpha(colour, hover ? 0.2f : 0.12f) : hover ? Kit.SurfaceHover : Kit.Surface), 7f);
                if (on)
                    dl.AddRectFilled(p + new Vector2(0, 6), p + new Vector2(3, size.Y - 6), Kit.U32(colour), 2f);
                Kit.DrawGlyph(dl, on ? glyph : Kit.Glyph.Plus, p + new Vector2(16, 15), 11, Kit.U32(on ? colour : Kit.Alpha(Kit.Faint, 0.5f)));
                Kit.TextFit(p + new Vector2(32, 7), part.Name, width - 140, on ? Kit.Text : Kit.Muted, Kit.SmallPx + 1);
                string right = $"{Mass(part.Mass)} · {part.Cost:N0} pts";
                var rs = Kit.Measure(right, Kit.SmallPx);
                Kit.TextAt(p + new Vector2(width - rs.X - 10, 8), right, Kit.Faint, Kit.SmallPx);
                Kit.Tip(on ? "Click to leave it as it is." : "Click to include it in the refit.");
            }
        }

        /// <summary>The parts the target needs that are nowhere here, and one button to queue them on the lines that make them.</summary>
        private void RefitMissing(int entityId, IndustryView industry, IReadOnlyList<RefitMissingPartView> missing, float width)
        {
            ImGui.Dummy(new Vector2(0, 4));
            Kit.Label("Still to build · the refit waits for them", Kit.Warning, Kit.SmallPx + 1);
            var buildable = new List<(RefitMissingPartView Part, string LineId, int Batches)>();
            foreach (var part in missing)
            {
                // A shipyard line builds only hulls and refits, so parts go to the fastest other line that makes them.
                var maker = industry.ProductionLines
                    .Where(l => !l.IsShipyard && l.Constructibles.Any(item => item.DesignId == part.DesignId))
                    .OrderByDescending(l => l.CurrentRatePerDay)
                    .FirstOrDefault();
                industry.QueuedOutput.TryGetValue(part.DesignId, out var queued);
                if (maker != null)
                {
                    int output = maker.Constructibles.First(item => item.DesignId == part.DesignId).OutputAmount;
                    int batches = RefitDesignDiff.BatchesToQueue(part.Count, queued, output);
                    if (batches > 0)
                        buildable.Add((part, maker.Id, batches));
                }
                var p = ImGui.GetCursorScreenPos();
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(p, p + new Vector2(width, 30), Kit.U32(Kit.Alpha(Kit.Warning, 0.08f)), 7f);
                Kit.DrawGlyph(dl, Kit.Glyph.Box, p + new Vector2(16, 15), 11, Kit.U32(Kit.Warning));
                Kit.TextFit(p + new Vector2(32, 7), $"{part.Count} × {part.Name}", width * 0.5f, Kit.Text, Kit.SmallPx + 1);
                string note = maker == null ? "no line here makes it" : queued > 0 ? $"{queued:N0} queued · {maker.Name}" : maker.Name;
                var ns = Kit.Measure(note, Kit.SmallPx);
                Kit.TextAt(p + new Vector2(width - ns.X - 10, 8), note, maker == null ? Kit.Danger : Kit.Faint, Kit.SmallPx);
                ImGui.Dummy(new Vector2(width, 30));
            }
            if (Kit.Button("Queue the missing parts##refit-missing", Kit.Tone.Secondary, Kit.Glyph.Plus, width, 30, buildable.Count > 0, Kit.SmallPx + 1))
                foreach (var (part, lineId, batches) in buildable)
                    JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(entityId, lineId, part.DesignId, batches, false, false), ref _fixRefusal);
            Kit.Tip(buildable.Count == 0 ? "They are already queued, or nothing here makes them." : "Queue enough of each on the line named, counting what is already queued.");
            JobQueueRefusal.DrawRefusal(ref _fixRefusal);
        }

        // ---- Upgrade ---------------------------------------------------------------------------------------------------

        private void UpgradePage(Place place)
        {
            int entityId = place.Entity.Id;
            var line = place.Lines.First(l => l.Id == _lineId);
            var (colour, glyph) = LineLook(line);
            double rate = place.Construction?.PointsPerDay ?? 0;
            Kit.IconTile(Kit.Glyph.Up, colour, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title($"Upgrade {line.Name}", Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small("Replace the facility with another design of its kind. It goes on the installation queue; the line keeps working until it is done.");
            if (line.IsShipyard)
                LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line));
            ImGui.EndGroup();
            _upgradeNotice.Draw(entityId);

            if (line.UpgradeInProgress)
            {
                if (Kit.Callout("upgrade-busy", Kit.Glyph.Clock, Kit.Accent, "An upgrade is under way", line.UpgradeReason, place.Construction != null ? "Show the queue" : null))
                    Go(Page.Installations);
                return;
            }
            if (line.UpgradeTargets.Count == 0)
            {
                Kit.Empty("upgrade-none", glyph, "Nothing to upgrade to", line.UpgradeReason, height: 100);
                return;
            }

            var selected = line.UpgradeTargets.FirstOrDefault(t => t.DesignId == _upgradeDesignId && !t.IsObsolete);
            Step(1, "Upgrade to", line.FacilityDesignName.Length > 0 ? "Now: " + line.FacilityDesignName : "", selected != null);
            if (ObsoleteDesignUi.AnyObsolete(line.UpgradeTargets, t => t.IsObsolete))
            {
                bool show = !_hideObsoleteUpgrades;
                if (Kit.Toggle("##show-obsolete-upgrades", "Show obsolete", ref show))
                    _hideObsoleteUpgrades = !show;
            }
            var targets = ObsoleteDesignUi.Visible(line.UpgradeTargets, t => t.IsObsolete, _hideObsoleteUpgrades);
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 240));
            float tileW = (avail - (columns - 1) * 10) / columns;
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                var size = new Vector2(tileW, 84);
                if (Kit.BeginTile("##upgrade-" + t.DesignId, size, out var min, out _, t.DesignId == _upgradeDesignId) && !t.IsObsolete)
                    _upgradeDesignId = t.DesignId;
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("production-upgrade:" + t.DesignId);
                Kit.Tip(t.Reason);
                Kit.TextFit(min + new Vector2(14, 12), ObsoleteDesignUi.Label(t.Name, t.IsObsolete), tileW - 28, t.IsObsolete ? Kit.Faint : Kit.Text, Kit.BodyPx);
                Kit.TextAt(min + new Vector2(14, 33), (t.Kind == "Mount" ? "mount a crate" : "assemble here") + (rate > 0 ? " · " + Short(t.PointCost / rate) : ""), Kit.Faint, Kit.SmallPx);
                var dl = ImGui.GetWindowDrawList();
                var dot = t.Reason.Length > 0 ? Kit.Warning : Kit.Success;
                dl.AddCircleFilled(min + new Vector2(18, 63), 3.5f, Kit.U32(dot));
                Kit.TextFit(min + new Vector2(27, 56), t.Reason.Length > 0 ? t.Reason : "can start", tileW - 40, dot, Kit.SmallPx);
                Kit.EndTile(min, size);
            }
            if (selected == null)
                return;

            Step(2, "Now against after", "", true);
            if (Kit.BeginCard("upgrade-compare", null, padding: 18))
            {
                float w = ImGui.GetContentRegionAvail().X;
                var p = ImGui.GetCursorScreenPos();
                Kit.TextAt(p, "STAT", Kit.Faint, Kit.SmallPx);
                Kit.TextFit(p + new Vector2(w * 0.4f, 0), line.FacilityDesignName.Length > 0 ? line.FacilityDesignName.ToUpperInvariant() : "NOW", w * 0.25f, Kit.Faint, Kit.SmallPx);
                Kit.TextFit(p + new Vector2(w * 0.68f, 0), selected.Name.ToUpperInvariant(), w * 0.3f, Kit.Accent, Kit.SmallPx);
                ImGui.Dummy(new Vector2(w, 16));
                if (selected.Changes.Count == 0)
                    Kit.Small($"{selected.Name} has the same stats as the facility here.");
                foreach (var change in selected.Changes)
                {
                    var r = ImGui.GetCursorScreenPos();
                    int better = Math.Sign(change.New - change.Old) * change.BetterDirection;
                    var tone = better > 0 ? Kit.Success : better < 0 ? Kit.Danger : Kit.Muted;
                    Kit.TextFit(r, change.Name, w * 0.38f, Kit.Text, Kit.SmallPx + 1);
                    Kit.TextAt(r + new Vector2(w * 0.4f, 0), StatText(change.Old, change.Unit), Kit.Muted, Kit.SmallPx + 1);
                    var dl = ImGui.GetWindowDrawList();
                    Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, r + new Vector2(w * 0.63f, 8), 10, Kit.U32(Kit.Faint));
                    Kit.TextAt(r + new Vector2(w * 0.68f, 0), StatText(change.New, change.Unit), tone, Kit.SmallPx + 1);
                    if (change.Old != 0 && better != 0)
                    {
                        double pct = (change.New - change.Old) / Math.Abs(change.Old) * 100;
                        string delta = $"{(pct > 0 ? "+" : "")}{pct:0}%";
                        ImGui.SetCursorScreenPos(r + new Vector2(w - Kit.Measure(delta, Kit.SmallPx).X - 18, -3));
                        Kit.Pill(delta, tone);
                        ImGui.SetCursorScreenPos(r);
                    }
                    ImGui.Dummy(new Vector2(w, 20));
                }
            }
            Kit.EndCard();

            Step(3, "What it uses", selected.Kind == "Mount" ? $"A {selected.Name} crate from the warehouse." : "Its recipe, from what is here.", true);
            if (selected.Kind != "Mount" && selected.Costs.Count > 0 && Kit.BeginCard("upgrade-costs"))
            {
                float w = ImGui.GetContentRegionAvail().X;
                NeedRow("Work", selected.PointCost, -1, w, $"{rate:N0}/day", "Installation points.");
                foreach (var cost in selected.Costs)
                    NeedRow(cost.Name, cost.PerUnit, cost.Available, w, null, cost.Available >= cost.PerUnit ? "Enough is here." : "The upgrade waits for it.",
                        cost.ItemId, entityId);
            }
            if (selected.Kind != "Mount" && selected.Costs.Count > 0)
                Kit.EndCard();

            ImGui.Dummy(new Vector2(0, 4));
            bool blocked = selected.Reason.Length > 0;
            string label = $"Queue the upgrade to {selected.Name}" + (rate > 0 ? $" · {Days(selected.PointCost / rate)}" : "");
            if (Kit.Button(label + "##upgrade-queue", Kit.Tone.Primary, Kit.Glyph.Up, 0, 40, !blocked, Kit.BodyPx + 1))
            {
                _upgradeNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new UpgradeFacilityCommand(entityId, line.Id, selected.DesignId)));
                _upgradeDesignId = null;
            }
            Kit.Tip(blocked ? selected.Reason : "Adds it to the end of this place's installation queue.");
            if (blocked)
                Kit.Label(selected.Reason, Kit.Danger, Kit.SmallPx);
        }

        static string StatText(double value, string unit) => unit switch
        {
            "kg" => Stringify.Mass(value),
            "m³" => Stringify.Volume(value),
            "kWh" => Stringify.EnergyKwh(value),
            "" => Stringify.Quantity(value),
            _ => Stringify.Quantity(value) + " " + unit,
        };
    }
}
