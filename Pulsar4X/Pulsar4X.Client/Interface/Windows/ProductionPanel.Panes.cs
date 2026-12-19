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
    /// The Production detail panes for a place, its installation queue, and a line's Refit and Upgrade tabs
    /// (docs/design/ui-production-window.md, section 6).
    /// </summary>
    public partial class ProductionPanel
    {
        // Form state for these panes; the data is read again every frame.
        readonly Dictionary<string, int> _recycleQuantities = new(StringComparer.Ordinal);
        readonly CommandRefusalNotice _recycleNotice = new();
        string? _refitLineId;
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
        bool _hideObsoleteSites = true;
        readonly CommandRefusalNotice _installNotice = new();
        readonly CommandRefusalNotice _installEditNotice = new();

        /// <summary>Wrapped text that is not a format string: "50%" stays "50%".</summary>
        static void Wrapped(string text)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        /// <summary>A section's first sentence: what it is for. Grey and wrapped.</summary>
        static void Lead(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            Wrapped(text);
            ImGui.PopStyleColor();
        }

        /// <summary>What an empty list would hold and how to fill it, in place of the list.</summary>
        static void Empty(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            Wrapped(text);
            ImGui.PopStyleColor();
        }

        /// <summary>A number in a table cell, against the cell's right edge.</summary>
        static void Right(string text, Vector4? colour = null)
        {
            float gap = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X;
            if (gap > 0)
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + gap);
            Coloured(text, colour);
        }

        /// <summary>The header row, with the named number columns' labels against the right edge, over their numbers.</summary>
        static void Headers(params string[] numbers)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (int column = 0; column < ImGui.TableGetColumnCount(); column++)
            {
                if (!ImGui.TableSetColumnIndex(column))
                    continue;
                string name = ImGui.TableGetColumnName(column);
                if (numbers.Contains(name))
                {
                    float gap = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(name).X;
                    if (gap > 0)
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + gap);
                }
                ImGui.PushID(column);
                ImGui.TableHeader(name);
                ImGui.PopID();
            }
        }

        static string Mass(double kg) => Stringify.Mass(kg, "0.#");

        static void Bad(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
            Wrapped(text);
            ImGui.PopStyleColor();
        }

        /// <summary>
        /// A pane's list table. The wider cell padding keeps a right-aligned number clear of the text column after it; the
        /// table takes the padding when it begins.
        /// </summary>
        static bool BeginList(string id, int columns)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8f, ImGui.GetStyle().CellPadding.Y));
            bool open = ImGui.BeginTable(id, columns, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH);
            ImGui.PopStyleVar();
            return open;
        }

        // ---- Place -------------------------------------------------------------------------------------

        private void PlaceDetail(Place place, IClientGalaxy galaxy)
        {
            int entityId = place.Entity.Id;
            var facts = new List<string>();
            if (place.Lines.Count > 0)
                facts.Add("lines: " + string.Join(", ", place.Lines.Select(l => l.Name)));
            if (place.Construction is { } construction)
                facts.Add($"{construction.PointsPerDay:N0} installation pts/day");
            if (facts.Count > 0)
                DimText(string.Join(" · ", facts));
            ImGui.Spacing();

            if (place.Industry is not { } industry)
            {
                Empty("No production lines here. Its installation queue is in the list.");
                return;
            }

            if (place.Entity.Kind == BodyKind.Colony)
                IndustryHeadSection(place, industry, galaxy);
            ShipyardSection(place, industry);
            RecycleSection(entityId, industry);
        }

        private void IndustryHeadSection(Place place, IndustryView industry, IClientGalaxy galaxy)
        {
            ImGui.SeparatorText("Industry head");
            IndustrySeatDisplay.DrawProduction(place.Entity.Id, industry, galaxy, _uiState, ref _seatRefusal);
            ImGui.Spacing();

            bool seated = industry.IndustryHeadName is { Length: > 0 };
            if (seated)
                ImGui.TextUnformatted($"{industry.IndustryHeadName} does this at {place.Name}:");
            else
                Finances.ColouredText(Styles.OkColor, $"Nobody is seated, so none of this happens at {place.Name}:");
            var colour = seated ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : Dim;
            ImGui.PushStyleColor(ImGuiCol.Text, colour);
            foreach (var duty in new[]
                     {
                         "Queues the inputs a job is short of, on the fastest line here that makes them.",
                         "Queues the parts a waiting refit needs.",
                         "Works the Make stock targets set in Stock & Logistics.",
                     })
            {
                ImGui.Bullet();
                ImGui.SameLine();
                Wrapped(duty);
            }
            ImGui.PopStyleColor();
            if (!seated)
                Lead("Until someone is seated, queue a short input yourself: the Make button under the waiting job.");
        }

        private void ShipyardSection(Place place, IndustryView industry)
        {
            var yards = industry.ProductionLines.Where(l => l.IsShipyard).ToList();
            if (yards.Count == 0 && industry.Pads.Count == 0)
                return;

            ImGui.SeparatorText("Shipyards and launch pads");
            Lead("A shipyard builds hulls up to its slip's mass. A finished hull waits in the yard until a free launch pad can "
                 + "lift it, burning the pad's fuel.");

            if (yards.Count > 0 && BeginList("##yards", 4))
            {
                ImGui.TableSetupColumn("Shipyard", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("Heaviest hull", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableSetupColumn("Refits", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Refit a ship").X + ImGui.GetStyle().FramePadding.X * 2);
                Headers("Heaviest hull", "Refits");
                foreach (var yard in yards)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(yard.Name);
                    ImGui.TableNextColumn();
                    Right(double.IsPositiveInfinity(yard.SlipSize) ? "any" : Mass(yard.SlipSize));
                    Hint("The slip: the heaviest hull this yard can build or refit.");
                    ImGui.TableNextColumn();
                    Right(yard.RefitPointsPerDay > 0 ? $"{yard.RefitPointsPerDay:N0} pts/day" : "none", yard.RefitPointsPerDay > 0 ? null : Dim);
                    Hint("Refit points: the work this yard does on refits each day.");
                    ImGui.TableNextColumn();
                    if (yard.RefitPointsPerDay > 0)
                    {
                        if (ImGui.SmallButton($"Refit a ship##yard-{yard.Id}"))
                            PickLine(place, yard, LineTab.Refit);
                        if (TutorialHighlight.On)
                            TutorialHighlight.Item("production-refit:" + yard.Id);
                    }
                    Hint($"Change a ship in range of {yard.Name} to another design.");
                }
                ImGui.EndTable();
            }

            ImGui.Spacing();
            if (industry.Pads.Count == 0)
            {
                Finances.ColouredText(Styles.OkColor, "No launch pad here: a finished hull cannot leave the yard. Install a launch complex.");
            }
            else if (BeginList("##pads", 4))
            {
                ImGui.TableSetupColumn("Launch pad", ImGuiTableColumnFlags.None, 0.18f);
                ImGui.TableSetupColumn("Lifts up to", ImGuiTableColumnFlags.None, 0.17f);
                ImGui.TableSetupColumn("On the pad", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.3f);
                Headers("Lifts up to");
                for (int i = 0; i < industry.Pads.Count; i++)
                {
                    var pad = industry.Pads[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"Pad {i + 1}");
                    Hint(pad.LaunchFuel.Length > 0 ? $"Burns {pad.LaunchFuel} to lift a ship." : "");
                    ImGui.TableNextColumn();
                    Right(Mass(pad.MaxTonnage));
                    ImGui.TableNextColumn();
                    if (pad.Free)
                        DimText("empty");
                    else
                    {
                        ImGui.TextUnformatted(pad.ShipName.Length > 0 ? pad.ShipName : pad.ShipDesignName);
                        ImGui.SameLine();
                        DimText($"{pad.ShipDesignName}, {Mass(pad.ShipMass)}");
                    }
                    ImGui.TableNextColumn();
                    if (pad.Free)
                        DimText("ready for the next hull");
                    else if (pad.FundsReason.Length > 0)
                        Bad(pad.FundsReason);
                    else if (pad.Reason.Length > 0)
                    {
                        Bad(pad.Reason);
                        Hint($"The launch waits until there is enough {pad.LaunchFuel} here.");
                    }
                    else if (pad.CrewShort)
                    {
                        Finances.ColouredText(Styles.OkColor, "launching short of crew");
                        Hint(pad.CrewWarning);
                    }
                    else
                        ImGui.TextUnformatted("launching");
                }
                ImGui.EndTable();
            }

            var hulls = yards.SelectMany(y => y.Hulls).ToList();
            ImGui.Spacing();
            if (hulls.Count == 0)
            {
                Empty("No finished hull is waiting to launch.");
            }
            else if (BeginList("##hulls", 4))
            {
                ImGui.TableSetupColumn("Waiting to launch", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.15f);
                ImGui.TableSetupColumn("Why it waits", ImGuiTableColumnFlags.None, 0.3f);
                Headers("Mass");
                foreach (var hull in hulls)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(hull.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(hull.DesignName);
                    ImGui.TableNextColumn();
                    Right(Mass(hull.Mass));
                    ImGui.TableNextColumn();
                    if (hull.Reason.Length > 0)
                        Bad(hull.Reason);
                    else
                        DimText("goes on the next free pad");
                }
                ImGui.EndTable();
            }
        }

        private void RecycleSection(int entityId, IndustryView industry)
        {
            ImGui.SeparatorText("Recycling");
            Lead($"Take a ship or warehouse parts apart for {RecycleUi.ReturnFractionText()} of what they took to build. "
                 + "It runs as a job: a ship on a shipyard line, parts on a factory line.");
            var candidates = industry.RecycleShips.Concat(industry.RecycleItems).ToList();
            if (candidates.Count == 0)
            {
                Empty("Nothing to recycle here: no ship of yours in range, and no ship part or installation in the warehouse.");
                return;
            }

            if (BeginList("##recycle", 6))
            {
                float button = ImGui.CalcTextSize("Recycle").X + ImGui.GetStyle().FramePadding.X * 2;
                ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Here", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("Returns", ImGuiTableColumnFlags.None, 0.42f);
                ImGui.TableSetupColumn("Work", ImGuiTableColumnFlags.None, 0.12f);
                ImGui.TableSetupColumn("How many", ImGuiTableColumnFlags.WidthFixed, 96f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, button);
                Headers("Here", "Work");
                foreach (var candidate in candidates)
                {
                    bool ship = RecycleUi.IsShip(candidate);
                    string key = ship ? "ship-" + candidate.ShipEntityId : "item-" + candidate.DesignId;
                    int quantity = 1;
                    if (!ship)
                    {
                        _recycleQuantities.TryGetValue(key, out quantity);
                        quantity = RecycleUi.ClampQuantity(quantity, candidate.Available);
                    }
                    ImGui.PushID(key);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(candidate.Name);
                    ImGui.TableNextColumn();
                    if (ship)
                        DimText("ship");
                    else
                        Right(candidate.Available.ToString("N0"));
                    Hint(ship ? "A ship of yours in transfer range." : "How many are in the warehouse.");
                    ImGui.TableNextColumn();
                    Wrapped(RecycleUi.ReturnsText(RecycleUi.ReturnsForQuantity(candidate.Returns, quantity)));
                    ImGui.TableNextColumn();
                    Right($"{candidate.PointCost * quantity:N0} pts");
                    Hint(PointsHelp);
                    ImGui.TableNextColumn();
                    if (ship)
                        DimText("1");
                    else
                    {
                        ImGui.SetNextItemWidth(-1);
                        if (ImGui.InputInt("##qty", ref quantity))
                            quantity = RecycleUi.ClampQuantity(quantity, candidate.Available);
                        _recycleQuantities[key] = quantity;
                    }
                    ImGui.TableNextColumn();
                    bool can = RecycleUi.CanQueue(candidate);
                    if (!can)
                        ImGui.BeginDisabled();
                    if (ImGui.SmallButton("Recycle") && can && RecycleUi.Command(entityId, candidate, quantity) is { } command)
                        _recycleNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(command));
                    if (!can)
                        ImGui.EndDisabled();
                    Hint(can ? $"Queue a job to take {(ship ? candidate.Name : $"{quantity:N0} {candidate.Name}")} apart." : candidate.Refusal);
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            _recycleNotice.Draw(entityId);
        }

        // ---- Installation queue ------------------------------------------------------------------------

        private void InstallationsDetail(Place place)
        {
            int entityId = place.Entity.Id;
            Heading("Installation queue at " + place.Name);
            if (place.Construction is not { } construction)
                return;
            string where = construction.IsShip ? "hold" : "warehouse";
            DimText($"{construction.PointsPerDay:N0} installation pts/day · {construction.BuildQueue.Count:N0} queued");
            Hint("Installation points: the work done here each day putting installations in place.");
            Lead($"Facilities are put in place here one at a time, top first. A crate from the {where} is mounted; a design "
                 + "that cannot travel as cargo is assembled on site from its inputs.");

            int colonyId = 0;
            if (construction.IsShip)
            {
                var ids = construction.ColoniesInRange.Select(c => c.EntityId).ToList();
                colonyId = ColonyConstructionDisplay.PickedColony(entityId, ids);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Install at");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(220f);
                string label = construction.ColoniesInRange.FirstOrDefault(c => c.EntityId == colonyId)?.Name ?? "no colony in range";
                if (ImGui.BeginCombo("##install-at", label))
                {
                    foreach (var colony in construction.ColoniesInRange)
                    {
                        if (ImGui.Selectable(colony.Name + "##colony" + colony.EntityId, colony.EntityId == colonyId))
                            ColonyConstructionDisplay.PickColony(entityId, colony.EntityId);
                    }
                    ImGui.EndCombo();
                }
                Hint("The colony of yours in transfer range that the next installation goes to.");
            }

            ImGui.SeparatorText("Queue");
            _installEditNotice.Draw(entityId);
            if (construction.BuildQueue.Count == 0)
                Empty("Nothing queued. Mount a crate or assemble a design below.");
            else
                InstallQueue(entityId, construction);

            bool hasColony = !construction.IsShip || colonyId != 0;
            ImGui.SeparatorText("Mount a crate from the " + where);
            if (construction.Crates.Count == 0)
                Empty(construction.IsShip
                    ? "No installation crates in the hold."
                    : "No installation crates in the warehouse. A factory makes them: the Prefab designs under Add a job.");
            else if (BeginList("##crates", 4))
            {
                ImGui.TableSetupColumn("Crate", ImGuiTableColumnFlags.None, 0.45f);
                ImGui.TableSetupColumn("Work", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Takes", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Assemble").X + ImGui.GetStyle().FramePadding.X * 2);
                Headers("Work");
                foreach (var crate in construction.Crates)
                {
                    ImGui.PushID("crate" + crate.ComponentId);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(crate.Name);
                    ImGui.TableNextColumn();
                    Right($"{crate.MountCost:N0} pts");
                    ImGui.TableNextColumn();
                    if (crate.Refusal is { Length: > 0 })
                        DimText("can't here");
                    else
                        ImGui.TextUnformatted(InstallTime(crate.MountCost, construction));
                    Hint(crate.Refusal is { Length: > 0 } ? crate.Refusal : "Alone in the queue, at this place's installation rate.");
                    ImGui.TableNextColumn();
                    bool can = hasColony && crate.Refusal is not { Length: > 0 };
                    if (!can)
                        ImGui.BeginDisabled();
                    if (ImGui.SmallButton("Mount") && can)
                        _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                            ? new AddToConstructionQueueCommand(entityId, crate.DesignId, crate.ComponentId, colonyId)
                            : new AddToConstructionQueueCommand(entityId, crate.DesignId, crate.ComponentId)));
                    if (!can)
                        ImGui.EndDisabled();
                    Hint(!hasColony ? "No colony in transfer range." : crate.Refusal is { Length: > 0 } ? crate.Refusal : $"Add {crate.Name} to the bottom of the queue.");
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }

            ImGui.SeparatorText("Assemble on site");
            if (ObsoleteDesignUi.AnyObsolete(construction.SiteDesigns, s => s.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-sites", ref _hideObsoleteSites);
            var sites = ObsoleteDesignUi.Visible(construction.SiteDesigns, s => s.IsObsolete, _hideObsoleteSites);
            if (sites.Count == 0)
                Empty("No design here has to be assembled on site.");
            else if (BeginList("##sites", 5))
            {
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("Work", ImGuiTableColumnFlags.None, 0.15f);
                ImGui.TableSetupColumn("Takes", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Inputs here", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Assemble").X + ImGui.GetStyle().FramePadding.X * 2);
                Headers("Work");
                foreach (var site in sites)
                {
                    ImGui.PushID("site" + site.DesignId);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(ObsoleteDesignUi.Label(site.Name, site.IsObsolete));
                    ImGui.TableNextColumn();
                    Right($"{site.IndustryPointCosts:N0} pts");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(InstallTime(site.IndustryPointCosts, construction));
                    Hint("Alone in the queue, at this place's installation rate.");
                    ImGui.TableNextColumn();
                    if (site.Refusal is { Length: > 0 })
                        DimText("can't here");
                    else if (site.MissingResources.Count == 0)
                        DimText("on hand");
                    else
                        Wrapped("short of " + string.Join(", ", site.MissingResources));
                    Hint(site.Refusal is { Length: > 0 } ? site.Refusal
                        : site.MissingResources.Count == 0 ? "Every input is here now." : "The job waits for these, taking them as they arrive.");
                    ImGui.TableNextColumn();
                    bool can = hasColony && !site.IsObsolete && site.Refusal is not { Length: > 0 };
                    if (!can)
                        ImGui.BeginDisabled();
                    if (ImGui.SmallButton("Assemble") && can)
                        _installNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                            ? new AddToConstructionQueueCommand(entityId, site.DesignId, null, colonyId)
                            : new AddToConstructionQueueCommand(entityId, site.DesignId)));
                    if (!can)
                        ImGui.EndDisabled();
                    Hint(!hasColony ? "No colony in transfer range."
                        : site.IsObsolete ? ObsoleteDesignUi.QueueRefusal
                        : site.Refusal is { Length: > 0 } ? site.Refusal
                        : $"Add {site.Name} to the bottom of the queue.");
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            _installNotice.Draw(entityId);
        }

        static string InstallTime(long points, ConstructionView construction)
            => construction.PointsPerDay > 0 ? Days((double)points / construction.PointsPerDay) : "never: no installation rate";

        private void InstallQueue(int entityId, ConstructionView construction)
        {
            if (!BeginList("##cons-queue", 5))
                return;
            ImGui.TableSetupColumn("Installation", ImGuiTableColumnFlags.None, 0.32f);
            ImGui.TableSetupColumn("How", ImGuiTableColumnFlags.None, 0.2f);
            ImGui.TableSetupColumn("Progress", ImGuiTableColumnFlags.None, 0.28f);
            ImGui.TableSetupColumn("Done in", ImGuiTableColumnFlags.None, 0.2f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("^ v x").X + ImGui.GetStyle().FramePadding.X * 6 + 4);
            Headers();

            int count = construction.BuildQueue.Count;
            long before = 0;
            for (int i = 0; i < count; i++)
            {
                var job = construction.BuildQueue[i];
                long remaining = Math.Max(0, job.PointCost - job.PointsAccumulated);
                before += remaining;
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(job.Name);
                ImGui.TableNextColumn();
                string how = job.Kind == "Mount" ? "mount a crate" : "assemble";
                DimText(job.TargetName.Length > 0 ? $"{how} on {job.TargetName}" : how);
                ImGui.TableNextColumn();
                ImGui.ProgressBar((float)Math.Clamp(job.Progress, 0, 1), new Vector2(-1, ImGui.GetTextLineHeight()), $"{job.Progress * 100:0}%");
                Hint($"{job.PointsAccumulated:N0} of {job.PointCost:N0} installation points done.");
                ImGui.TableNextColumn();
                if (construction.PointsPerDay > 0)
                    ImGui.TextUnformatted(Days((double)before / construction.PointsPerDay));
                else
                    DimText("never: no rate");
                ImGui.TableNextColumn();

                if (i > 0)
                {
                    if (ImGui.SmallButton("^"))
                        _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(ImGui.GetIO().KeyShift
                            ? new MoveConstructionJobToIndexCommand(entityId, i, 0, job.DesignId, job.ComponentId)
                            : new MoveConstructionJobCommand(entityId, i, MoveUp: true, job.DesignId, job.ComponentId)));
                    Hint("Move up: the top one is worked first. Shift-click: to the top.");
                }
                else
                    ImGui.InvisibleButton("##up", ImGui.CalcTextSize("^") + ImGui.GetStyle().FramePadding * 2);
                ImGui.SameLine(0, 2);
                if (i < count - 1)
                {
                    if (ImGui.SmallButton("v"))
                        _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(ImGui.GetIO().KeyShift
                            ? new MoveConstructionJobToIndexCommand(entityId, i, count - 1, job.DesignId, job.ComponentId)
                            : new MoveConstructionJobCommand(entityId, i, MoveUp: false, job.DesignId, job.ComponentId)));
                    Hint("Move down. Shift-click: to the bottom.");
                }
                else
                    ImGui.InvisibleButton("##down", ImGui.CalcTextSize("v") + ImGui.GetStyle().FramePadding * 2);
                ImGui.SameLine(0, 2);
                if (ImGui.SmallButton("x"))
                    _installEditNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(
                        new RemoveConstructionJobCommand(entityId, i, job.DesignId, job.ComponentId)));
                Hint(job.Kind == "Mount" ? "Take it off the queue. The crate stays in the " + (construction.IsShip ? "hold." : "warehouse.")
                    : "Take it off the queue.");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        // ---- Line: Refit a ship ------------------------------------------------------------------------

        private void RefitTab(Place place, IndustryView industry, ProductionLineView line)
        {
            int entityId = place.Entity.Id;
            if (_refitLineId != line.Id)
            {
                _refitLineId = line.Id;
                _refitShipId = 0;
                ResetRefitParts();
            }
            Lead("Change a ship to another design. The yard takes parts off and mounts new ones from the warehouse, using its refit points.");
            if (line.RefitPointsPerDay <= 0)
            {
                Finances.ColouredText(Styles.OkColor, "This yard has no refit rate, so it cannot refit ships.");
                return;
            }

            ImGui.SeparatorText("1. Which ship");
            if (line.RefitShips.Count == 0)
            {
                Empty($"No ship of yours is in transfer range of {line.Name}. Move a ship here to refit it.");
                return;
            }
            if (BeginList("##refit-ships", 3))
            {
                ImGui.TableSetupColumn("Ship", ImGuiTableColumnFlags.None, 0.5f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Fits the slip", ImGuiTableColumnFlags.None, 0.3f);
                Headers("Mass");
                foreach (var candidate in line.RefitShips)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{candidate.Name}##refit-ship-{candidate.EntityId}", candidate.EntityId == _refitShipId, ImGuiSelectableFlags.SpanAllColumns)
                        && candidate.EntityId != _refitShipId)
                    {
                        _refitShipId = candidate.EntityId;
                        ResetRefitParts();
                    }
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-refit-ship", candidate.EntityId);
                    ImGui.TableNextColumn();
                    Right(Mass(candidate.Mass));
                    ImGui.TableNextColumn();
                    if (candidate.OverSlip)
                    {
                        ImGui.TextUnformatted("no: too heavy");
                        Hint(candidate.SlipReason.Length > 0 ? candidate.SlipReason : "That ship is over this slip.");
                    }
                    else
                        DimText("yes");
                }
                ImGui.EndTable();
            }
            var ship = line.RefitShips.FirstOrDefault(s => s.EntityId == _refitShipId);
            if (ship == null)
            {
                Empty("Pick the ship to refit.");
                return;
            }

            ImGui.SeparatorText("2. Refit to");
            if (ObsoleteDesignUi.AnyObsolete(line.RefitTargets, t => t.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-refit", ref _hideObsoleteRefit);
            if (BeginList("##refit-targets", 4))
            {
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Parts off", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Parts on", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("To build first", ImGuiTableColumnFlags.None, 0.2f);
                Headers("Parts off", "Parts on", "To build first");

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable("Pick the parts by hand##refit-by-hand", _refitTargetId == null, ImGuiSelectableFlags.SpanAllColumns)
                    && _refitTargetId != null)
                    ResetRefitParts();
                Hint("Keep the ship's design and choose below which parts come off and which go on.");
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();

                foreach (var target in ObsoleteDesignUi.Visible(line.RefitTargets, t => t.IsObsolete, _hideObsoleteRefit))
                {
                    var counts = RefitDesignDiff.Compute(target, ship.Parts, line.RefitCargo);
                    int toBuild = counts.Missing.Sum(m => m.Count);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (target.IsObsolete)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable($"{ObsoleteDesignUi.Label(target.Name, target.IsObsolete)}##refit-target-{target.DesignId}",
                            _refitTargetId == target.DesignId, ImGuiSelectableFlags.SpanAllColumns))
                    {
                        _refitTargetId = target.DesignId;
                        _refitKey = null;
                    }
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-refit-target:" + target.DesignId);
                    if (target.IsObsolete)
                        ImGui.EndDisabled();
                    Hint(target.IsObsolete ? ObsoleteDesignUi.QueueRefusal : $"Tick the parts that turn {ship.Name} into a {target.Name}.");
                    ImGui.TableNextColumn();
                    Right(counts.RemoveInstanceIds.Count.ToString("N0"));
                    ImGui.TableNextColumn();
                    Right((counts.MountInstanceIds.Count + toBuild).ToString("N0"));
                    ImGui.TableNextColumn();
                    Right(toBuild.ToString("N0"), toBuild > 0 ? null : Dim);
                }
                ImGui.EndTable();
            }

            var chosen = line.RefitTargets.FirstOrDefault(t => t.DesignId == _refitTargetId);
            RefitDesignDiffResult? diff = chosen == null ? null : RefitDesignDiff.Compute(chosen, ship.Parts, line.RefitCargo);
            if (chosen != null && diff != null)
            {
                string key = ship.EntityId + "|" + chosen.DesignId + "|" + string.Join(",", ship.Parts.Select(p => p.ComponentId))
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

            ImGui.SeparatorText("3. Parts");
            if (chosen != null)
                Lead($"Ticked to match {chosen.Name}. Change a tick to keep or add a part.");
            RefitPartTable("##refit-off", "Remove", $"On {ship.Name}", ship.Parts, _refitRemove, $"{ship.Name} has no parts.");
            ImGui.Spacing();
            RefitPartTable("##refit-on", "Mount", "In the warehouse", line.RefitCargo, _refitMount, "No ship parts in the warehouse here.");

            if (diff is { Missing.Count: > 0 })
            {
                ImGui.Spacing();
                RefitMissing(entityId, industry, diff.Missing);
            }

            ImGui.SeparatorText("4. Queue it");
            long cost = ship.Parts.Where(p => _refitRemove.Contains(p.ComponentId)).Sum(p => p.Cost)
                        + line.RefitCargo.Where(p => _refitMount.Contains(p.ComponentId)).Sum(p => p.Cost);
            var removeIds = ship.Parts.Where(p => _refitRemove.Contains(p.ComponentId)).Select(p => p.ComponentId).ToList();
            var mountIds = line.RefitCargo.Where(p => _refitMount.Contains(p.ComponentId)).Select(p => p.ComponentId).ToList();
            var awaited = diff?.Missing;
            bool hasWork = RefitJobDisplay.HasWork(removeIds, mountIds, awaited);
            ImGui.TextUnformatted($"Work: {cost:N0} refit pts, {Days((double)cost / line.RefitPointsPerDay)} at {line.RefitPointsPerDay:N0} a day"
                                  + (awaited is { Count: > 0 } ? ", once the parts still to build are here." : "."));

            var reasons = new List<string>();
            if (ship.OverSlip)
                reasons.Add((ship.SlipReason.Length > 0 ? ship.SlipReason : "That ship is over this slip.")
                            + $" Ship {Mass(ship.Mass)}, slip {Mass(line.SlipSize)}.");
            if (chosen is { IsObsolete: true })
                reasons.Add(ObsoleteDesignUi.QueueRefusal);
            if (!hasWork)
                reasons.Add("Nothing to change: tick a part to take off or mount.");
            bool blocked = reasons.Count > 0;
            if (blocked)
                ImGui.BeginDisabled();
            if (ImGui.Button($"Queue refit: {ship.Name}{(chosen != null ? " to " + chosen.Name : "")}##refit-queue"))
            {
                _refitNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new QueueShipRefitCommand(
                    entityId, line.Id, ship.EntityId, removeIds, mountIds, chosen?.DesignId,
                    MountDesignIds: RefitJobDisplay.MountDesignIds(awaited))));
                ResetRefitParts();
            }
            if (blocked)
                ImGui.EndDisabled();
            Hint(blocked ? string.Join("\n", reasons) : $"Adds the refit to the bottom of {line.Name}'s queue. {ship.Name} must stay in range.");
            foreach (var reason in reasons)
                Bad(reason);
            _refitNotice.Draw(entityId);
        }

        private void ResetRefitParts()
        {
            _refitTargetId = null;
            _refitKey = null;
            _refitRemove.Clear();
            _refitMount.Clear();
        }

        /// <summary>One list of parts with a tick column: the ship's parts to take off, or the warehouse's to mount.</summary>
        private static void RefitPartTable(string id, string action, string title, IReadOnlyList<RefitPartView> parts, HashSet<int> ticked, string empty)
        {
            if (parts.Count == 0)
            {
                Empty(empty);
                return;
            }
            if (!BeginList(id, 4))
                return;
            ImGui.TableSetupColumn(action, ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize(action).X + 8);
            ImGui.TableSetupColumn(title, ImGuiTableColumnFlags.None, 0.6f);
            ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.2f);
            ImGui.TableSetupColumn("Work", ImGuiTableColumnFlags.None, 0.2f);
            Headers("Mass", "Work");
            foreach (var part in parts.OrderByDescending(p => ticked.Contains(p.ComponentId)))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                bool on = ticked.Contains(part.ComponentId);
                if (ImGui.Checkbox($"##{id}-{part.ComponentId}", ref on))
                {
                    if (on)
                        ticked.Add(part.ComponentId);
                    else
                        ticked.Remove(part.ComponentId);
                }
                ImGui.TableNextColumn();
                Coloured(part.Name, on ? null : Dim);
                ImGui.TableNextColumn();
                Right(Mass(part.Mass), on ? null : Dim);
                ImGui.TableNextColumn();
                Right($"{part.Cost:N0} pts", on ? null : Dim);
            }
            ImGui.EndTable();
        }

        /// <summary>The parts the target needs that are nowhere here, and the button that queues them on the lines that make them.</summary>
        private void RefitMissing(int entityId, IndustryView industry, IReadOnlyList<RefitMissingPartView> missing)
        {
            ImGui.TextUnformatted("Not here yet: the refit is queued now and waits for them");
            var buildable = new List<(RefitMissingPartView Part, string LineId, int Batches)>();
            if (BeginList("##refit-missing", 4))
            {
                ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Needed", ImGuiTableColumnFlags.None, 0.15f);
                ImGui.TableSetupColumn("Queued here", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Made on", ImGuiTableColumnFlags.None, 0.25f);
                Headers("Needed", "Queued here");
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
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(part.Name);
                    ImGui.TableNextColumn();
                    Right(part.Count.ToString("N0"));
                    ImGui.TableNextColumn();
                    Right(queued.ToString("N0"), queued > 0 ? null : Dim);
                    ImGui.TableNextColumn();
                    if (maker != null)
                        ImGui.TextUnformatted(maker.Name);
                    else
                    {
                        ImGui.TextUnformatted("no line here");
                        Hint("Nothing here makes it: bring one in (Stock & Logistics) or buy it (Market).");
                    }
                }
                ImGui.EndTable();
            }
            if (buildable.Count == 0)
                ImGui.BeginDisabled();
            if (ImGui.Button("Queue the missing parts"))
            {
                foreach (var (part, lineId, batches) in buildable)
                    JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(entityId, lineId, part.DesignId, batches, false, false), ref _fixRefusal);
            }
            if (buildable.Count == 0)
                ImGui.EndDisabled();
            Hint(buildable.Count == 0 ? "They are already queued, or nothing here makes them."
                : "Queue enough of each on the line named, counting what is already queued.");
        }

        // ---- Line: Upgrade facility --------------------------------------------------------------------

        private void UpgradeTab(Place place, ProductionLineView line)
        {
            int entityId = place.Entity.Id;
            Lead("Replace this line's facility with another design of the same kind. The work goes on the installation queue; the "
                 + "line keeps working until it is done, then its jobs move to the new facility.");
            if (line.FacilityDesignName.Length > 0)
                ImGui.TextUnformatted("Now: " + line.FacilityDesignName);
            _upgradeNotice.Draw(entityId);
            if (line.UpgradeInProgress)
            {
                ImGui.TextUnformatted(line.UpgradeReason);
                if (place.Construction != null && ImGui.SmallButton("Show the installation queue"))
                    PickInstallations(place);
                return;
            }
            if (line.UpgradeTargets.Count == 0)
            {
                Empty(line.UpgradeReason);
                return;
            }

            ImGui.SeparatorText("1. Upgrade to");
            if (ObsoleteDesignUi.AnyObsolete(line.UpgradeTargets, t => t.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-upgrades", ref _hideObsoleteUpgrades);
            double rate = place.Construction?.PointsPerDay ?? 0;
            if (BeginList("##upgrade-targets", 4))
            {
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("How", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableSetupColumn("Takes", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Can it start", ImGuiTableColumnFlags.None, 0.2f);
                Headers();
                foreach (var target in ObsoleteDesignUi.Visible(line.UpgradeTargets, t => t.IsObsolete, _hideObsoleteUpgrades))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (target.IsObsolete)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable($"{ObsoleteDesignUi.Label(target.Name, target.IsObsolete)}##upgrade-{target.DesignId}",
                            target.DesignId == _upgradeDesignId, ImGuiSelectableFlags.SpanAllColumns))
                        _upgradeDesignId = target.DesignId;
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-upgrade:" + target.DesignId);
                    if (target.IsObsolete)
                        ImGui.EndDisabled();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(target.Kind == "Mount" ? "mount a crate" : "assemble here");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(rate > 0 ? Days(target.PointCost / rate) : $"{target.PointCost:N0} pts");
                    Hint($"{target.PointCost:N0} installation points, at {rate:N0} a day with nothing ahead of it in the queue.");
                    ImGui.TableNextColumn();
                    if (target.Reason.Length > 0)
                    {
                        ImGui.TextUnformatted("no");
                        Hint(target.Reason);
                    }
                    else
                        DimText("yes");
                }
                ImGui.EndTable();
            }

            var selected = line.UpgradeTargets.FirstOrDefault(t => t.DesignId == _upgradeDesignId && !t.IsObsolete);
            if (selected == null)
            {
                Empty("Pick a design to compare it with the facility here.");
                return;
            }

            ImGui.SeparatorText("2. What changes");
            if (selected.Changes.Count == 0)
                Empty($"{selected.Name} has the same stats as the facility here.");
            else if (BeginList("##upgrade-changes", 3))
            {
                ImGui.TableSetupColumn("Stat", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("After", ImGuiTableColumnFlags.None, 0.3f);
                Headers("Now", "After");
                foreach (var change in selected.Changes)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(change.Name);
                    ImGui.TableNextColumn();
                    Right(StatText(change.Old, change.Unit));
                    ImGui.TableNextColumn();
                    // BetterDirection 0: no colour, the stat has no clear better side.
                    int better = Math.Sign(change.New - change.Old) * change.BetterDirection;
                    Right(StatText(change.New, change.Unit), better > 0 ? Styles.GoodColor : better < 0 ? Styles.BadColor : null);
                    if (better != 0)
                        Hint(better > 0 ? "Better than now." : "Worse than now.");
                }
                ImGui.EndTable();
            }

            ImGui.SeparatorText("3. What it uses");
            if (selected.Kind == "Mount")
                Wrapped($"A {selected.Name} crate from the warehouse, and {selected.PointCost:N0} installation points.");
            else if (BeginList("##upgrade-costs", 3))
            {
                ImGui.TableSetupColumn("Input", ImGuiTableColumnFlags.None, 0.5f);
                ImGui.TableSetupColumn("Needs", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableSetupColumn("Here now", ImGuiTableColumnFlags.None, 0.25f);
                Headers("Needs", "Here now");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Work");
                ImGui.TableNextColumn();
                Right($"{selected.PointCost:N0} pts");
                ImGui.TableNextColumn();
                Right(rate > 0 ? $"{rate:N0} a day" : "-", Dim);
                foreach (var cost in selected.Costs)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cost.Name);
                    ImGui.TableNextColumn();
                    Right(cost.PerUnit.ToString("N0"));
                    ImGui.TableNextColumn();
                    bool isShort = cost.Available < cost.PerUnit;
                    Right(isShort ? $"{cost.Available:N0}, {cost.PerUnit - cost.Available:N0} short" : cost.Available.ToString("N0"),
                        isShort ? Styles.BadColor : null);
                }
                ImGui.EndTable();
            }

            ImGui.Spacing();
            bool blocked = selected.Reason.Length > 0;
            if (blocked)
                ImGui.BeginDisabled();
            if (ImGui.Button($"Queue the upgrade to {selected.Name}{(rate > 0 ? $" ({Days(selected.PointCost / rate)})" : "")}##upgrade-queue"))
            {
                _upgradeNotice.Watch(entityId, _uiState.GameClient?.SubmitCommandAsync(new UpgradeFacilityCommand(entityId, line.Id, selected.DesignId)));
                _upgradeDesignId = null;
            }
            if (blocked)
                ImGui.EndDisabled();
            Hint(blocked ? selected.Reason : "Adds it to the bottom of this place's installation queue.");
            if (blocked)
                Bad(selected.Reason);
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
