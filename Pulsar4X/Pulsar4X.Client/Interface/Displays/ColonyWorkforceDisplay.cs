using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The People window's Workforce page under its tiles (docs/design/ui-people-window.md): what the player sets (wage level,
    /// staff wanted, contracts with blocs on the same body) in cards with a blue edge, then the jobs by tier, food, water and goods,
    /// and migration. Drawn with <see cref="Kit"/>. Formatters and action reasons are pure for tests.
    /// </summary>
    public static class ColonyWorkforceDisplay
    {
        /// <summary>Signing fee to turn one commuter into a resident, cr (engine: RelocateCommutersCommand).</summary>
        public const decimal RelocateFee = 100m;

        /// <summary>What the player has typed and not applied yet. A null target shows the colony's own.</summary>
        sealed class Draft
        {
            public int? Target;
            public readonly Dictionary<int, int> Counts = new();
        }

        static readonly Dictionary<int, Draft> _drafts = new();

        public static string StaffedPercent(double staffed)
            => (Math.Clamp(staffed, 0, 1) * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";

        public static long OpenPosts(WorkforceView view)
            => Math.Max(0, view.Target - view.Employed - view.Commuters);

        public static string? ContractReason(WorkforceView view, WorkforceContractRow row, long count)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (!row.CanContract)
                return "Relations must be Friendly both ways.";
            if (row.LabourPool <= 0)
                return "No labour available in this bloc's pool.";
            if (OpenPosts(view) <= 0)
                return "No open posts (raise Target to hire).";
            return null;
        }

        public static string? EndReason(WorkforceContractRow row, long count)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (row.Contracted <= 0)
                return "No commuters under contract.";
            return null;
        }

        public static string? RelocateReason(WorkforceContractRow row, long count, decimal funds)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (row.Contracted <= 0)
                return "No commuters to relocate.";
            decimal cost = RelocateFee * Math.Min(count, row.Contracted);
            if (funds < cost)
                return "Need " + cost.ToString("0", CultureInfo.InvariantCulture) + " cr (" + RelocateFee.ToString("0", CultureInfo.InvariantCulture) + " cr each).";
            return null;
        }

        public static string RelocateButtonLabel() => "Relocate (" + RelocateFee.ToString("0", CultureInfo.InvariantCulture) + " cr each)";

        /// <summary>One consumption good. Food and water use <see cref="Short"/>; 7b goods use <see cref="Met"/> (null before the first monthly draw).
        /// A <see cref="BonusOnly"/> good (spice) gives a bonus when met and costs nothing when short.
        /// <see cref="Rate"/> is kg per person a day for food and water, kg per 1,000 people a month for the monthly goods.</summary>
        public readonly record struct NeedGoodRow(
            string Name, double PerDay, long Stock, double? DaysOfStock, bool Short, bool? Met = null, bool MonthlyMet = false, bool BonusOnly = false,
            double Rate = 0);

        /// <summary>The consumption rows; spice only once the faction has spice as cargo.</summary>
        public static NeedGoodRow[] Goods(ColonyNeedsView needs)
        {
            var goods = new List<NeedGoodRow>
            {
                new NeedGoodRow("Food", needs.FoodPerDay, needs.FoodStock, needs.FoodDaysOfStock, needs.FoodShort,
                    Rate: needs.FoodPerPersonPerDay),
                new NeedGoodRow("Water", needs.WaterPerDay, needs.WaterStock, needs.WaterDaysOfStock, needs.WaterShort,
                    Rate: needs.WaterPerPersonPerDay),
                new NeedGoodRow("Consumer Goods", needs.ConsumerGoodsPerDay, needs.ConsumerGoodsStock, needs.ConsumerGoodsDaysOfStock, needs.ConsumerGoodsShort, needs.ConsumerGoodsMet, true,
                    Rate: needs.ConsumerGoodsPer1000PerMonth),
                new NeedGoodRow("Medical Supplies", needs.MedicalPerDay, needs.MedicalStock, needs.MedicalDaysOfStock, needs.MedicalShort, needs.MedicalMet, true,
                    Rate: needs.MedicalPer1000PerMonth),
                new NeedGoodRow("Luxury Goods", needs.LuxuryPerDay, needs.LuxuryStock, needs.LuxuryDaysOfStock, needs.LuxuryShort, needs.LuxuryMet, true,
                    Rate: needs.LuxuryPer1000PerMonth),
            };
            if (needs.SpiceKnown)
                goods.Add(new NeedGoodRow("Spice", needs.SpicePerDay, needs.SpiceStock, needs.SpiceDaysOfStock, false, needs.SpiceMet, true, true,
                    Rate: needs.SpicePer1000PerMonth));
            return goods.ToArray();
        }

        /// <summary>"+3 satisfaction" while last month's spice was met; otherwise "None (no penalty)".</summary>
        public static string SpiceBonusText(ColonyNeedsView needs)
            => needs.SpiceMet == true
                ? FormatSatisfactionDelta(needs.SpiceBonus) + " satisfaction"
                : "None (no penalty)";

        /// <summary>Today's worm hazard on a spice world: struck (and the harvest share lost) or calm (and the odds).</summary>
        public static string WormText(ColonyNeedsView needs)
        {
            string loss = Percent(needs.WormOutputLoss);
            if (needs.WormHarvestFactorToday < 1)
                return "Struck today: -" + loss + " spice harvest";
            return "Calm today (" + Percent(needs.WormChancePerDay) + " a day, -" + loss + " harvest on a strike)";
        }

        static string Percent(double share)
            => (share * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        /// <summary>
        /// "Water per person: 12.5 kg a day (comfortable)": the water tiers, under 1 kg dying of thirst, under 4 short, under 10
        /// rationed, 10 comfortable, more plenty (up to 200 kg).
        /// </summary>
        public static string WaterPerPersonText(double kg)
        {
            string tier = kg < 1 ? "dying of thirst" : kg < 4 ? "short" : kg < 9.95 ? "rationed" : kg < 10.5 ? "comfortable" : "plenty";
            return "Water per person: " + kg.ToString("0.#", CultureInfo.InvariantCulture) + " kg a day (" + tier + ")";
        }

        /// <summary>"0.5 kg per person a day".</summary>
        public static string FormatPerPersonPerDay(double kg)
            => kg.ToString("0.##", CultureInfo.InvariantCulture) + " kg per person a day";

        /// <summary>"2 kg per 1,000 people a month".</summary>
        public static string FormatPer1000PerMonth(double kg)
            => kg.ToString("0.##", CultureInfo.InvariantCulture) + " kg per 1,000 people a month";

        /// <summary>The row's per-person rate.</summary>
        public static string RateText(NeedGoodRow good)
            => good.MonthlyMet ? FormatPer1000PerMonth(good.Rate) : FormatPerPersonPerDay(good.Rate);

        public static string FormatPerDay(double amount)
            => amount.ToString("0.##", CultureInfo.InvariantCulture) + " a day";

        public static string FormatStock(long amount)
            => amount.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>"—" when the colony draws nothing from stock (a habitable world); otherwise days at today's use.</summary>
        public static string FormatDaysOfStock(double? days)
            => days is double d ? d.ToString("0.#", CultureInfo.InvariantCulture) + " days" : "—";

        /// <summary>The first short day, or null when supplied. <paramref name="now"/> is the current game date.</summary>
        public static DateTime? ShortageStartedOn(DateTime now, int? shortageDay)
            => shortageDay is int d ? now.Date.AddDays(-d) : null;

        public static string ShortageText(ColonyNeedsView needs, DateTime? now)
        {
            if (needs.ShortageDay is not int day)
                return string.IsNullOrEmpty(needs.ShortageState) ? "Supplied" : needs.ShortageState;
            if (now is DateTime date && ShortageStartedOn(date, day) is DateTime started)
                return needs.ShortageState + " since " + DateDisplay.FormatDate(started);
            return needs.ShortageState + " (day " + day.ToString(CultureInfo.InvariantCulture) + ")";
        }

        public static string SatisfactionText(ColonyNeedsView needs)
            => needs.Satisfaction.ToString("0.#", CultureInfo.InvariantCulture) + " / "
                + needs.SatisfactionTarget.ToString("0.#", CultureInfo.InvariantCulture);

        public static string FactorText(double factor)
            => factor.ToString("0.##", CultureInfo.InvariantCulture) + "×";

        /// <summary>A monthly good is supplied while any is in store (or none is wanted); food and water by today's draw.</summary>
        static bool Supplied(NeedGoodRow good) => good.MonthlyMet ? good.Stock > 0 || good.PerDay <= 0 : !good.Short;

        /// <summary>"Supplied" or "Short"; a bonus-only good that is short says "Short (no penalty)".</summary>
        public static string StatusText(NeedGoodRow good)
            => Supplied(good) ? "Supplied" : good.BonusOnly ? "Short (no penalty)" : "Short";

        /// <summary>Drawn in the warning colour. A bonus-only good is never a warning.</summary>
        public static bool StatusIsShort(NeedGoodRow good) => !Supplied(good) && !good.BonusOnly;

        public static string FormatSatisfactionDelta(double delta)
            => delta.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);

        public static string SatisfactionPartLine(SatisfactionPartView part)
            => part.Label + "  " + FormatSatisfactionDelta(part.Delta);

        /// <summary>Height of every control on the page, so a row of them lines up.</summary>
        const float ControlH = 30f;

        public static void Display(int colonyId, WorkforceView view, GlobalUIState uiState, ColonyNeedsView? needs = null,
            DateTime? now = null, MigrationView? migration = null)
        {
            if (!_drafts.TryGetValue(colonyId, out var draft))
            {
                draft = new Draft();
                _drafts[colonyId] = draft;
            }
            SettingsCard(colonyId, view, draft, uiState);
            if (view.Contracts.Count > 0)
                ContractsCard(colonyId, view, draft, uiState);
            if (needs != null)
                NeedsCard(needs, now, migration == null);
            JobsCard(view);
            if (migration != null)
                MigrationCard(migration);
        }

        /// <summary>The wage level and the staff wanted: the two things set for the colony itself.</summary>
        static void SettingsCard(int colonyId, WorkforceView view, Draft draft, GlobalUIState uiState)
        {
            if (!Kit.BeginCard("wf-settings", Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            CardHead("Your settings", Kit.Glyph.Gear);

            if (view.BaseStaffWagePerDay > 0 || view.StaffWagesPerMonth > 0)
            {
                string standardLabel = "Standard##wage-standard";
                float controlsW = ControlH + 4 + 76 + 4 + ControlH + 8 + Kit.Measure("Standard", Kit.BodyPx).X + 26;
                float y = RowHead("Wages", $"{Stringify.Money(view.StaffWagesPerMonth, 0, CultureInfo.CurrentCulture)} a month",
                    $"{Stringify.Money(view.StaffWagePerDay, 2, CultureInfo.CurrentCulture)} a day each", controlsW);
                if (Kit.Button("##wage-down", Kit.Tone.Secondary, Kit.Glyph.Minus, ControlH, ControlH, view.WageLevel > MinWageLevel))
                    uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, StepWageLevel(view.WageLevel, -1)));
                Kit.Tip("Lower the wage level by 10%.");
                ImGui.SameLine(0, 4);
                ImGui.SetCursorPosY(y);
                var p = ImGui.GetCursorScreenPos();
                var box = new Vector2(76, ControlH);
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(p, p + box, Kit.U32(Kit.Sunken), 8f);
                dl.AddRect(p, p + box, Kit.U32(Kit.Line), 8f);
                string level = $"{view.WageLevel * 100:0}%";
                Kit.TextAt(p + (box - Kit.Measure(level, Kit.TitlePx + 3)) * 0.5f, level, view.WageLevel == 1.0 ? Kit.Text : Kit.Accent, Kit.TitlePx + 3);
                ImGui.Dummy(box);
                Kit.Tip(WageLevelTip);
                ImGui.SameLine(0, 4);
                ImGui.SetCursorPosY(y);
                if (Kit.Button("##wage-up", Kit.Tone.Secondary, Kit.Glyph.Plus, ControlH, ControlH, view.WageLevel < MaxWageLevel))
                    uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, StepWageLevel(view.WageLevel, 1)));
                Kit.Tip("Raise the wage level by 10%.");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(y);
                if (Kit.Button(standardLabel, Kit.Tone.Secondary, height: ControlH, enabled: view.WageLevel != 1.0))
                    uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, 1.0));
                Kit.Tip("Back to the standard wage (100%).");
                Kit.Rule(6);
            }

            long target = view.Target;
            int shown = draft.Target ?? (int)Math.Clamp(target, 0, int.MaxValue);
            bool edited = draft.Target is int typed && typed != target;
            float applyW = Kit.Measure("Apply", Kit.BodyPx).X + 26;
            float resetW = Kit.Measure("Match the facilities", Kit.BodyPx).X + 26;
            float staffY = RowHead("Employed / needed", $"{view.Employed + view.Commuters:N0} / {view.Required:N0}", view.TargetSet ? $"you want {target:N0}" : "", 110 + 8 + applyW + (view.TargetSet ? 8 + resetW : 0));
            if (Number("##staff-target", ref shown, 110))
                draft.Target = Math.Max(0, shown);
            Kit.Tip("Staff you want, own and commuters together.");
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(staffY);
            if (Kit.Button("Apply##staff-apply", Kit.Tone.Primary, height: ControlH, enabled: edited))
            {
                uiState.GameClient?.SubmitCommandAsync(new SetStaffTargetCommand(colonyId, draft.Target));
                draft.Target = null;
            }
            Kit.Tip("Lay-offs happen at once; hiring fills a little each day.");
            if (view.TargetSet)
            {
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(staffY);
                if (Kit.Button("Match the facilities##staff-reset", Kit.Tone.Ghost, height: ControlH))
                {
                    uiState.GameClient?.SubmitCommandAsync(new SetStaffTargetCommand(colonyId, null));
                    draft.Target = null;
                }
                Kit.Tip("Want what the facilities need, and follow it as they change.");
            }
            Kit.EndCard();
        }

        /// <summary>Jobs by staffing tier, first served on top, each with its facilities under it.</summary>
        static void JobsCard(WorkforceView view)
        {
            if (!Kit.BeginCard("wf-jobs", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            long staffed = view.Employed + view.Commuters;
            CardHead("Jobs", right: view.Required > 0 ? $"{Math.Min(staffed, view.Required):N0} of {view.Required:N0} filled" : "none",
                rightColour: staffed < view.Required ? Kit.Warning : Kit.Muted);
            var tiers = view.Tiers.Where(t => t.Required > 0).OrderBy(t => t.TierRank).ToList();
            if (tiers.Count == 0)
                Kit.Small("Nothing here needs staff.", Kit.Faint);
            foreach (var tier in tiers)
            {
                var colour = StaffColour(tier.Staffed);
                ImGui.BeginGroup();
                Line(tier.Tier, $"{tier.Required:N0} jobs · {StaffedPercent(tier.Staffed)}", Kit.Text, tier.Staffed >= 0.999 ? Kit.Muted : colour);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Bar((float)tier.Staffed, colour, -1, 5);
                ImGui.EndGroup();
                if (Kit.BeginBarTip(tier.Tier, $"{tier.Required:N0} jobs", colour, about: $"{StaffedPercent(tier.Staffed)} staffed"))
                {
                    foreach (var f in view.Facilities.Where(f => f.TierRank == tier.TierRank))
                        Kit.TipRow(f.Count > 1 ? $"{f.Name} ×{f.Count}" : f.Name, $"{f.Required:N0}", Kit.Muted, Kit.Text);
                    Kit.EndBarTip("", "");
                }
            }
            Kit.EndCard();
        }

        /// <summary>Commuters hired from other factions' colonies on the same body, with Hire, End and Relocate.</summary>
        static void ContractsCard(int colonyId, WorkforceView view, Draft draft, GlobalUIState uiState)
        {
            if (!Kit.BeginCard("wf-contracts", Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            CardHead("Staff from other blocs", Kit.Glyph.Gear);
            decimal funds = 0;
            var faction = uiState.GameClient?.Galaxy.Faction;
            if (faction != null)
                funds = faction.Funds - faction.AccruedThisMonth;
            string relocate = RelocateButtonLabel();
            float controlsW = 90 + 8 + (Kit.Measure("Hire", Kit.BodyPx).X + 26) + 8 + (Kit.Measure("End", Kit.BodyPx).X + 26) + 8
                              + (Kit.Measure(relocate, Kit.BodyPx).X + 26);
            foreach (var row in view.Contracts)
            {
                ImGui.PushID(row.ColonyId);
                if (row != view.Contracts[0])
                    Kit.Rule(6);
                if (!draft.Counts.TryGetValue(row.ColonyId, out int count))
                    count = 1;
                float rowY = RowHead("", row.FactionName, $"{row.Contracted:N0} hired · {row.LabourPool:N0} available", controlsW, Kit.BodyPx);
                if (Number("##count", ref count, 90))
                    draft.Counts[row.ColonyId] = Math.Max(1, count);
                count = Math.Max(1, count);
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(rowY);
                string? hire = ContractReason(view, row, count);
                if (Kit.Button("Hire", Kit.Tone.Primary, height: ControlH, enabled: hire == null))
                    uiState.GameClient?.SubmitCommandAsync(new ContractStaffCommand(colonyId, row.ColonyId, count));
                Kit.Tip(hire ?? "");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(rowY);
                string? end = EndReason(row, count);
                if (Kit.Button("End", Kit.Tone.Secondary, height: ControlH, enabled: end == null))
                    uiState.GameClient?.SubmitCommandAsync(new ContractStaffCommand(colonyId, row.ColonyId, -Math.Min(count, row.Contracted)));
                Kit.Tip(end ?? "");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(rowY);
                string? move = RelocateReason(row, count, funds);
                if (Kit.Button(relocate, Kit.Tone.Secondary, height: ControlH, enabled: move == null))
                    uiState.GameClient?.SubmitCommandAsync(new RelocateCommutersCommand(colonyId, row.ColonyId, Math.Min(count, row.Contracted)));
                Kit.Tip(move ?? "Make them your residents.");
                ImGui.PopID();
            }
            Kit.EndCard();
        }

        /// <summary>Satisfaction, each good with what is used, kept and how long it lasts, and what they do to the colony.</summary>
        static void NeedsCard(ColonyNeedsView needs, DateTime? now, bool withPull)
        {
            if (!Kit.BeginCard("wf-needs", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            bool shorting = needs.ShortageState != "Supplied" && needs.ShortageDay != null;
            CardHead("Food, water and goods", right: ShortageText(needs, now), rightColour: shorting ? Kit.Danger : Kit.Success);

            var satisfaction = needs.Satisfaction < 20 ? Kit.Danger : needs.Satisfaction < 50 ? Kit.Warning : Kit.Success;
            Line("Satisfaction", $"{needs.Satisfaction:0} · target {needs.SatisfactionTarget:0}", Kit.Text, Kit.Text);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Bar((float)(needs.Satisfaction / 100), satisfaction, -1, 5);
            if (Kit.BeginBarTip("Satisfaction", SatisfactionText(needs), satisfaction))
            {
                foreach (var part in needs.SatisfactionParts)
                    Kit.TipRow(part.Label, FormatSatisfactionDelta(part.Delta), Kit.Muted, part.Delta < 0 ? Kit.Danger : part.Delta > 0 ? Kit.Success : Kit.Text);
                Kit.EndBarTip("", "");
            }

            ImGui.Dummy(new Vector2(0, 2));
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 3));
            if (ImGui.BeginTable("##wf-goods", 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoBordersInBody))
            {
                ImGui.TableSetupColumn("Good", ImGuiTableColumnFlags.None, 0.32f);
                ImGui.TableSetupColumn("Use", ImGuiTableColumnFlags.None, 0.17f);
                ImGui.TableSetupColumn("Stock", ImGuiTableColumnFlags.None, 0.17f);
                ImGui.TableSetupColumn("Lasts", ImGuiTableColumnFlags.None, 0.16f);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.18f);
                ImGui.TableNextRow();
                foreach (string head in new[] { "GOOD", "USE A DAY", "IN STORE", "LASTS", "STATUS" })
                {
                    ImGui.TableNextColumn();
                    Kit.Label(head, Kit.Faint, Kit.SmallPx);
                }
                foreach (var good in Goods(needs))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    Kit.Label(good.Name, Kit.Text);
                    Kit.Tip(good.Name == "Water" ? RateText(good) + "\n" + WaterPerPersonText(needs.WaterPerPersonToday) : RateText(good));
                    ImGui.TableNextColumn();
                    Kit.Label(good.PerDay.ToString(good.PerDay >= 100 ? "N0" : "0.##", CultureInfo.CurrentCulture), Kit.Muted);
                    ImGui.TableNextColumn();
                    Kit.Label(FormatStock(good.Stock), Kit.Muted);
                    ImGui.TableNextColumn();
                    Kit.Label(good.DaysOfStock is double d ? $"{d:0} days" : "—", good.DaysOfStock is < 30 ? Kit.Warning : Kit.Muted);
                    ImGui.TableNextColumn();
                    string status = StatusText(good);
                    Kit.Pill(status, StatusIsShort(good) ? Kit.Danger : status == "Supplied" ? Kit.Success : Kit.Faint);
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();

            if (needs.DeathsTotal > 0 || needs.LeftTotal > 0)
                Kit.Small($"{needs.LeftTotal:N0} left · {needs.DeathsTotal:N0} died", Kit.Danger);
            if (needs.WormsHere)
                Kit.Small("Worms: " + WormText(needs), needs.WormHarvestFactorToday < 1 ? Kit.Danger : Kit.Muted);

            Kit.Eyebrow("Status Effects");
            Effect("Growth", needs.GrowthFactor, false, $"Population growth. Goods give {FactorText(needs.GoodsGrowthFactor)} of it.");
            Effect("Output", needs.OutputFactor, false, "Industry, mining and research.");
            Effect("Shortage deaths", needs.MedicalFactor, true, "Halved while medical supplies are met.");
            if (withPull)
                Effect("Migration pull", needs.LuxuryMigrationPull, false, "Luxuries and the wage level.");
            if (needs.SpiceKnown && needs.SpiceMet == true)
            {
                string spice = $"Spice {FormatSatisfactionDelta(needs.SpiceBonus)} satisfaction";
                Kit.SameLineIfFits(Kit.Measure(spice, Kit.SmallPx).X + 16);
                Kit.Pill(spice, Kit.Success);
            }
            Kit.EndCard();
        }

        /// <summary>Who waits to leave, who is coming, and the ships on those routes.</summary>
        static void MigrationCard(MigrationView migration)
        {
            if (!Kit.BeginCard("wf-migration", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            CardHead("Migration", right: $"pull {FactorText(migration.Pull)}", rightColour: migration.Pull > 1 ? Kit.Success : migration.Pull < 1 ? Kit.Warning : Kit.Muted);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 4));
            Line("Waiting to leave", $"{migration.Waiting:N0}", Kit.Muted, Kit.Text);
            Kit.Tip("Waiting for a ship with Passenger Quarters.");
            Line("Taking in", $"{migration.Accepting:N0}", Kit.Muted, Kit.Text);
            Line("Open jobs", $"{migration.OpenJobs:N0}", Kit.Muted, Kit.Text);
            foreach (var route in migration.Routes)
            {
                Line($"To {route.DestinationName}", $"{route.Pushed + route.Voluntary:N0} · {route.Ships} ship{(route.Ships == 1 ? "" : "s")}", Kit.Muted, Kit.Text);
                Kit.Tip(MigrationLabels.RouteLine(route));
            }
            ImGui.PopStyleVar();
            Kit.EndCard();
        }

        /// <summary>The wage level tooltip: the trade-off either way.</summary>
        public const string WageLevelTip =
            "This colony's staff wage, as a share of the standard wage (own staff and commuters alike).\n"
            + "Higher wages cost more credits, but raise satisfaction and attract migrants.\n"
            + "Lower wages save credits, but reduce satisfaction, and an unhappy colony loses people.";

        /// <summary>"Wage level 120% ($2.40 a day each)".</summary>
        public static string WageLevelText(WorkforceView view, CultureInfo? culture = null)
            => "Wage level " + (view.WageLevel * 100).ToString("0", CultureInfo.InvariantCulture) + "% ("
                + Stringify.Money(view.StaffWagePerDay, 2, culture) + " a day each)";

        /// <summary>The level one step down or up, clamped to the engine's range (the engine clamps again).</summary>
        public static double StepWageLevel(double level, int steps)
            => Math.Clamp(Math.Round(level + steps * WageLevelStep, 1, MidpointRounding.AwayFromZero), MinWageLevel, MaxWageLevel);

        /// <summary>Mirrors the engine's range (Workforce.MinWageLevel / MaxWageLevel / WageLevelStep).</summary>
        public const double MinWageLevel = 0.0, MaxWageLevel = 3.0, WageLevelStep = 0.1;

        /// <summary>A card's title, with a glyph before it on a card of settings, and a short figure against the right edge.</summary>
        static void CardHead(string title, Kit.Glyph? glyph = null, string right = "", Vector4? rightColour = null)
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float x = 0;
            if (glyph is { } g)
            {
                Kit.DrawGlyph(ImGui.GetWindowDrawList(), g, p + new Vector2(8, 9), 14, Kit.U32(Kit.Accent));
                x = 24;
            }
            float rw = right.Length > 0 ? Kit.Measure(right, Kit.SmallPx + 1).X : 0;
            Kit.TextFit(p + new Vector2(x, 0), title, w - x - rw - 12, Kit.Text, Kit.BodyPx + 1);
            if (right.Length > 0)
                Kit.TextAt(p + new Vector2(w - rw, 2), right, rightColour ?? Kit.Muted, Kit.SmallPx + 1);
            ImGui.Dummy(new Vector2(w, Kit.BodyPx + 4));
        }

        /// <summary>
        /// A setting's name and how it stands now, with the cursor left where its controls go: beside it against the right edge,
        /// or on the next line when the card is too narrow for both. Returns the controls' top, for each control after a SameLine.
        /// </summary>
        static float RowHead(string label, string value, string note, float controlsW, float valuePx = Kit.HeroPx)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            bool beside = avail - controlsW >= 200;
            float width = beside ? avail - controlsW - 16 : avail;
            ImGui.BeginGroup();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 2));
            if (label.Length > 0)
                Kit.Label(label.ToUpperInvariant(), Kit.Faint, Kit.SmallPx);
            Kit.Label(Kit.Fit(value, width, valuePx), Kit.Text, valuePx);
            if (note.Length > 0)
                Kit.SmallFit(note, width, Kit.Muted);
            ImGui.PopStyleVar();
            ImGui.EndGroup();
            if (!beside)
                return ImGui.GetCursorPosY();
            float height = ImGui.GetItemRectSize().Y;
            Kit.RightAlign(controlsW);
            float y = ImGui.GetCursorPosY() + MathF.Max(0, (height - ControlH) * 0.5f);
            ImGui.SetCursorPosY(y);
            return y;
        }

        /// <summary>A number box drawn like the kit's controls. Returns true when it changed.</summary>
        static bool Number(string id, ref int value, float width)
        {
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, (ControlH - ImGui.GetTextLineHeight()) * 0.5f));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.SetNextItemWidth(width);
            bool changed = ImGui.InputInt(id, ref value, 0, 0);
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(2);
            return changed;
        }

        /// <summary>A name on the left and a figure against the right edge, on one line.</summary>
        static void Line(string left, string right, Vector4 leftColour, Vector4 rightColour, float px = Kit.BodyPx)
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float rw = Kit.Measure(right, px).X;
            Kit.TextFit(p, left, w - rw - 12, leftColour, px);
            Kit.TextAt(p + new Vector2(w - rw, 0), right, rightColour, px);
            ImGui.Dummy(new Vector2(w, px + 2));
        }

        /// <summary>A multiplier as a pill on a wrapping row: green when it helps, amber when it hurts.</summary>
        static void Effect(string name, double factor, bool lowerIsBetter, string tip)
        {
            string text = $"{name} {FactorText(factor)}";
            float width = Kit.Measure(text, Kit.SmallPx).X + 16;
            if (name != "Growth")
                Kit.SameLineIfFits(width);
            bool better = lowerIsBetter ? factor < 1 : factor > 1;
            bool worse = lowerIsBetter ? factor > 1 : factor < 1;
            Kit.Pill(text, better ? Kit.Success : worse ? Kit.Warning : Kit.Muted);
            Kit.Tip(tip);
        }

        static Vector4 StaffColour(double staffed) => staffed >= 0.999 ? Kit.Success : staffed >= 0.5 ? Kit.Warning : Kit.Danger;
    }
}
