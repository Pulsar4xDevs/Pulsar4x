using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>A place's facilities (its industry head, shipyards, launch pads, recycling) and its installation queue.</summary>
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
            if (yards.Count > 0 || industry.Pads.Count > 0)
            {
                Kit.Eyebrow("Shipyards and launch pads");
                Kit.Small("A shipyard builds hulls up to its slip's mass. A finished hull waits in the yard until a free launch pad lifts it, burning the pad's fuel.", Kit.Faint);
                if (industry.LaunchLimit is { } limit)
                    LaunchLimit(limit);
                float avail = ImGui.GetContentRegionAvail().X;
                int columns = Math.Max(1, (int)((avail + 10) / 260));
                float tileW = (avail - (columns - 1) * 10) / columns;
                int n = 0;
                foreach (var yard in yards)
                {
                    if (n++ % columns != 0) ImGui.SameLine(0, 10);
                    YardTile(place, yard, tileW);
                }
                for (int i = 0; i < industry.Pads.Count; i++)
                {
                    if (n++ % columns != 0) ImGui.SameLine(0, 10);
                    PadTile(industry.Pads[i], i, tileW);
                }
                if (industry.Pads.Count == 0 && industry.LaunchLimit is not { OnSurface: false })
                    Kit.Callout("no-pads", Kit.Glyph.Warning, Kit.Warning, "No launch pad", "A finished hull cannot leave the yard. Build a Spaceport here.", null);

                var hulls = yards.SelectMany(y => y.Hulls).ToList();
                if (hulls.Count > 0 && Kit.BeginCard("hulls", Kit.Warning))
                {
                    Kit.Eyebrow($"Finished hulls waiting to launch · {hulls.Count}");
                    foreach (var hull in hulls)
                        PartLine($"{hull.Name}  ({hull.DesignName}, {Mass(hull.Mass)})", Kit.Glyph.Rocket,
                            hull.Reason.Length > 0 ? Kit.Danger : Kit.Success, hull.Reason.Length > 0 ? hull.Reason : "goes on the next free pad");
                }
                if (hulls.Count > 0)
                    Kit.EndCard();
                LaunchFuel(place.Entity.Id, industry.SpaceportFuel, place.Entity.GetView<ColonyView>()?.SpaceportStyle ?? default);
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

        /// <summary>The heaviest ship this place builds and launches, and what sets it: the pads, the ground slips and the climb.</summary>
        private static void LaunchLimit(LaunchLimitView limit)
        {
            string tip = LaunchLimitUi.Tip(limit);
            if (!limit.OnSurface)
            {
                Kit.Small(LaunchLimitUi.NoSurfaceCap);
                return;
            }
            string most = "at most " + LaunchLimitUi.Tonnes(limit.BodyCap_kg);
            var cap = LaunchLimitUi.Limiting(limit);
            bool slipCaps = cap == LaunchLimitUi.Cap.Slip, padsCap = cap == LaunchLimitUi.Cap.Pads;
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 800 ? 4 : 2;
            float w = (avail - (columns - 1) * 10) / columns;
            Kit.StatTile("limit-ship", "Largest ship from here", LaunchLimitUi.Largest(limit), LaunchLimitUi.LargestNote(limit),
                limit.Largest_kg > 0 ? Kit.Success : Kit.Warning, Kit.Glyph.Rocket, w);
            Kit.Tip(tip);
            ImGui.SameLine(0, 10);
            Kit.StatTile("limit-climb", "Climb to orbit", LaunchLimitUi.Speed(limit.ClimbDv_mps), $"x{LaunchLimitUi.Factor(limit)} the Earth rating",
                Kit.Faint, Kit.Glyph.Globe, w);
            Kit.Tip(tip);
            // The slip and the pads side by side at either width, the one that caps ship size in the warning colour.
            if (columns == 4) ImGui.SameLine(0, 10);
            Kit.StatTile("limit-slip", "Ground slips hold", limit.HasGroundYard ? LaunchLimitUi.Tonnes(limit.Slip_kg) : "no yard",
                slipCaps ? "limits ship size here" : $"{most} on {limit.BodyName}", slipCaps ? Kit.Warning : Kit.Faint, Kit.Glyph.Wrench, w,
                valueColour: slipCaps ? Kit.Warning : null);
            Kit.Tip(tip);
            ImGui.SameLine(0, 10);
            Kit.StatTile("limit-pad", "Launch pads lift", limit.Pad_kg > 0 ? LaunchLimitUi.Tonnes(limit.Pad_kg) : "no pad",
                !limit.ReachesOrbit ? "cannot reach low orbit" : padsCap ? "limits ship size here" : $"{most} from {limit.BodyName}",
                !limit.ReachesOrbit ? Kit.Danger : padsCap ? Kit.Warning : Kit.Faint, Kit.Glyph.Up, w,
                valueColour: padsCap ? Kit.Warning : null);
            Kit.Tip(tip);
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

        private static void PadTile(LaunchPadStateView pad, int index, float width)
        {
            var size = new Vector2(width, 128);
            Vector4 light;
            string status;
            if (!pad.ReachesOrbit) { light = Kit.Danger; status = "cannot reach low orbit"; }
            else if (pad.Free) { light = Kit.Success; status = "ready for the next hull"; }
            else if (pad.FundsReason.Length > 0) { light = Kit.Danger; status = pad.FundsReason; }
            else if (pad.Reason.Length > 0) { light = Kit.Danger; status = pad.Reason; }
            else if (pad.CrewShort) { light = Kit.Warning; status = "launching short of crew"; }
            else { light = Kit.Accent; status = "launching"; }
            Kit.BeginTile("##pad-" + index, size, out var min, out _);
            var dl = ImGui.GetWindowDrawList();
            // The pad seen from above: a ring with a status light in its middle.
            var c = min + new Vector2(30, 30);
            dl.AddCircle(c, 16, Kit.U32(Kit.Alpha(light, 0.6f)), 32, 2f);
            dl.AddCircle(c, 10, Kit.U32(Kit.Alpha(light, 0.3f)), 32, 1.5f);
            dl.AddCircleFilled(c, 5, Kit.U32(light));
            Kit.TextAt(min + new Vector2(56, 14), $"Launch pad {index + 1}", Kit.Text, Kit.BodyPx + 1);
            Kit.TextAt(min + new Vector2(56, 33), pad.LaunchFuel.Length > 0 ? "burns " + pad.LaunchFuel : "launch pad", Kit.Faint, Kit.SmallPx);
            Kit.TextAt(min + new Vector2(16, 58), Mass(pad.MaxTonnage), Kit.Text, Kit.HeroPx);
            Kit.TextAt(min + new Vector2(16, 86), pad.Free ? "the most it lifts · empty" : $"lifts · {pad.ShipName} ({Mass(pad.ShipMass)})", Kit.Faint, Kit.SmallPx);
            Kit.TextFit(min + new Vector2(16, 102), status, width - 30, light, Kit.SmallPx);
            Kit.EndTile(min, size);
            Kit.Tip(pad.CrewShort ? pad.CrewWarning : status);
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
            Kit.Eyebrow($"Mount a {(ownParts ? "part" : "crate")} from the {where} · {construction.Crates.Count}");
            if (construction.Crates.Count == 0)
                Kit.Empty("crates-none", Kit.Glyph.Box, ownParts ? "No parts in the hold" : $"No installation crates in the {where}",
                    ownParts ? "Bring ship parts up from the colony, or have them made here from the list below." : construction.IsShip ? "Load crates into the hold to mount them at a colony." : "A factory makes them: the Prefab designs under Add a job.", height: 100);
            else
                InstallGrid(construction.Crates.Select(c => (Id: "crate" + c.ComponentId, c.Name, Points: c.MountCost, Note: "", Refusal: c.Refusal ?? "", Obsolete: false,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, c.DesignId, c.ComponentId, colonyId)
                        : new AddToConstructionQueueCommand(entityId, c.DesignId, c.ComponentId)))))).ToList(), construction, "Mount", hasColony);

            if (construction.MadeToOrder.Count > 0)
            {
                Kit.Eyebrow($"Not in the {where} · made to order");
                Kit.Small("The industry head has one built on the line that suits it best, with whatever parts it is short of. It is mounted when it is done.", Kit.Faint);
                InstallGrid(construction.MadeToOrder.Select(o => (Id: "order" + o.DesignId, o.Name, Points: o.MountCost,
                    Note: o.OnTheWay > 0 ? $"{o.OnTheWay:N0} being made" : "made first", Refusal: o.Refusal ?? "", Obsolete: false,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(
                        new AddToConstructionQueueCommand(entityId, o.DesignId)))))).ToList(), construction, "Order", hasColony,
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
                InstallGrid(sites.Select(s => (Id: "site" + s.DesignId, Name: ObsoleteDesignUi.Label(s.Name, s.IsObsolete), Points: s.IndustryPointCosts,
                    Note: s.MissingResources.Count == 0 ? "" : "short: " + string.Join(", ", s.MissingResources), Refusal: s.Refusal ?? "", Obsolete: s.IsObsolete,
                    Act: (Action)(() => _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, s.DesignId, null, colonyId)
                        : new AddToConstructionQueueCommand(entityId, s.DesignId)))))).ToList(), construction, "Assemble", hasColony);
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

        private static void InstallGrid(List<(string Id, string Name, long Points, string Note, string Refusal, bool Obsolete, Action Act)> items,
            ConstructionView construction, string verb, bool hasColony, string? tip = null)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 240));
            float tileW = (avail - (columns - 1) * 10) / columns;
            var size = new Vector2(tileW, 96);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                Kit.BeginTile("##" + item.Id, size, out var min, out _);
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
                bool can = hasColony && !refused && !item.Obsolete;
                float bw = Kit.Measure(verb, Kit.SmallPx + 1).X + 40;
                ImGui.SetCursorScreenPos(min + new Vector2(tileW - bw - 12, size.Y - 38));
                if (Kit.Button($"{verb}##{item.Id}-go", Kit.Tone.Secondary, Kit.Glyph.Plus, bw, 28, can, Kit.SmallPx + 1))
                    item.Act();
                Kit.Tip(!hasColony ? "No colony in transfer range." : item.Obsolete ? ObsoleteDesignUi.QueueRefusal : refused ? item.Refusal
                    : tip ?? $"Add {item.Name} to the end of the queue." + (item.Note.Length > 0 ? " It waits for what it is short of." : ""));
                Kit.EndTile(min, size);
            }
        }

        static readonly (SpaceportStyle Style, string Name, string Tip)[] SpaceportStyles =
        {
            (SpaceportStyle.Runway, "Runway", "Winged shuttles launch from the pad and glide home to a runway."),
            (SpaceportStyle.CatchTower, "Catch tower", "Reusable rockets launch from the pad; shuttle and booster come back to the tower's arms."),
        };

        /// <summary>
        /// The Spaceport's launch fuel (ADA-352): which propellant lifts cargo and ships to low orbit, and what it burns a tonne,
        /// up and down. A faster exhaust burns less (the rocket equation). And how the Spaceport looks on the map.
        /// </summary>
        private void LaunchFuel(int colonyId, SpaceportFuelView? fuel, SpaceportStyle style)
        {
            if (fuel == null)
                return;
            if (!Kit.BeginCard("launch-fuel", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Launch fuel", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small("what the Spaceport burns to lift cargo and ships to low orbit, and to land cargo", Kit.Faint);
            bool first = true;
            foreach (var option in fuel.Options)
            {
                if (!first) ImGui.SameLine(0, 6);
                first = false;
                if (Kit.Chip($"{option.Name}##launch-fuel-{option.FuelId}", option.FuelId == fuel.FuelId) && option.FuelId != fuel.FuelId)
                    _uiState.GameClient?.SubmitCommandAsync(new SetSpaceportFuelCommand(colonyId, option.FuelId));
                Kit.Tip($"Exhaust {option.ExhaustVelocity_mps:N0} m/s: burns {option.UpKgPerKg * 1000:N0} kg a tonne lifted to low orbit.");
            }
            Kit.Label("Spaceport look", Kit.Text, Kit.SmallPx + 1);
            foreach (var (option, name, tip) in SpaceportStyles)
            {
                ImGui.SameLine(0, 6);
                if (Kit.Chip($"{name}##spaceport-style-{option}", option == style) && option != style)
                    _uiState.GameClient?.SubmitCommandAsync(new SetSpaceportStyleCommand(colonyId, option));
                Kit.Tip(tip + " Looks only: cost, throughput, range and fuel are the same.");
            }
            float avail = ImGui.GetContentRegionAvail().X;
            float w = (avail - 20) / 3f;
            Kit.StatTile("fuel-up", "Up to orbit", $"{fuel.UpKgPerKg * 1000:N0} kg a tonne", $"{fuel.UpDv_mps:N0} m/s of Δv", Kit.Faint, Kit.Glyph.Up, w);
            ImGui.SameLine(0, 10);
            Kit.StatTile("fuel-down", "Down to the ground", $"{fuel.DownKgPerKg * 1000:N0} kg a tonne",
                fuel.Aerobraking ? $"{fuel.DownDv_mps:N0} m/s, the air brakes the rest" : $"{fuel.DownDv_mps:N0} m/s, a powered landing", Kit.Faint, Kit.Glyph.Down, w);
            ImGui.SameLine(0, 10);
            bool none = fuel.Available_kg <= 0;
            Kit.StatTile("fuel-held", "In store", $"{fuel.Available_kg / 1000:N0} tonnes", none ? $"no {fuel.FuelName}: nothing launches" : fuel.FuelName,
                none ? Kit.Danger : Kit.Faint, Kit.Glyph.Box, w);
            Kit.EndCard();
        }
    }
}
