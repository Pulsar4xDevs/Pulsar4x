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
    /// A colony's power in two cards (docs/design/ui-power-window.md): what makes it and what uses it, each with its graph. The ship's twin is <see cref="ShipPowerDisplay"/>; both draw with <see cref="PowerCards"/>.
    /// </summary>
    public static class ColonyPowerDisplay
    {
        /// <summary>The two cards. With <paramref name="submit"/> the order things get power in can be changed.</summary>
        public static void Display(ColonyPowerView power, int colonyId, Action<GameCommand>? submit)
        {
            if (Kit.BeginCard("power-sources"))
                Sources(power);
            Kit.EndCard();
            if (Kit.BeginCard("power-uses"))
                Uses(power, colonyId, submit);
            Kit.EndCard();
        }

        /// <summary>The meter's hover: where the difference between what the plants make and what can be used goes.</summary>
        public static string MeterTip(ColonyPowerView power)
        {
            double lost = 1 - power.GridEfficiency;
            return $"The plants here can make {PowerWords.Kw(power.Generation_kW)}."
                + (lost > 0.001 ? $"\nAbout {lost * 100:0}% is lost in the cables, which leaves {PowerWords.Kw(power.Delivered_kW)} to use." : "");
        }

        // ---- Production ----------------------------------------------------------------------------------------------

        static void Sources(ColonyPowerView power)
        {
            var plants = power.Plants.Where(p => p.Kind != "Battery").ToList();
            Kit.Title("Production", Kit.BodyPx + 1);
            var days = Days(power);
            var lines = plants.Select(p => PlantLine(power, p) with { Past = days.Select(d => d.Made_kW!.GetValueOrDefault(p.DesignId)).ToList() }).ToList();
            if (plants.Count == 0)
                Kit.Small("There is no power plant here.", Kit.Muted);

            if (power.StoreMax_kJ > 0)
            {
                bool solar = plants.Any(p => p.Kind == "Solar");
                string words = PowerWords.Batteries(power.Battery_kW, power.StoredFraction, power.StoreMax_kJ, power.MaxDischarge_kW, power.Demand_kW,
                    PowerPicture.Of(power).BatteryTime_s, ship: false, solar);
                lines.Add(PowerCards.Batteries(words, power.StoredFraction, power.StoreMax_kJ) with
                {
                    Parts = power.Plants.Where(p => p.Kind == "Battery").Select(b => (b.Count > 1 ? $"{b.Count:N0} x {b.Name}" : b.Name,
                        Stringify.Energy(b.Store_kJ, "0.#"), (float)(b.Store_kJ / power.StoreMax_kJ))).ToList(),
                    Past = days.Select(d => d.Discharge_kW).ToList(),
                });
            }
            PowerCards.GraphAndLines("power-sources", days.Select(d => d.Date).ToList(), lines);
        }

        /// <summary>The days that say what each plant and group did, or how things stand now when there is none yet.</summary>
        static List<ColonyPowerSampleView> Days(ColonyPowerView power)
        {
            var days = power.History.Where(d => d.Made_kW != null && d.Used_kW != null).ToList();
            return days.Count > 0 ? days : new List<ColonyPowerSampleView> { Now(power) };
        }

        /// <summary>
        /// The colony now as a day's figures: from its last daily pass, or before the first as that pass will share it out: solar power, then
        /// the batteries, then fuel plants alike.
        /// </summary>
        public static ColonyPowerSampleView Now(ColonyPowerView power)
        {
            double solar = power.Plants.Where(p => p.Kind == "Solar").Sum(p => p.Output_kW) * power.GridEfficiency;
            double left = Math.Max(0, power.Demand_kW - solar);
            double battery = power.HasDispatched ? power.BatteryDischarge_kW : power.StoredFraction > 0 ? Math.Min(left, power.MaxDischarge_kW) : 0;
            double fuel = power.Plants.Where(p => p.Kind == "Fuel").Sum(p => p.Output_kW) * power.GridEfficiency;
            double load = fuel > 0 ? Math.Min(1, (left - battery) / fuel) : 0;
            var made = new Dictionary<string, double>();
            foreach (var p in power.Plants.Where(p => p.Kind != "Battery"))
                made[p.DesignId] = made.GetValueOrDefault(p.DesignId) + (p.ActualOutput_kW ?? (p.Kind == "Fuel" ? p.Output_kW * load : p.Output_kW));
            var used = new Dictionary<int, double>();
            foreach (var t in power.Tiers)
                used[t.TierRank] = t.Demand_kW * Math.Clamp(t.Satisfaction, 0, 1);
            double delivered = Math.Max(0, used.Values.Sum() - battery);
            return new ColonyPowerSampleView(power.LastDispatch ?? default, power.Demand_kW, power.Generation_kW, delivered,
                power.StoredFraction * power.StoreMax_kJ, 0, battery, made, used);
        }

        static PowerLine PlantLine(ColonyPowerView power, ColonyPowerPlantRow p)
        {
            bool fuelled = p.Kind == "Fuel";
            // A fuel plant runs only as hard as it has to: its average over the last day, not known before the first. A solar farm gives
            // what the sun gives.
            double? making = fuelled && p.Output_kW > 0 ? p.ActualOutput_kW : p.Output_kW;
            var fuel = p.FuelName == null ? null : power.Fuel.FirstOrDefault(f => f.FuelName == p.FuelName);
            string sentence = p.Note ?? (fuel != null ? FuelWords(fuel) : p.Kind == "Solar" ? PowerWords.Sun(p.Status) : "");
            bool low = fuel is { RunwayDays: < 60 } || fuel is { Stock_kg: <= 0 };
            string note = fuelled && fuel != null
                ? $"Burns {Stringify.Mass(p.FuelAtFull_kgPerDay, "0.##")} a day at full power. {Stringify.Mass(fuel.Stock_kg, "0.#")} in stock." : "";
            return new PowerLine(p.DesignId, PowerBars.SourceColour(p.Kind), p.Count > 1 ? $"{p.Count:N0} x {p.Name}" : p.Name, sentence,
                making is { } now ? $"{PowerWords.Kw(now)} of {PowerWords.Kw(p.Nameplate_kW)}" : $"up to {PowerWords.Kw(p.Output_kW)}",
                p.Nameplate_kW > 0 ? (float)((making ?? 0) / p.Nameplate_kW) : 0)
            {
                Alert = p.Note != null || low ? Kit.Warning : null,
                Note = note,
            };
        }

        static string FuelWords(ColonyPowerFuelRow fuel)
        {
            string name = fuel.FuelName.ToLowerInvariant();
            return fuel.Stock_kg <= 0 ? $"Out of {name}"
                : fuel.RunwayDays is { } days ? $"Enough {name} for {PowerWords.Span(days * 86400)}"
                : $"{Stringify.Mass(fuel.Stock_kg, "0.#")} of {name} in stock";
        }

        // ---- Consumption ---------------------------------------------------------------------------------------------

        static void Uses(ColonyPowerView power, int colonyId, Action<GameCommand>? submit)
        {
            var order = ColonyPowerPriority.Order(power);
            var groups = ColonyPowerPriority.Groups(power, order);
            bool ordering = PowerCards.UsesHeading(colonyId, submit != null, ColonyPowerPriority.IsDefault(order), out bool reset);
            if (reset)
                submit!(new SetPowerPriorityCommand(colonyId, ColonyPowerPriority.Default));
            bool carried = PowerPicture.Of(power).State == PowerState.OnBatteries;
            var days = Days(power);
            var times = days.Select(d => d.Date).ToList();
            var lines = groups.Where(g => !g.IsBattery && (g.Tier?.Demand_kW > 0 || g.Consumers.Count > 0))
                .Select(g => UseLine(power, g, carried && Place(order, g.Entry) > Place(order, PowerPriorityEntry.BatteryDischarge)) with
                {
                    Past = days.Select(d => d.Used_kW!.GetValueOrDefault(g.Tier?.TierRank ?? 0)).ToList(),
                }).ToList();
            (string, string)? Short(int day) => PowerWords.WentShort(days[day])
                ? ("Went without", PowerWords.Kw(days[day].Demand_kW - PowerWords.Got_kW(days[day]))) : null;
            if (ordering)
            {
                PowerCards.Graph("power-uses", times, lines, Short);
                var rows = groups.Where(g => g.Entry != null).Select((g, i) => OrderRow(power, g, i + 1)).ToList();
                PowerCards.OrderRows("power-uses", "##colonyPowerOrder", rows, (from, to) =>
                {
                    if (ColonyPowerPriority.MoveCommand(colonyId, order, from, to) is { } command)
                        submit!(command);
                });
                return;
            }
            if (lines.Count == 0)
                Kit.Small("Nothing here uses power.", Kit.Muted);
            PowerCards.GraphAndLines("power-uses", times, lines, Short);
        }

        static int Place(IReadOnlyList<PowerPriorityEntry> order, PowerPriorityEntry? entry)
            => entry is { } e ? order.TakeWhile(o => o != e).Count() : order.Count;

        /// <summary>One group's line. <paramref name="carried"/>: the batteries carry it for now, so the day's shortage is still to come.</summary>
        static PowerLine UseLine(ColonyPowerView power, ColonyPowerPriorityGroup group, bool carried)
        {
            double needs = group.Tier?.Demand_kW ?? 0;
            double gets = needs > 0 ? Math.Clamp(group.Tier!.Satisfaction, 0, 1) : 1;
            var consumers = group.Consumers.OrderByDescending(c => c.Draw_kW).ToList();
            bool goesShort = gets < 0.995;
            bool life = consumers.Any(c => c.DesignId == LifeSupportRows.RowId);
            return new PowerLine(group.Name, PowerBars.GroupColour((group.Tier?.TierRank ?? 1) - 1), PowerWords.UseName(group),
                goesShort ? carried ? "Goes short when the batteries run out" : PowerWords.Getting(gets) : string.Join(", ", consumers.Select(c => PowerWords.Consumer(c, power.LifeSupportColonists))),
                PowerWords.Kw(needs), power.Demand_kW > 0 ? (float)(needs / power.Demand_kW) : 0)
            {
                Alert = goesShort ? !carried && gets < 0.5 ? Kit.Danger : Kit.Warning : null,
                Parts = consumers.Select(c => (PowerWords.Consumer(c, power.LifeSupportColonists),
                    PowerWords.Kw(c.Draw_kW) + (c.Nameplate_kW > c.Draw_kW + 1e-6 ? $" (busy: {PowerWords.Kw(c.Nameplate_kW)})" : ""),
                    needs > 0 ? (float)(c.Draw_kW / needs) : 0)).ToList(),
                Note = life ? LifeSupportRows.ColonyLine(power) : "",
            };
        }

        static PowerRow OrderRow(ColonyPowerView power, ColonyPowerPriorityGroup group, int position)
        {
            string name = PowerWords.UseName(group);
            if (!group.IsBattery)
                return PowerCards.OrderRow(group.Name, position, PowerBars.GroupColour((group.Tier?.TierRank ?? 1) - 1), name,
                    group.Tier?.Demand_kW > 0 ? PowerWords.Kw(group.Tier.Demand_kW) : "idle", $"{name}: gets its power after everything above it.");
            bool discharge = group.Entry == PowerPriorityEntry.BatteryDischarge;
            string tip = discharge ? "When the plants cannot keep up, the batteries make up the rest for everything below this line. What is above it gets no help from them."
                : "The batteries take what is spare at this point. Put this higher and they fill sooner, but what is below may go without.";
            return PowerCards.OrderRow(group.Name, position, Kit.Teal, name, power.StoreMax_kJ > 0 ? "" : "no batteries yet", tip);
        }
    }
}
