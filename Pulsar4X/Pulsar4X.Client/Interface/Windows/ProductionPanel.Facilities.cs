using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>A place's facilities (its industry head, shipyards, recycling) and its installation queue.</summary>
    public partial class ProductionPanel
    {
        readonly Dictionary<string, int> _recycleQuantities = new(StringComparer.Ordinal);
        readonly CommandRefusalNotice _recycleNotice = new();
        bool _hideObsoleteSites = true;
        readonly CommandRefusalNotice _installNotice = new();
        readonly CommandRefusalNotice _installEditNotice = new();

        private void Facilities(Place place, IClientGalaxy galaxy)
        {
            var industry = place.Industry!;
            int entityId = place.Entity.Id;
            Kit.Title($"Facilities at {place.Name}", Kit.HeroPx);

            if (place.IsColony)
            {
                Kit.Eyebrow("Industry head");
                HeadCard(place, industry, galaxy);
            }

            var yards = industry.ProductionLines.Where(l => l.IsShipyard).ToList();
            if (yards.Count > 0)
            {
                Kit.Eyebrow("Shipyards");
                Kit.Small("A shipyard builds hulls up to its slip's mass. The launch pads that lift them to orbit are in Launch.", Kit.Faint);
                if (industry.LaunchLimit is { OnSurface: false })
                    Kit.Small(LaunchLimitUi.NoSurfaceCap);
                float avail = ImGui.GetContentRegionAvail().X;
                int columns = Math.Max(1, (int)((avail + 10) / 260));
                float tileW = (avail - (columns - 1) * 10) / columns;
                for (int i = 0; i < yards.Count; i++)
                {
                    if (i % columns != 0) ImGui.SameLine(0, 10);
                    YardTile(place, yards[i], tileW);
                }
                var hulls = LaunchPanel.HullsAt(industry);
                if (hulls.Count > 0)
                {
                    string? stuck = hulls.FirstOrDefault(h => h.Reason.Length > 0)?.Reason;
                    if (Kit.Callout("hulls", Kit.Glyph.Rocket, stuck != null ? Kit.Warning : Kit.Accent,
                            hulls.Count == 1 ? $"{hulls[0].Name} is waiting to launch" : $"{hulls.Count} finished hulls are waiting to launch",
                            stuck ?? "Next on a free launch pad.", "Open Launch"))
                        LaunchPanel.GetInstance().Open(entityId);
                }
            }

            Kit.Eyebrow("Recycling");
            Kit.Small($"Take a ship or warehouse parts apart for {RecycleUi.ReturnFractionText()} of what they took to build. It runs as a job: "
                      + "a ship on a shipyard line, parts on a factory line.", Kit.Faint);
            var candidates = industry.RecycleShips.Concat(industry.RecycleItems).ToList();
            if (candidates.Count == 0)
                Kit.Empty("recycle-none", Kit.Glyph.Recycle, "Nothing to recycle here", "No ship of yours is in range, and no ship part or installation is in the warehouse.", height: 110);
            else
            {
                float avail = ImGui.GetContentRegionAvail().X;
                int columns = Math.Max(1, (int)((avail + 10) / 330));
                float tileW = (avail - (columns - 1) * 10) / columns;
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (i % columns != 0) ImGui.SameLine(0, 10);
                    RecycleTile(entityId, candidates[i], tileW);
                }
                _recycleNotice.Draw(entityId);
            }
        }

        private void HeadCard(Place place, IndustryView industry, IClientGalaxy galaxy)
        {
            int colonyId = place.Entity.Id;
            bool seated = industry.IndustryHeadName is { Length: > 0 };
            if (!Kit.BeginCard("head", seated ? Kit.Violet : Kit.Warning, padding: 20))
            {
                Kit.EndCard();
                return;
            }
            if (seated)
            {
                PortraitRenderer.For(_uiState).Draw(PortraitIdentity.IndustryHead(industry), 72f);
                HeadCardWindow.PortraitClick(colonyId, industry.IndustryHeadId, HeadSeat.IndustryHead);
            }
            else
                Kit.Avatar("", Kit.Warning, 72, empty: true);
            ImGui.SameLine(0, 18);
            ImGui.BeginGroup();
            Kit.Title(seated ? industry.IndustryHeadName! : "Nobody", Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small(seated ? "Industry head · click the portrait for their card" : "The industry head's seat is empty");
            string? seatRefusal = place.Entity.GetView<ColonyView>()?.IndustrySeatRefusal;
            if (seatRefusal != null)
                Kit.Small(seatRefusal, Kit.Warning);
            string? cannotSeat = IndustrySeatUi.CannotSeat(seatRefusal, IndustrySeatDisplay.AnyCandidate(galaxy));
            bool appoint = Kit.Button((seated ? "Replace" : "Appoint a head") + $"##seat-{colonyId}", seated ? Kit.Tone.Secondary : Kit.Tone.Primary,
                Kit.Glyph.Person, enabled: cannotSeat == null);
            TutorialHighlight.Item("industry-seat", colonyId);
            Kit.Tip(cannotSeat ?? "Choose a free civilian for the seat.");
            if (appoint)
                IndustrySeatDisplay.OpenChooser(colonyId);
            if (seated)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Dismiss##unseat-{colonyId}", Kit.Tone.Ghost, Kit.Glyph.Cross))
                    IndustrySeatDisplay.Unseat(colonyId, _uiState, ref _seatRefusal);
                Kit.Tip("Empty the seat. Nobody then queues missing inputs here.");
            }
            ImGui.EndGroup();
            IndustrySeatDisplay.DrawRefusalLine(ref _seatRefusal);

            Kit.Rule(10);
            Kit.Label(seated ? $"{industry.IndustryHeadName} does this at {place.Name}:" : $"Nobody is seated, so none of this happens at {place.Name}:",
                seated ? Kit.Text : Kit.Warning, Kit.SmallPx + 1);
            foreach (var duty in new[]
                     {
                         "Queues the inputs a job is short of, on the fastest line here that makes them.",
                         "Queues the parts a waiting refit needs.",
                         "Works the Make stock targets set in Stock & Logistics.",
                     })
            {
                Kit.Icon(seated ? Kit.Glyph.Check : Kit.Glyph.Cross, seated ? Kit.Success : Kit.Faint, 14);
                ImGui.SameLine(0, 8);
                Kit.Label(duty, seated ? Kit.Text : Kit.Muted, Kit.SmallPx + 1);
            }
            if (!seated)
                Kit.Small("Until then, queue a short input yourself: the Make button on a waiting job's card.", Kit.Faint);
            Kit.EndCard();
        }

        private void YardTile(Place place, ProductionLineView yard, float width)
        {
            var size = new Vector2(width, 128);
            Kit.BeginTile("##yard-" + yard.Id, size, out var min, out _, accent: Kit.Violet);
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(min + new Vector2(30, 30), 16, Kit.U32(Kit.Alpha(Kit.Violet, 0.16f)));
            Kit.DrawGlyph(dl, Kit.Glyph.Rocket, min + new Vector2(30, 30), 16, Kit.U32(Kit.Violet));
            Kit.TextFit(min + new Vector2(56, 14), yard.Name, width - 70, Kit.Text, Kit.BodyPx + 1);
            Kit.TextAt(min + new Vector2(56, 33), "shipyard", Kit.Faint, Kit.SmallPx);
            Kit.TextAt(min + new Vector2(16, 58), double.IsPositiveInfinity(yard.SlipSize) ? "any" : Mass(yard.SlipSize), Kit.Text, Kit.HeroPx);
            Kit.TextAt(min + new Vector2(16, 86), "heaviest hull it builds", Kit.Faint, Kit.SmallPx);
            Kit.TextAt(min + new Vector2(16, 102), yard.RefitPointsPerDay > 0 ? $"refits {yard.RefitPointsPerDay:N0} pts/day" : "no refits", Kit.Muted, Kit.SmallPx);
            if (yard.RefitPointsPerDay > 0)
            {
                float bw = Kit.Measure("Refit", Kit.SmallPx + 1).X + 40;
                ImGui.SetCursorScreenPos(min + new Vector2(width - bw - 14, size.Y - 40));
                if (Kit.Button($"Refit##yard-refit-{yard.Id}", Kit.Tone.Secondary, Kit.Glyph.Wrench, bw, 28, px: Kit.SmallPx + 1))
                    Go(Page.Refit, yard);
                Kit.Tip($"Change a ship in range of {yard.Name} to another design.");
            }
            Kit.EndTile(min, size);
        }

        private void RecycleTile(int entityId, RecycleCandidateView candidate, float width)
        {
            bool ship = RecycleUi.IsShip(candidate);
            string key = ship ? "ship-" + candidate.ShipEntityId : "item-" + candidate.DesignId;
            int quantity = 1;
            if (!ship)
            {
                _recycleQuantities.TryGetValue(key, out quantity);
                quantity = RecycleUi.ClampQuantity(quantity, candidate.Available);
            }
            var size = new Vector2(width, 150);
            Kit.BeginTile("##recycle-" + key, size, out var min, out _, accent: Kit.Success);
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(min + new Vector2(30, 30), 16, Kit.U32(Kit.Alpha(Kit.Success, 0.14f)));
            Kit.DrawGlyph(dl, ship ? Kit.Glyph.Rocket : Kit.Glyph.Box, min + new Vector2(30, 30), 15, Kit.U32(Kit.Success));
            Kit.TextFit(min + new Vector2(56, 14), candidate.Name, width - 70, Kit.Text, Kit.BodyPx + 1);
            Kit.TextAt(min + new Vector2(56, 33), ship ? "ship in range" : $"{candidate.Available:N0} in the warehouse", Kit.Faint, Kit.SmallPx);

            // What comes back, as small chips across the tile.
            var returns = RecycleUi.ReturnsForQuantity(candidate.Returns, quantity);
            float x = 16, y = 58;
            for (int i = 0; i < returns.Count; i++)
            {
                string chip = $"{returns[i].Amount:N0} {returns[i].Name}";
                float w = Kit.Measure(chip, Kit.SmallPx).X + 14;
                if (x + w > width - 14 && y == 58)
                {
                    x = 16;
                    y += 22;
                }
                // Two rows at most: on the second, a chip that would leave no room for "+N more" becomes that chip.
                float need = i == returns.Count - 1 ? w : w + 76;
                if (y > 58 && x + need > width - 14)
                {
                    chip = $"+{returns.Count - i} more";
                    w = Kit.Measure(chip, Kit.SmallPx).X + 14;
                    dl.AddRectFilled(min + new Vector2(x, y), min + new Vector2(x + w, y + 19), Kit.U32(Kit.Sunken), 9.5f);
                    Kit.TextAt(min + new Vector2(x + 7, y + 2.5f), chip, Kit.Faint, Kit.SmallPx);
                    break;
                }
                dl.AddRectFilled(min + new Vector2(x, y), min + new Vector2(x + w, y + 19), Kit.U32(Kit.Sunken), 9.5f);
                Kit.TextAt(min + new Vector2(x + 7, y + 2.5f), chip, Kit.Muted, Kit.SmallPx);
                x += w + 6;
            }

            ImGui.SetCursorScreenPos(min + new Vector2(16, size.Y - 40));
            if (!ship)
            {
                if (Kit.Stepper("qty-" + key, ref quantity, 1, Math.Max(1, (int)Math.Min(int.MaxValue, candidate.Available))))
                    quantity = RecycleUi.ClampQuantity(quantity, candidate.Available);
                _recycleQuantities[key] = quantity;
                ImGui.SameLine(0, 10);
            }
            string work = $"{candidate.PointCost * quantity:N0} pts of work";
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6);
            Kit.Small(work, Kit.Faint);
            bool can = RecycleUi.CanQueue(candidate);
            float bw = Kit.Measure("Recycle", Kit.SmallPx + 1).X + 40;
            ImGui.SetCursorScreenPos(min + new Vector2(width - bw - 14, size.Y - 40));
            if (Kit.Button($"Recycle##do-{key}", Kit.Tone.Success, Kit.Glyph.Recycle, bw, 28, can, Kit.SmallPx + 1)
                && RecycleUi.Command(entityId, candidate, quantity) is { } command)
                _recycleNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(command));
            Kit.Tip(can ? $"Queue a job to take {(ship ? candidate.Name : $"{quantity:N0} {candidate.Name}")} apart." : candidate.Refusal);
            Kit.EndTile(min, size);
        }

        // ---- Installation queue ------------------------------------------------------------------------------------

        private void Installations(Place place)
        {
            int entityId = place.Entity.Id;
            var construction = place.Construction!;
            string where = construction.IsShip || construction.IsStation ? "hold" : "warehouse";
            Kit.IconTile(Kit.Glyph.Box, Kit.Warning, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title($"Installation queue at {place.Name}", Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"{construction.PointsPerDay:N0} installation pts/day · one at a time, top first · a crate is mounted, a site-only design is assembled from its inputs");
            ImGui.EndGroup();

            int colonyId = 0;
            if (construction.IsShip)
            {
                var targets = ColonyConstructionDisplay.Targets(entityId, construction);
                colonyId = ColonyConstructionDisplay.PickedColony(entityId, targets.ConvertAll(c => c.EntityId));
                Kit.Label("Install at", Kit.Muted, Kit.SmallPx + 1);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(240f);
                string label = targets.FirstOrDefault(c => c.EntityId == colonyId)?.Name ?? "no colony in range";
                if (ImGui.BeginCombo("##install-at", label))
                {
                    foreach (var colony in targets)
                        if (ImGui.Selectable(colony.Name + "##colony" + colony.EntityId, colony.EntityId == colonyId))
                            ColonyConstructionDisplay.PickColony(entityId, colony.EntityId);
                    ImGui.EndCombo();
                }
                construction = ColonyConstructionDisplay.AtTarget(entityId, construction);
            }
            // A station building onto itself: parts from its hold, or made there from their materials, each on new structure of its own.
            bool ownParts = construction.IsStation && !construction.IsShip;
            if (ownParts)
                Kit.Small("Parts are built onto the station. Each also takes structural steel for half its mass, from the hold.", Kit.Faint);

            Kit.Eyebrow($"In the queue · {construction.BuildQueue.Count}");
            _installEditNotice.Draw(entityId);
            if (construction.BuildQueue.Count == 0)
                Kit.Empty("install-empty", Kit.Glyph.Box, "Nothing queued", "Mount a crate or assemble a design from the lists below.", height: 100);
            else
            {
                long before = 0;
                int count = construction.BuildQueue.Count;
                for (int i = 0; i < count; i++)
                {
                    var job = construction.BuildQueue[i];
                    before += Math.Max(0, job.PointCost - job.PointsAccumulated);
                    InstallRow(entityId, construction, job, i, count, before);
                }
            }

            bool hasColony = !construction.IsShip || colonyId != 0;
            var galaxy = _uiState.GameClient?.Galaxy;
            var installed = !construction.IsShip ? InstalledCounts.At(place.Entity, galaxy)
                : galaxy?.GetSystem(place.SystemId)?.GetEntity(colonyId) is { } target ? InstalledCounts.At(target, galaxy) : null;
            Kit.Eyebrow($"Mount a {(ownParts ? "part" : "crate")} from the {where} · {construction.Crates.Count}");
            if (construction.Crates.Count == 0)
                Kit.Empty("crates-none", Kit.Glyph.Box, ownParts ? "No parts in the hold" : $"No installation crates in the {where}",
                    ownParts ? "Bring ship parts up from the colony, or have them made here from the list below." : construction.IsShip ? "Load crates into the hold to mount them at a colony." : "A factory makes them: the Prefab designs under Add a job.", height: 100);
            else
                InstallGrid(construction.Crates.Select(c => (Id: "crate" + c.ComponentId, c.DesignId, c.Name, Points: c.MountCost, Note: "", Refusal: c.Refusal ?? "", Obsolete: false,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, c.DesignId, c.ComponentId, colonyId)
                        : new AddToConstructionQueueCommand(entityId, c.DesignId, c.ComponentId)))))).ToList(), construction, "Mount", hasColony, installed);

            if (construction.MadeToOrder.Count > 0)
            {
                Kit.Eyebrow($"Not in the {where} · made to order");
                Kit.Small("The industry head has one built on the line that suits it best, with whatever parts it is short of. It is mounted when it is done.", Kit.Faint);
                InstallGrid(construction.MadeToOrder.Select(o => (Id: "order" + o.DesignId, o.DesignId, o.Name, Points: o.MountCost,
                    Note: o.OnTheWay > 0 ? $"{o.OnTheWay:N0} being made" : "made first", Refusal: o.Refusal ?? "", Obsolete: false,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(
                        new AddToConstructionQueueCommand(entityId, o.DesignId)))))).ToList(), construction, "Order", hasColony, installed,
                    "Have one built, then mount it here.");
            }

            Kit.Eyebrow(ownParts ? "Build a part from materials in the hold" : "Assemble on site");
            if (ObsoleteDesignUi.AnyObsolete(construction.SiteDesigns, s => s.IsObsolete))
            {
                bool show = !_hideObsoleteSites;
                if (Kit.Toggle("##show-obsolete-sites", "Show obsolete", ref show))
                    _hideObsoleteSites = !show;
            }
            var sites = ObsoleteDesignUi.Visible(construction.SiteDesigns, s => s.IsObsolete, _hideObsoleteSites);
            if (sites.Count == 0)
                Kit.Empty("sites-none", Kit.Glyph.Gear, "Nothing to assemble", "No design here has to be built on site.", height: 90);
            else
                InstallGrid(sites.Select(s => (Id: "site" + s.DesignId, s.DesignId, Name: ObsoleteDesignUi.Label(s.Name, s.IsObsolete), Points: s.IndustryPointCosts,
                    Note: s.MissingResources.Count == 0 ? "" : "short: " + string.Join(", ", s.MissingResources), Refusal: s.Refusal ?? "", Obsolete: s.IsObsolete,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, s.DesignId, null, colonyId)
                        : new AddToConstructionQueueCommand(entityId, s.DesignId)))))).ToList(), construction, "Assemble", hasColony, installed);
            _installNotice.Draw(entityId);
        }

        private void InstallRow(int entityId, ConstructionView construction, ConstructionJobView job, int i, int count, long before)
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            var size = new Vector2(w, 58);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + size, Kit.U32(Kit.Surface), 10f);
            dl.AddRect(p, p + size, Kit.U32(i == 0 ? Kit.Alpha(Kit.Warning, 0.5f) : Kit.Line), 10f);
            Kit.TextAt(p + new Vector2(14, 10), $"#{i + 1}", Kit.Faint, Kit.SmallPx);
            Kit.TextFit(p + new Vector2(44, 8), job.Name, w * 0.4f, Kit.Text, Kit.BodyPx);
            string how = (job.Kind == "Mount" ? "mount a crate" : "assemble") + (job.TargetName.Length > 0 ? " on " + job.TargetName : "");
            Kit.TextAt(p + new Vector2(44, 30), job.WaitReason.Length > 0 ? job.WaitReason : how, job.WaitReason.Length > 0 ? Kit.Warning : Kit.Faint, Kit.SmallPx);
            Kit.DrawBar(dl, p + new Vector2(w * 0.47f, 14), new Vector2(w * 0.25f, 8), (float)job.Progress, Kit.Warning);
            Kit.TextAt(p + new Vector2(w * 0.47f, 30), $"{job.PointsAccumulated:N0} / {job.PointCost:N0} pts", Kit.Faint, Kit.SmallPx);
            string eta = construction.PointsPerDay > 0 ? Days((double)before / construction.PointsPerDay) : "never: no rate";
            Kit.TextFit(p + new Vector2(w * 0.74f, 19), eta, w * 0.14f, Kit.Muted, Kit.SmallPx);

            ImGui.SetCursorScreenPos(p + new Vector2(w - 92, 17));
            if (Kit.IconButton($"##iup{i}", Kit.Glyph.Up, "Move up. The top one is worked first.", null, 24, i > 0))
                _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new MoveConstructionJobCommand(entityId, i, MoveUp: true, job.DesignId, job.ComponentId)));
            ImGui.SameLine(0, 4);
            if (Kit.IconButton($"##idown{i}", Kit.Glyph.Down, "Move down.", null, 24, i < count - 1))
                _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new MoveConstructionJobCommand(entityId, i, MoveUp: false, job.DesignId, job.ComponentId)));
            ImGui.SameLine(0, 4);
            if (Kit.IconButton($"##ix{i}", Kit.Glyph.Cross, job.Kind == "Mount" ? "Take it off the queue. The crate stays where it is." : "Take it off the queue.", Kit.Danger, 24))
                _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new RemoveConstructionJobCommand(entityId, i, job.DesignId, job.ComponentId)));
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(size);
        }

        private static void InstallGrid(List<(string Id, string DesignId, string Name, long Points, string Note, string Refusal, bool Obsolete, Action Act)> items,
            ConstructionView construction, string verb, bool hasColony, InstalledCounts? installed, string? tip = null)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 240));
            float tileW = (avail - (columns - 1) * 10) / columns;
            var size = new Vector2(tileW, installed != null ? 112 : 96);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                Kit.BeginTile("##" + item.Id, size, out var min, out _);
                if (installed != null)
                    Kit.Tip(installed.Tip(item.DesignId));
                var dl = ImGui.GetWindowDrawList();
                bool refused = item.Refusal.Length > 0;
                Kit.TextFit(min + new Vector2(14, 12), item.Name, tileW - 28, item.Obsolete || refused ? Kit.Faint : Kit.Text, Kit.BodyPx);
                Kit.DrawGlyph(dl, Kit.Glyph.Clock, min + new Vector2(20, 39), 12, Kit.U32(Kit.Muted));
                string time = construction.PointsPerDay > 0 ? Short((double)item.Points / construction.PointsPerDay) : "-";
                Kit.TextAt(min + new Vector2(31, 32), $"{time} · {item.Points:N0} pts", Kit.Muted, Kit.SmallPx);
                string note = refused ? "can't be built here" : item.Note.Length > 0 ? item.Note : "inputs on hand";
                var noteColour = refused ? Kit.Danger : item.Note.Length > 0 ? Kit.Warning : Kit.Success;
                dl.AddCircleFilled(min + new Vector2(18, 61), 3.5f, Kit.U32(noteColour));
                Kit.TextFit(min + new Vector2(27, 54), note, tileW - 120, noteColour, Kit.SmallPx);
                if (installed != null)
                    Kit.TextFit(min + new Vector2(14, 76), installed.Text(item.DesignId), tileW - 120,
                        installed.Count(item.DesignId) > 0 ? Kit.Accent : Kit.Faint, Kit.SmallPx);
                bool can = hasColony && !refused && !item.Obsolete;
                float bw = Kit.Measure(verb, Kit.SmallPx + 1).X + 40;
                ImGui.SetCursorScreenPos(min + new Vector2(tileW - bw - 12, size.Y - 38));
                if (Kit.Button($"{verb}##{item.Id}-go", Kit.Tone.Secondary, Kit.Glyph.Plus, bw, 28, can, Kit.SmallPx + 1))
                    item.Act();
                string action = !hasColony ? "No colony in transfer range." : item.Obsolete ? ObsoleteDesignUi.QueueRefusal : refused ? item.Refusal
                    : tip ?? $"Add {item.Name} to the end of the queue." + (item.Note.Length > 0 ? " It waits for what it is short of." : "");
                Kit.Tip(installed != null ? action + "\n" + installed.Tip(item.DesignId) : action);
                Kit.EndTile(min, size);
            }
        }
    }
}
