using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>The lines of one place as lanes of job cards, and the same jobs as a schedule.</summary>
    public partial class ProductionPanel
    {
        const string JobPayload = "PROD_JOB";
        static readonly Vector2 CardSize = new(214, 148);
        string? _dragLineId;
        int _dragIndex = -1;

        private void Board(Place place, IClientGalaxy galaxy)
        {
            int entityId = place.Entity.Id;
            if (place.IsColony && place.Industry is { } industry && industry.IndustryHeadName is not { Length: > 0 })
            {
                string? noSeat = place.Entity.GetView<ColonyView>()?.IndustrySeatRefusal;
                if (Kit.Callout("head-callout", Kit.Glyph.Person, Kit.Warning, $"Nobody runs industry at {place.Name}",
                        "A job short of an input waits until you queue that input yourself, and the Make stock targets do nothing. "
                        + "An industry head does both for you." + (noSeat == null ? "" : " " + noSeat),
                        noSeat == null ? "Appoint a head" : null, noSeat == null ? $"industry-seat:{entityId}" : null))
                    IndustrySeatDisplay.OpenChooser(entityId);
                IndustrySeatDisplay.DrawRefusalLine(ref _seatRefusal);
            }
            JobQueueRefusal.DrawRefusal(ref _fixRefusal);

            if (place.Lines.Count > 0)
            {
                var farms = place.Lines.Where(l => l.Farm != null).ToList();
                int others = place.Lines.Count - farms.Count;
                string counts = others == 0 ? "" : others == 1 ? " · 1 line" : $" · {others} lines";
                Kit.Eyebrow(_waitingOnly ? "Lines with a job waiting" : "Production" + counts + (farms.Count == 0 ? "" : " · " + FarmCount(farms.Count)));
                foreach (var line in place.Lines)
                {
                    if (line.Farm != null)
                    {
                        // The farms share one card, where the first of them stands. They take no jobs, so none waits.
                        if (!_waitingOnly && line == farms[0])
                            FarmCard(place, farms);
                    }
                    else if (!_waitingOnly || line.Jobs.Any(Waiting))
                        Lane(place, line);
                }
            }

            if (place.Construction is { } construction && !_waitingOnly)
            {
                Kit.Eyebrow("Installations");
                InstallLane(place, construction);
            }

            if (place.Industry is { } facilities && !_waitingOnly)
            {
                Kit.Eyebrow("Facilities");
                FacilityStrip(place, facilities);
            }
        }

        // ---- A line --------------------------------------------------------------------------------------------------

        private void Lane(Place place, ProductionLineView line)
        {
            var (colour, glyph) = LineLook(line);
            var (state, stateColour) = LineState(line);
            if (!Kit.BeginCard("lane-" + line.Id, colour))
            {
                Kit.EndCard();
                return;
            }

            Kit.IconTile(glyph, colour, 40);
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            Kit.Title(line.Name);
            ImGui.SameLine(0, 10);
            Kit.Pill(state, stateColour);
            float headerRight = ImGui.GetItemRectMax().X;
            if (ZeroGUi.LineBadge(line) is { Length: > 0 } badge)
            {
                ImGui.SameLine(0, 6);
                Kit.Pill(badge, Kit.Violet);
                headerRight = ImGui.GetItemRectMax().X;
                Kit.Tip(ZeroGUi.LineTip(line));
            }
            double rate = LineRate(line);
            string facts = rate > 0 ? $"{rate:N0} industry pts/day" : "no rate";
            if (line.FacilityDesignName.Length > 0 && line.FacilityDesignName != line.Name)
                facts += " · " + line.FacilityDesignName;
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small(facts);
            headerRight = Math.Max(headerRight, ImGui.GetItemRectMax().X);
            Kit.Tip(PointsHelp);

            // Actions on the right of the header.
            float addW = Kit.Measure("Add job", Kit.BodyPx).X + Kit.BodyPx + 32;
            float refitW = line.IsShipyard && line.RefitPointsPerDay > 0 ? Kit.Measure("Refit", Kit.BodyPx).X + Kit.BodyPx + 32 : 0;
            float upgradeW = line.UpgradeTargets.Count > 0 || line.UpgradeInProgress ? Kit.Measure("Upgrade", Kit.BodyPx).X + Kit.BodyPx + 32 : 0;
            float total = addW + (refitW > 0 ? refitW + 8 : 0) + (upgradeW > 0 ? upgradeW + 8 : 0);
            // A yard's slip goes before them: in fewer words where the header is tight, under the name where there is no room at all.
            bool slipShort = false, slipInRow = false;
            if (line.IsShipyard)
            {
                float room = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - 16 - total - 8 - 10 - headerRight;
                slipShort = LaunchLimitUi.SlipWidth(line.SlipSize) > room;
                float slipW = LaunchLimitUi.SlipWidth(line.SlipSize, slipShort);
                slipInRow = slipW <= room;
                if (slipInRow)
                    total += slipW + 8;
                else
                    LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line));
            }
            ImGui.EndGroup();
            ImGui.SameLine(ImGui.GetWindowWidth() - total - 16);
            // SameLine goes back to the top of the row, so each button is put at this height.
            float buttonY = ImGui.GetCursorPosY() + 4;
            ImGui.SetCursorPosY(buttonY);
            if (slipInRow)
            {
                LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line), slipShort);
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(buttonY);
            }
            if (upgradeW > 0)
            {
                if (Kit.Button($"Upgrade##up-{line.Id}", Kit.Tone.Secondary, Kit.Glyph.Up))
                    Go(Page.Upgrade, line);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("production-upgrade-open:" + line.Id);
                Kit.Tip(line.UpgradeInProgress ? line.UpgradeReason : $"Replace {line.Name}'s facility with another design.");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(buttonY);
            }
            if (refitW > 0)
            {
                if (Kit.Button($"Refit##refit-{line.Id}", Kit.Tone.Secondary, Kit.Glyph.Wrench))
                    Go(Page.Refit, line);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("production-refit:" + line.Id);
                Kit.Tip("Change a ship in range to another design.");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(buttonY);
            }
            bool add = Kit.Button($"Add job##add-{line.Id}", Kit.Tone.Primary, Kit.Glyph.Plus);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-new-job:" + line.Id);
            Kit.Tip($"Choose something for {line.Name} to make.");
            if (add)
                Go(Page.Catalog, line);

            ImGui.Dummy(new Vector2(0, 2));
            if (line.RepeatBonus > 0)
            {
                Kit.Small($"Practised: {line.RepeatItemName} +{line.RepeatBonus * 100:0.#}%", Kit.Success);
                Kit.Tip("Repeat-job efficiency: each batch of the same recipe in a row adds 2.5% throughput on this line, up to 25%.\nFinishing another recipe retools the line; each idle day loses one batch of practice.");
            }
            if (line.Jobs.Count == 0)
            {
                // An idle line is a slim dashed slot that adds a job.
                var at = ImGui.GetCursorScreenPos();
                var size = new Vector2(ImGui.GetContentRegionAvail().X, 40);
                bool addIdle = ImGui.InvisibleButton("##idle-" + line.Id, size);
                bool hover = ImGui.IsItemHovered();
                var dl = ImGui.GetWindowDrawList();
                if (hover)
                    dl.AddRectFilled(at, at + size, Kit.U32(Kit.Alpha(colour, 0.06f)), 8f);
                Kit.DashedRect(dl, at, at + size, Kit.U32(hover ? colour : Kit.Line), 6f, 1.2f);
                string text = $"{line.Name} is idle · add a job";
                var ts = Kit.Measure(text, Kit.SmallPx);
                var centre = at + size * 0.5f;
                Kit.DrawGlyph(dl, Kit.Glyph.Plus, centre - new Vector2(ts.X * 0.5f + 10, 0), 11, Kit.U32(hover ? colour : Kit.Faint));
                Kit.TextAt(centre - ts * 0.5f + new Vector2(4, 0), text, hover ? Kit.Text : Kit.Faint, Kit.SmallPx);
                if (addIdle)
                    Go(Page.Catalog, line);
            }
            else
                Belt(place, line, colour);
            Kit.EndCard();
        }

        /// <summary>
        /// Every farm of the colony on one card: farms grow food on their own into one store, take no jobs and are paused together. How
        /// many there are, the state and what comes of it, Pause or Resume on the right as a line's buttons are, then across the card today's growth of them all against what it could be, and the food
        /// in store against where the farms stop.
        /// </summary>
        private void FarmCard(Place place, IReadOnlyList<ProductionLineView> farms)
        {
            if (!Kit.BeginCard("farms", Kit.Success))
            {
                Kit.EndCard();
                return;
            }
            const float header = 40, meters = 24, gap = 24, text = header + 12;
            var at = ImGui.GetCursorScreenPos();
            float width = ImGui.GetContentRegionAvail().X;
            var food = new FarmFigures(Together(farms.Select(l => l.Farm!).ToList()), place.Entity.GetView<ColonyNeedsView>()?.FoodPerDay ?? 0);
            var farm = food.Farm;
            var colour = FarmStatusColour(farm.Status);

            bool resume = farm.Paused;
            string label = (resume ? "Resume" : "Pause") + (farms.Count > 1 ? " all" : "");
            float buttonW = Kit.Measure(label, Kit.BodyPx).X + Kit.BodyPx + 32;
            float textW = width - text - buttonW - 12;
            Kit.IconTile(Kit.Glyph.Sun, Kit.Success, header);
            float pillW = Kit.Measure(farm.Status, Kit.SmallPx).X + 16;
            string name = Kit.Fit(farms.Count == 1 ? "1 Farm" : $"{farms.Count} Farms", textW - pillW - 10, Kit.TitlePx);
            Kit.TextAt(at + new Vector2(text, 1), name, Kit.Text, Kit.TitlePx);
            ImGui.SetCursorScreenPos(at + new Vector2(text + Kit.Measure(name, Kit.TitlePx).X + 10, 1));
            Kit.Pill(farm.Status, colour);
            Kit.TextFit(at + new Vector2(text, 24), food.Outlook, textW, food.RunsDown ? Kit.Warning : Kit.Muted, Kit.SmallPx);

            ImGui.SetCursorScreenPos(at + new Vector2(width - buttonW, (header - 32) / 2));
            if (Kit.Button(label + "##farms", resume ? Kit.Tone.Primary : Kit.Tone.Secondary, resume ? Kit.Glyph.Play : Kit.Glyph.Pause, buttonW, 32))
                JobQueueRefusal.Submit(_uiState, new SetFarmsPausedCommand(place.Entity.Id, !resume), ref _fixRefusal);
            bool onButton = ImGui.IsItemHovered();
            Kit.Tip(resume ? $"Start every farm at {place.Name} again." : $"Stop every farm at {place.Name}.\nThey then use no water or power.");

            float half = (width - gap) / 2;
            var row = at + new Vector2(0, header + 12);
            Meter(row, "Growing", $"{food.Amount(farm.CurrentPerDay)} of {food.AmountUnit(farm.MaxPerDay)} a day", farm.CurrentPerDay, farm.MaxPerDay, colour);
            Meter(row + new Vector2(half + gap, 0), farm.FoodName + " in store", $"{food.Amount(farm.FoodStock)} of {food.AmountUnit(farm.FoodCap)}", farm.FoodStock, farm.FoodCap, Kit.Teal);
            ImGui.SetCursorScreenPos(at);
            ImGui.Dummy(new Vector2(width, header + 12 + meters));
            Kit.EndCard();
            if (!onButton)
                FarmTip(place, farms, food);

            void Meter(Vector2 p, string what, string value, double have, double full, Vector4 tone)
            {
                float valueW = Kit.Measure(value, Kit.SmallPx).X;
                Kit.TextFit(p, what, half - valueW - 10, Kit.Faint, Kit.SmallPx);
                Kit.TextAt(p + new Vector2(half - valueW, 0), value, Kit.Text, Kit.SmallPx);
                Kit.DrawBar(ImGui.GetWindowDrawList(), p + new Vector2(0, 18), new Vector2(half, 6), full > 0 ? (float)(have / full) : 0, tone);
            }
        }

        static string FarmCount(int count) => count == 1 ? "1 farm" : $"{count} farms";

        /// <summary>A colony's farms as one: their growth added up. The state, the switch and the store are the colony's, the same for each.</summary>
        internal static PassiveFarmView Together(IReadOnlyList<PassiveFarmView> farms)
            => farms[0] with { CurrentPerDay = farms.Sum(f => f.CurrentPerDay), MaxPerDay = farms.Sum(f => f.MaxPerDay) };

        /// <summary>The whole card's tooltip: food grown (by kind, where there are several) against food eaten, the store, and what to do.</summary>
        private static void FarmTip(Place place, IReadOnlyList<ProductionLineView> farms, FarmFigures food)
        {
            var farm = food.Farm;
            if (!Kit.BeginBarTip($"{farm.FoodName} in store at {place.Name}", food.AmountUnit(farm.FoodStock), food.RunsDown ? Kit.Warning : null))
                return;
            // Growing and eating on one scale, so that the longer bar wins.
            double most = Math.Max(food.Eaten, farm.MaxPerDay);
            float Share(double kg) => most > 0 ? (float)(kg / most) : 0;
            Kit.BarTipRow(farms.Count == 1 ? "1 farm grows" : $"{farms.Count} farms grow", food.AmountUnit(farm.CurrentPerDay) + " a day", Share(farm.CurrentPerDay));
            var kinds = farms.GroupBy(l => l.FacilityDesignName.Length > 0 ? l.FacilityDesignName : l.Name).OrderByDescending(k => k.Count()).ToList();
            if (kinds.Count > 1)
                foreach (var kind in kinds.Take(5))
                {
                    double grows = kind.Sum(l => l.Farm!.CurrentPerDay);
                    Kit.BarTipRow($"{kind.Count()} x {kind.Key}", food.AmountUnit(grows) + " a day", Share(grows), faint: true);
                }
            Kit.BarTipRow("People eat", food.AmountUnit(food.Eaten) + " a day", Share(food.Eaten), food.RunsDown ? Kit.Warning : null);
            Kit.EndBarTip(food.Advice, $"Farms stop at {food.AmountUnit(farm.FoodCap)} in store. They stop at the Make target in the {farm.FoodName} stock rule.");
        }

        /// <summary>The farms' figures in one unit, tonnes or kilograms by the size of the store, and what they mean for the colony.</summary>
        internal sealed record FarmFigures(PassiveFarmView Farm, double Eaten)
        {
            bool Tonnes => Math.Max(Farm.FoodCap, Farm.MaxPerDay) >= 1000;

            public string Amount(double kg)
            {
                double value = Tonnes ? kg / 1000 : kg;
                return value.ToString(value >= 100 ? "N0" : value >= 1 ? "0.#" : value >= 0.1 ? "0.##" : "0.###");
            }

            public string AmountUnit(double kg) => Amount(kg) + (Tonnes ? " t" : " kg");

            double Net => Farm.CurrentPerDay - Eaten;

            /// <summary>The people eat from the store faster than the farms fill it, and not because it is full.</summary>
            public bool RunsDown => Farm.Status != PassiveFarmStatus.AtCap && Net < 0;

            /// <summary>What happens to the store at this rate, in a few words.</summary>
            public string Outlook
            {
                get
                {
                    if (Farm.Status == PassiveFarmStatus.AtCap)
                        return "The store is full";
                    if (RunsDown)
                        return Farm.FoodStock > 0 ? $"{Farm.FoodName} runs out in {Days(Farm.FoodStock / -Net)}" : $"No {Farm.FoodName} left";
                    return Net > 0 ? $"Store full in {Days(Math.Max(0, Farm.FoodCap - Farm.FoodStock) / Net)}" : "The store holds steady";
                }
            }

            /// <summary>Why, and what to do about it.</summary>
            public string Advice => Farm.Status switch
            {
                PassiveFarmStatus.Paused => "Paused farms use no water or power. Resume them to grow again.",
                PassiveFarmStatus.NoPower => "Farms run on life support power, and there is none. Add power.",
                PassiveFarmStatus.WaitingOnWater => "Short of water: farms use as much water as the food they grow.",
                PassiveFarmStatus.AtCap => "The farms now only replace what is eaten.",
                _ => RunsDown ? "People eat more than the farms grow. Build another farm or bring food in." : "Farms fill the store on their own. They need no jobs.",
            };
        }

        static Vector4 FarmStatusColour(string status) => status switch
        {
            PassiveFarmStatus.Growing => Kit.Success,
            PassiveFarmStatus.AtCap => Kit.Accent,
            PassiveFarmStatus.WaitingOnWater => Kit.Warning,
            PassiveFarmStatus.NoPower => Kit.Danger,
            _ => Kit.Muted,
        };

        /// <summary>The line's jobs left to right in the order they get points, joined by arrows like a conveyor.</summary>
        private void Belt(Place place, ProductionLineView line, Vector4 colour)
        {
            var slots = Schedule(line);
            var visible = Enumerable.Range(0, line.Jobs.Count).Where(i => !_waitingOnly || Waiting(line.Jobs[i])).ToList();
            float height = CardSize.Y + 16;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##belt-" + line.Id, new Vector2(0, height), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar))
            {
                var dl = ImGui.GetWindowDrawList();
                var origin = ImGui.GetCursorScreenPos();
                float beltY = origin.Y + CardSize.Y * 0.5f;
                float beltEnd = origin.X + visible.Count * (CardSize.X + 30) + 70;
                Kit.DashedRect(dl, new Vector2(origin.X, beltY), new Vector2(beltEnd, beltY + 0.01f), Kit.U32(Kit.Alpha(colour, 0.35f)), 5f, 1.5f);
                for (int n = 0; n < visible.Count; n++)
                {
                    int i = visible[n];
                    if (n > 0)
                    {
                        ImGui.SameLine(0, 0);
                        var p = ImGui.GetCursorScreenPos();
                        dl.AddCircleFilled(p + new Vector2(15, CardSize.Y * 0.5f), 9, Kit.U32(Kit.Canvas));
                        Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, p + new Vector2(15, CardSize.Y * 0.5f), 12, Kit.U32(Kit.Alpha(colour, 0.9f)));
                        ImGui.Dummy(new Vector2(30, CardSize.Y));
                        ImGui.SameLine(0, 0);
                    }
                    JobCard(place, line, i, slots[i], colour);
                }
                ImGui.SameLine(0, 16);
                var at = ImGui.GetCursorScreenPos();
                var addSize = new Vector2(54, CardSize.Y);
                bool add = ImGui.InvisibleButton("##belt-add", addSize);
                bool hover = ImGui.IsItemHovered();
                Kit.DashedRect(dl, at, at + addSize, Kit.U32(hover ? Kit.Accent : Kit.Line), 6f, 1.2f);
                dl.AddCircleFilled(at + addSize * 0.5f, 13, Kit.U32(hover ? Kit.Alpha(Kit.Accent, 0.2f) : Kit.Canvas));
                Kit.DrawGlyph(dl, Kit.Glyph.Plus, at + addSize * 0.5f, 14, Kit.U32(hover ? Kit.Accent : Kit.Muted));
                Kit.Tip($"Add a job at the end of {line.Name}'s queue.");
                if (add)
                    Go(Page.Catalog, line);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                _dragIndex = -1;
        }

        private void JobCard(Place place, ProductionLineView line, int index, Slot slot, Vector4 colour)
        {
            int entityId = place.Entity.Id;
            var job = line.Jobs[index];
            var (word, stateColour) = JobState(job);
            bool waits = Waiting(job) || job.FundsReason.Length > 0;
            bool clicked = Kit.BeginTile("##job-" + job.JobId, CardSize, out var min, out bool hovered,
                selected: _page == Page.Job && _jobId == job.JobId, accent: waits ? Kit.Danger : word == "Working" ? Kit.Success : null);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-job:" + job.JobId);

            // Drag a card onto another to move it there in the queue.
            if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceNoPreviewTooltip))
            {
                _dragLineId = line.Id;
                _dragIndex = index;
                ImGui.SetDragDropPayload(JobPayload, IntPtr.Zero, 0);
                ImGui.EndDragDropSource();
            }
            bool dragging = ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left);
            if (ImGui.BeginDragDropTarget())
            {
                bool right = ImGui.GetMousePos().X > min.X + CardSize.X * 0.5f;
                var accepted = ImGui.AcceptDragDropPayload(JobPayload, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
                bool over;
                unsafe { over = accepted.NativePtr != null; }
                if (over && _dragLineId == line.Id && _dragIndex >= 0 && _dragIndex != index)
                {
                    float x = right ? min.X + CardSize.X + 15 : min.X - 15;
                    ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + CardSize.Y), Kit.U32(Kit.Accent), 3f);
                    if (accepted.IsDelivery())
                    {
                        int to = ShipDesignUi.DropIndex(_dragIndex, index, right);
                        int delta = to - _dragIndex;
                        if (delta != 0)
                            _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, line.Jobs[_dragIndex].JobId, delta));
                        _dragIndex = -1;
                    }
                }
                ImGui.EndDragDropTarget();
            }
            if (clicked && !dragging)
                Go(Page.Job, line, job);
            // A short job also says its bottlenecks: the shortage, and making, spare stock and buying side by side.
            Kit.Tip(string.Concat(job.MissingInputs.Where(m => m.Bottleneck.Length > 0).Select(m => m.Bottleneck + "\n"))
                + "Click for the whole job. Drag to move it in the queue.");

            var dl = ImGui.GetWindowDrawList();
            float pad = 14;
            float inner = CardSize.X - pad * 2;
            if (_dragIndex == index && _dragLineId == line.Id)
                dl.AddRectFilled(min, min + CardSize, Kit.U32(Kit.Alpha(Kit.Canvas, 0.55f)), 12f);

            Kit.TextAt(min + new Vector2(pad, 12), $"#{index + 1}", Kit.Faint, Kit.SmallPx);
            // The state as a small dot and word, top right.
            var wordSize = Kit.Measure(word, Kit.SmallPx);
            var wordAt = new Vector2(min.X + CardSize.X - pad - wordSize.X, min.Y + 12);
            dl.AddCircleFilled(wordAt + new Vector2(-8, wordSize.Y * 0.5f), 3.5f, Kit.U32(stateColour));
            Kit.TextAt(wordAt, word, stateColour, Kit.SmallPx);

            Kit.TextFit(min + new Vector2(pad, 30), JobName(job), inner, Kit.Text, Kit.BodyPx + 1);
            string count = Count(job);
            Kit.TextFit(min + new Vector2(pad, 50), count.Length > 0 ? count : job.IsRefit ? "refit" : "recycling", inner, Kit.Muted, Kit.SmallPx);

            if (waits)
            {
                var at = min + new Vector2(pad, 76);
                Kit.DrawGlyph(dl, Kit.Glyph.Warning, at + new Vector2(8, 8), 15, Kit.U32(Kit.Danger));
                Kit.TextFit(at + new Vector2(22, 0), WaitText(job), inner - 22, Kit.Danger, Kit.SmallPx);
                if (job.MissingInputs.FirstOrDefault() is { } input)
                {
                    ImGui.SetCursorScreenPos(min + new Vector2(pad, CardSize.Y - 40));
                    Fix(place, input, $"card-{job.JobId}", inner, true);
                }
            }
            else
            {
                float fraction = (float)Math.Clamp(job.PercentComplete / 100.0, 0, 1);
                var ringCentre = min + new Vector2(pad + 26, 100);
                Kit.DrawRing(dl, ringCentre, fraction, 26, 5, word == "Working" ? Kit.Success : Kit.Faint, $"{job.PercentComplete:0}%", Kit.SmallPx);
                var textAt = min + new Vector2(pad + 64, 80);
                Kit.TextAt(textAt, "Done in", Kit.Faint, Kit.SmallPx);
                Kit.TextFit(textAt + new Vector2(0, 16), Eta(slot).Replace("about ", ""), inner - 64, Kit.Text, Kit.BodyPx + 1);
                Kit.TextFit(textAt + new Vector2(0, 36), $"{job.ProductionPointsLeft:N0} pts on this item", inner - 64, Kit.Faint, Kit.SmallPx);
            }

            // Cancel, on the card under the pointer.
            if (hovered || ImGui.IsPopupOpen("##cancel-job"))
            {
                ImGui.SetCursorScreenPos(min + new Vector2(CardSize.X - 30, CardSize.Y - 30));
                if (Kit.IconButton("##cancel-" + job.JobId, Kit.Glyph.Cross, "Cancel this job (asks first).", Kit.Danger, 22))
                    AskCancel(entityId, line, job);
            }
            Kit.EndTile(min, CardSize);
        }

        /// <summary>
        /// The one thing that fixes a short input here: queue it on the line that makes it, say it is already coming,
        /// or send the player to Stock or the Market.
        /// </summary>
        private void Fix(Place place, MissingInputView input, string id, float width = 0, bool compact = false)
        {
            int entityId = place.Entity.Id;
            float px = compact ? Kit.SmallPx : Kit.BodyPx;
            float h = compact ? 26 : 0;
            if (input.CanBuild && input.QueueQuantity > 0)
            {
                var maker = place.Lines.FirstOrDefault(l => l.Id == input.LineId)?.Constructibles.FirstOrDefault(d => d.DesignId == input.DesignId);
                long units = input.QueueQuantity * (long)Math.Max(1, maker?.OutputAmount ?? 1);
                if (Kit.Button($"Make {units:N0} {input.Name}##fix-{id}", Kit.Tone.Primary, Kit.Glyph.Plus, width, h, px: px))
                    JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(entityId, input.LineId, input.DesignId, input.QueueQuantity, false, false), ref _fixRefusal);
                Kit.Tip($"Queue {input.Name} on {input.LineName} here: {input.Short:N0} short for the current item.");
            }
            else if (input.CanBuild)
            {
                Kit.Pill($"{input.Queued:N0} coming", Kit.Accent, glyph: Kit.Glyph.Clock);
                Kit.Tip($"Jobs already queued here will make {input.Queued:N0} {input.Name}; this job takes it as it arrives.");
            }
            else
            {
                float half = width > 0 ? (width - 8) * 0.5f : 0;
                if (Kit.Button($"Bring in##fix-stock-{id}", Kit.Tone.Secondary, Kit.Glyph.Box, half, h, px: px))
                    StockPanel.GetInstance().Open(entityId);
                Kit.Tip($"No line here can make {input.Name}. Stock & Logistics moves goods between your colonies and ships.");
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Buy##fix-buy-{id}", Kit.Tone.Secondary, null, half, h, px: px))
                    MarketPanel.GetInstance().Open(entityId);
                Kit.Tip($"No line here can make {input.Name}. Market buys goods from offices you can trade with.");
            }
        }

        // ---- Installations and facilities on the board -----------------------------------------------------------------

        private void InstallLane(Place place, ConstructionView construction)
        {
            if (!Kit.BeginCard("lane-install", Kit.Warning))
            {
                Kit.EndCard();
                return;
            }
            Kit.IconTile(Kit.Glyph.Box, Kit.Warning, 40);
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            Kit.Title("Installation queue");
            ImGui.SameLine(0, 10);
            Kit.Pill(construction.BuildQueue.Count == 0 ? "Idle" : "Working", construction.BuildQueue.Count == 0 ? Kit.Faint : Kit.Success);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"{construction.PointsPerDay:N0} installation pts/day · mounts crates, assembles site-only designs");
            ImGui.EndGroup();
            float openW = Kit.Measure("Open", Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine(ImGui.GetWindowWidth() - openW - 16);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
            bool open = Kit.Button("Open##install-open", Kit.Tone.Secondary, Kit.Glyph.ChevronRight);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-installations", place.Entity.Id);
            Kit.Tip("Reorder the queue, mount crates and assemble designs.");
            if (open)
                Go(Page.Installations);

            if (construction.BuildQueue.Count == 0)
            {
                ImGui.Dummy(new Vector2(0, 2));
                Kit.Small("Nothing is being installed. Open the queue to mount a crate or assemble a facility.", Kit.Faint);
            }
            else
            {
                long before = 0;
                foreach (var job in construction.BuildQueue.Take(4))
                {
                    before += Math.Max(0, job.PointCost - job.PointsAccumulated);
                    ImGui.Dummy(new Vector2(0, 0));
                    var p = ImGui.GetCursorScreenPos();
                    float w = ImGui.GetContentRegionAvail().X;
                    Kit.TextFit(p, job.Name, w * 0.38f, Kit.Text);
                    Kit.DrawBar(ImGui.GetWindowDrawList(), p + new Vector2(w * 0.4f, 5), new Vector2(w * 0.4f, 7), (float)job.Progress, Kit.Warning);
                    string eta = construction.PointsPerDay > 0 ? Days((double)before / construction.PointsPerDay) : "no rate";
                    Kit.TextFit(p + new Vector2(w * 0.83f, 0), eta.Replace("about ", ""), w * 0.17f, Kit.Muted, Kit.SmallPx);
                    ImGui.Dummy(new Vector2(w, 18));
                }
                if (construction.BuildQueue.Count > 4)
                    Kit.Small($"and {construction.BuildQueue.Count - 4} more", Kit.Faint);
            }
            Kit.EndCard();
        }

        /// <summary>A ground shipyard's slip beside the colony's launch pads; null for any other line.</summary>
        private static LaunchLimitView? YardLimit(Place place, ProductionLineView line)
            => line.IsShipyard && !line.IsOrbital && place.Industry?.LaunchLimit is { OnSurface: true } limit ? LaunchLimitUi.ForSlip(limit, line.SlipSize) : null;

        private void FacilityStrip(Place place, IndustryView industry)
        {
            var yards = industry.ProductionLines.Where(l => l.IsShipyard).ToList();
            int freePads = industry.Pads.Count(p => p.Free);
            int hulls = yards.Sum(y => y.Hulls.Count);
            int recyclable = industry.RecycleShips.Count + industry.RecycleItems.Count;
            float avail = ImGui.GetContentRegionAvail().X;
            float width = (avail - 20) / 3;

            string limitTip = industry.LaunchLimit is { } limit && (yards.Count > 0 || industry.Pads.Count > 0) ? LaunchLimitUi.Tip(limit) : "";
            bool inOrbit = industry.LaunchLimit is { OnSurface: false };
            var cap = industry.LaunchLimit is { HasGroundYard: true } both ? LaunchLimitUi.Limiting(both) : LaunchLimitUi.Cap.None;
            bool slipCaps = cap == LaunchLimitUi.Cap.Slip, padsCap = cap == LaunchLimitUi.Cap.Pads;
            string holds = industry.LaunchLimit is { OnSurface: true, HasGroundYard: true } slips
                ? $"slip {LaunchLimitUi.Slip(slips)}{(slipCaps ? " limits ships" : "")} · " : "";
            string lifts = industry.Pads.Count > 0 && industry.LaunchLimit is { OnSurface: true } pads
                ? $"pads {LaunchLimitUi.Pads(pads)}{(padsCap ? " limit ships" : "")} · " : "";
            if (Kit.StatTile("fac-yard", "Shipyards", yards.Count == 0 ? "none" : yards.Count == 1 ? Mass(yards[0].SlipSize) + " slip" : $"{yards.Count} yards",
                    holds + (hulls > 0 ? $"{hulls} hull(s) waiting" : "no hull waiting"), hulls > 0 || slipCaps ? Kit.Warning : Kit.Violet, Kit.Glyph.Rocket, width, clickable: true,
                    valueColour: slipCaps ? Kit.Warning : null))
                Go(Page.Facilities);
            if (limitTip.Length > 0)
                LaunchLimitUi.Tooltip(industry.LaunchLimit!);
            ImGui.SameLine(0, 10);
            if (Kit.StatTile("fac-pads", "Launch pads", industry.Pads.Count == 0 ? "none" : $"{freePads} of {industry.Pads.Count} free",
                    inOrbit ? "hulls go straight into orbit" : industry.Pads.Count == 0 ? "hulls cannot leave the yard" : lifts + (industry.Pads.Any(p => p.Reason.Length > 0) ? "a launch is held" : "ready"),
                    !inOrbit && (industry.Pads.Count == 0 || padsCap || industry.Pads.Any(p => p.Reason.Length > 0)) ? Kit.Warning : Kit.Teal, Kit.Glyph.Launch, width, clickable: LaunchPanel.Launches(industry),
                    valueColour: padsCap ? Kit.Warning : null))
                LaunchPanel.GetInstance().Open(place.Entity.Id);
            Kit.Tip("Click to open Launch: the pads, the hulls waiting for them and the launch fuel." + (limitTip.Length > 0 ? "\n\n" + limitTip : ""));
            ImGui.SameLine(0, 10);
            if (Kit.StatTile("fac-recycle", "Recycling", recyclable == 0 ? "nothing" : $"{recyclable} to take apart",
                    $"returns {RecycleUi.ReturnFractionText()} of build cost", Kit.Success, Kit.Glyph.Recycle, width, clickable: true))
                Go(Page.Facilities);
        }

        // ---- Schedule ------------------------------------------------------------------------------------------------

        private void ScheduleView(Place place)
        {
            // Farms take no jobs, so they have no row.
            var rows = place.Lines.Where(l => l.Farm == null).Select(l => (Line: l, Slots: Schedule(l))).ToList();
            double horizon = rows.SelectMany(r => r.Slots).Where(s => double.IsFinite(s.End)).Select(s => s.End).DefaultIfEmpty(0).Max();
            horizon = NiceCeiling(Math.Max(5, horizon * 1.08));

            if (!Kit.BeginCard("schedule", null, padding: 18))
            {
                Kit.EndCard();
                return;
            }
            Kit.Title("When each job finishes");
            Kit.Small("Each line works its queue top first. A waiting job (striped) takes no points until its inputs come, "
                      + "and nothing under a repeating job starts. Click a bar for the job.");
            ImGui.Dummy(new Vector2(0, 6));

            var dl = ImGui.GetWindowDrawList();
            float labelW = 170;
            float width = ImGui.GetContentRegionAvail().X;
            float trackW = width - labelW;
            var origin = ImGui.GetCursorScreenPos();
            float rowH = 46;

            // Day axis with a few round ticks.
            double step = NiceCeiling(horizon / 6);
            for (double d = 0; d <= horizon + 0.001; d += step)
            {
                float x = origin.X + labelW + (float)(d / horizon) * trackW;
                string tick = d == 0 ? "now" : Short(d);
                Kit.TextAt(new Vector2(x - Kit.Measure(tick, Kit.SmallPx).X * 0.5f, origin.Y), tick, d == 0 ? Kit.Accent : Kit.Faint, Kit.SmallPx);
            }
            float top = origin.Y + 22;
            float bottom = top + Math.Max(1, rows.Count) * rowH;
            for (double d = 0; d <= horizon + 0.001; d += step)
            {
                float x = origin.X + labelW + (float)(d / horizon) * trackW;
                dl.AddLine(new Vector2(x, top), new Vector2(x, bottom), Kit.U32(d == 0 ? Kit.Alpha(Kit.Accent, 0.6f) : Kit.Alpha(Kit.Line, 0.6f)), d == 0 ? 2f : 1f);
            }

            for (int r = 0; r < rows.Count; r++)
            {
                var (line, slots) = rows[r];
                var (colour, glyph) = LineLook(line);
                float y = top + r * rowH;
                if (r % 2 == 1)
                    dl.AddRectFilled(new Vector2(origin.X, y), new Vector2(origin.X + width, y + rowH), Kit.U32(Kit.Alpha(Kit.Sunken, 0.6f)), 6f);
                Kit.DrawGlyph(dl, glyph, new Vector2(origin.X + 12, y + rowH * 0.5f), 14, Kit.U32(colour));
                Kit.TextFit(new Vector2(origin.X + 26, y + 7), line.Name, labelW - 32, Kit.Text);
                Kit.TextAt(new Vector2(origin.X + 26, y + 25), line.Jobs.Count == 0 ? "idle" : $"{LineRate(line):N0} pts/day", Kit.Faint, Kit.SmallPx);

                // Waiting jobs on one shared striped band, running jobs as solid bars, each in its own sub-row when they overlap.
                for (int i = 0; i < slots.Count; i++)
                {
                    var slot = slots[i];
                    if (double.IsPositiveInfinity(slot.Start))
                        continue;
                    float x0 = origin.X + labelW + (float)(Math.Min(slot.Start, horizon) / horizon) * trackW;
                    float x1 = double.IsFinite(slot.End) && !slot.Repeats
                        ? origin.X + labelW + (float)(Math.Min(slot.End, horizon) / horizon) * trackW
                        : origin.X + width;
                    x1 = Math.Max(x1, x0 + 6);
                    var bMin = new Vector2(x0 + 1, y + 9);
                    var bMax = new Vector2(x1 - 1, y + rowH - 9);
                    ImGui.SetCursorScreenPos(bMin);
                    bool click = ImGui.InvisibleButton($"##bar-{slot.Job.JobId}", Vector2.Max(bMax - bMin, new Vector2(1, 1)));
                    bool hover = ImGui.IsItemHovered();
                    if (slot.Waits || slot.Job.FundsReason.Length > 0)
                    {
                        dl.AddRectFilled(bMin, bMax, Kit.U32(Kit.Alpha(Kit.Danger, hover ? 0.22f : 0.12f)), 6f);
                        Kit.Hatch(dl, bMin, bMax, Kit.U32(Kit.Alpha(Kit.Danger, 0.35f)), 9f, 2f);
                        dl.AddRect(bMin, bMax, Kit.U32(Kit.Alpha(Kit.Danger, 0.7f)), 6f);
                    }
                    else
                    {
                        dl.AddRectFilled(bMin, bMax, Kit.U32(Kit.Alpha(colour, hover ? 0.95f : 0.75f)), 6f);
                        if (slot.Repeats)
                            Kit.Hatch(dl, new Vector2(Math.Max(bMin.X, bMax.X - 60), bMin.Y), bMax, Kit.U32(Kit.Alpha(Kit.Canvas, 0.35f)), 8f, 3f);
                        float done = (float)Math.Clamp(slot.Job.PercentComplete / 100.0, 0, 1);
                        if (slot.Start <= 0.0001 && done > 0)
                            dl.AddRectFilled(new Vector2(bMin.X, bMax.Y - 3), new Vector2(bMin.X + 3 + (bMax.X - bMin.X - 3) * done, bMax.Y), Kit.U32(Kit.Text), 2f);
                    }
                    if (bMax.X - bMin.X > 40)
                    {
                        dl.PushClipRect(bMin + new Vector2(6, 0), bMax - new Vector2(6, 0), true);
                        Kit.TextAt(bMin + new Vector2(8, (bMax.Y - bMin.Y - Kit.SmallPx) * 0.5f - 1), JobName(slot.Job),
                            slot.Waits ? Kit.Danger : new Vector4(0.03f, 0.05f, 0.1f, 1f), Kit.SmallPx);
                        dl.PopClipRect();
                    }
                    if (hover)
                        DisplayHelpers.SetTooltipUnformatted($"{JobName(slot.Job)}\n{(slot.Waits ? WaitText(slot.Job) : (slot.Start > 0.01 ? $"starts in {Days(slot.Start).Replace("about ", "")}, " : "") + "done " + Eta(slot))}");
                    if (click)
                        Go(Page.Job, line, slot.Job);
                }
                int hidden = slots.Count(s => double.IsPositiveInfinity(s.Start));
                if (hidden > 0)
                    Kit.TextAt(new Vector2(origin.X + width - 120, y + rowH - 16), $"+{hidden} after the repeat", Kit.Faint, Kit.SmallPx);
            }
            ImGui.SetCursorScreenPos(new Vector2(origin.X, bottom + 6));
            ImGui.Dummy(new Vector2(width, 1));
            Kit.EndCard();
        }

        /// <summary>1, 2 or 5 times a power of ten, at least <paramref name="value"/>.</summary>
        static double NiceCeiling(double value)
        {
            double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-9))));
            foreach (var m in new[] { 1.0, 2.0, 5.0, 10.0 })
                if (m * power >= value)
                    return m * power;
            return 10 * power;
        }
    }
}
