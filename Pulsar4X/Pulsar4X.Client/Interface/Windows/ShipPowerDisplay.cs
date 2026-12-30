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
    /// A ship's power in cards (docs/design/ui-power-window.md): what makes it and what uses it, the twin of
    /// <see cref="ColonyPowerDisplay"/>. Shown by the Power window and by the fleet window's Power tab. Reads only
    /// <see cref="ShipPowerView"/>, which only the owner gets.
    /// </summary>
    public static class ShipPowerDisplay
    {
        /// <summary>The whole page for a window that has no heading of its own for it: how the ship stands, then the cards.</summary>
        public static void Page(ShipPowerView power, int shipId, Action<GameCommand>? submit)
        {
            Kit.PushBody();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
            if (Kit.BeginCard("power-overview"))
                PowerCards.Overview(PowerPicture.Of(power), MeterTip(power));
            Kit.EndCard();
            Display(power, shipId, submit);
            ImGui.PopStyleVar();
            Kit.PopFont();
        }

        /// <summary>The cards. With <paramref name="submit"/> the order things get power in can be changed.</summary>
        public static void Display(ShipPowerView power, int shipId, Action<GameCommand>? submit)
        {
            if (Kit.BeginCard("power-sources"))
                Sources(power);
            Kit.EndCard();
            if (Kit.BeginCard("power-uses"))
                Uses(power, shipId, submit);
            Kit.EndCard();
        }

        public static string MeterTip(ShipPowerView power)
            => $"The ship can make {PowerWords.Kw(power.Generation_kW)} now and needs {PowerWords.Kw(ShipPowerTotals.Demand_kW(power))}."
               + (power.StoreMax_kJ > 0 ? "\nIts batteries cover short bursts, such as a warp." : "");

        // ---- Production ----------------------------------------------------------------------------------------------

        static void Sources(ShipPowerView power)
        {
            Kit.Title("Production", Kit.BodyPx + 1);
            var past = PowerWords.Even(power.History);
            if (power.Sources.Count == 0)
                Kit.Small("There is no power plant aboard.", Kit.Muted);
            var lines = power.Sources.Select(s => SourceLine(s) with { Past = past.Select(p => Made(p, s.Kind)).ToList() }).ToList();
            if (power.StoreMax_kJ > 0)
                lines.Add(PowerCards.Batteries(PowerWords.Batteries(power.Battery_kW, power.StoredFraction, power.StoreMax_kJ, power.MaxDischarge_kW,
                    ShipPowerTotals.Demand_kW(power), PowerPicture.Of(power).BatteryTime_s, ship: true, solar: false), power.StoredFraction, power.StoreMax_kJ)
                    with { Past = past.Select(p => p.Batteries).ToList() });
            PowerCards.GraphAndLines("power-sources", past.Select(p => p.To).ToList(), lines);
        }

        static double Made(ShipPowerSampleView p, string kind) => kind switch
        {
            "Solar" => p.Solar,
            "RTG" => p.Isotopes,
            "Reactor" => p.Reactor,
            _ => p.Cells,
        };

        /// <summary>What a group of loads got, or null for one the ship keeps no record of (a miner draws a dig at a time).</summary>
        static Func<ShipPowerSampleView, double>? Used(string kind) => kind switch
        {
            "Engines and warp" => p => p.Engines,
            "Sensors" => p => p.Sensors,
            "Other loads" => p => p.OtherLoads,
            _ => null,
        };

        static PowerLine SourceLine(ShipPowerSourceRow s)
        {
            string fuel = (s.FuelName ?? "fuel").ToLowerInvariant();
            string sentence = s.Note ?? (s.DecayRemaining is { } left ? $"Never needs fuel, but fades: {left * 100:0}% of new"
                : s.RunwayAtFull_s is { } runway ? $"Enough {fuel} for {PowerWords.Span(runway)} at full power"
                : s.FuelRemaining_kg is { } kg ? $"{Stringify.Mass(kg, "0.#")} of {fuel} left"
                : s.Kind == "Solar" ? "Runs on sunlight" : "");
            string note = s.HalfLife_years is { } half ? $"Its power halves every {half:0.#} years."
                : s.FuelRemaining_kg is { } stock ? $"{Stringify.Mass(stock, "0.#")} of {fuel} is aboard." : "";
            string name = s.Kind == "RTG" ? "Radioisotope generator" : s.Kind;
            return new PowerLine(s.Kind, PowerBars.SourceColour(s.Kind), s.Count > 1 ? $"{s.Count:N0} x {name}" : name, sentence,
                $"{PowerWords.Kw(s.Making_kW)} of {PowerWords.Kw(s.Output_kW)}", s.Output_kW > 0 ? (float)(s.Making_kW / s.Output_kW) : 0)
            {
                Alert = s.Note != null ? Kit.Warning : null,
                Note = s.Name + (note.Length > 0 ? ". " + note : ""),
            };
        }

        // ---- Consumption ---------------------------------------------------------------------------------------------

        static void Uses(ShipPowerView power, int shipId, Action<GameCommand>? submit)
        {
            var order = ShipPowerPriority.Order(power);
            bool ordering = PowerCards.UsesHeading(shipId, submit != null && power.HasPlant, ShipPowerPriority.IsDefault(order), out bool reset);
            if (reset)
                submit!(new SetShipPowerPriorityCommand(shipId, ShipPowerPriority.Default));
            var past = PowerWords.Even(power.History);
            var times = past.Select(p => p.To).ToList();
            var lines = UseLines(power, past);
            if (ordering)
            {
                PowerCards.Graph("power-uses", times, lines);
                var rows = order.Select((entry, i) => OrderRow(power, order, entry, i + 1)).ToList();
                PowerCards.OrderRows("power-uses", "##shipPowerOrder", rows, (from, to) =>
                {
                    if (ShipPowerPriority.MoveCommand(shipId, order, from, to) is { } command)
                        submit!(command);
                });
                return;
            }
            if (lines.Count == 0)
                Kit.Small("Nothing aboard uses power.", Kit.Muted);
            PowerCards.GraphAndLines("power-uses", times, lines);
        }

        static List<PowerLine> UseLines(ShipPowerView power, IReadOnlyList<ShipPowerSampleView> past)
        {
            var lines = new List<PowerLine>();
            double all = LifeSupportRows.LoadScale_kW(power);
            float Of(double kW) => all > 0 ? (float)(kW / all) : 0;
            // Life support is one line, first, standing in for the engine's own group of it.
            if (LifeSupportRows.ShipRow(power, PowerBars.GroupColour(0), all) is { } life)
            {
                double needs = LifeSupportRows.Demand_kW(power), gets = Math.Clamp(power.LifeSupportServedFraction, 0, 1);
                lines.Add(new PowerLine(life.Id, life.Chip, life.Name,
                    gets < 0.995 ? PowerWords.Getting(gets) : power.LifeSupportCrew > 0 ? $"Air, heat and water for {power.LifeSupportCrew:N0} crew" : "Air, heat and water",
                    PowerWords.Kw(needs), Of(needs))
                {
                    Alert = gets < 0.995 ? Kit.Danger : null,
                    Past = past.Select(p => p.LifeSupport).ToList(),
                });
            }
            foreach (var g in LifeSupportRows.OtherGroups(power))
            {
                bool miners = g.Kind == "Miners", waiting = g.State == "Charging", idle = g.State == "Idle";
                double gets = g.Satisfaction ?? (g.State == "No power" ? 0 : 1);
                bool goesShort = !waiting && !idle && (gets < 0.995 || g.State == "Partial");
                lines.Add(new PowerLine(g.Kind, PowerBars.GroupColour(lines.Count), g.Kind,
                    waiting ? "Waiting for the batteries to fill" : goesShort ? g.Satisfaction == null ? "Running short" : PowerWords.Getting(gets)
                        : string.Join(", ", g.Loads.Select(l => l.Count > 1 ? $"{l.Count:N0} x {l.Name}" : l.Name)),
                    miners ? "only when digging" : idle ? "off" : PowerWords.Kw(g.Demand_kW), miners || idle ? 0 : Of(g.Demand_kW))
                {
                    Alert = waiting ? Kit.Warning : goesShort ? gets < 0.5 ? Kit.Danger : Kit.Warning : null,
                    Parts = g.Loads.Select(l => (l.Count > 1 ? $"{l.Count:N0} x {l.Name}" : l.Name,
                        l.Draw_kW > 0 ? idle ? $"{PowerWords.Kw(l.Draw_kW)} when on" : PowerWords.Kw(l.Draw_kW) : l.Note ?? "",
                        !idle && g.Demand_kW > 0 ? (float)(l.Draw_kW / g.Demand_kW) : 0)).ToList(),
                    Note = g.Note ?? "",
                    Past = Used(g.Kind) is { } used ? past.Select(used).ToList() : new List<double>(),
                });
            }
            return lines;
        }

        static PowerRow OrderRow(ShipPowerView power, IReadOnlyList<ShipPowerPriorityEntry> order, ShipPowerPriorityEntry entry, int position)
        {
            string batteries = power.StoreMax_kJ > 0 ? "" : "no batteries";
            return entry switch
            {
                ShipPowerPriorityEntry.MustRun => PowerCards.OrderRow("must-run", position, PowerBars.GroupColour(0), "Life support and engines", "always first",
                    "They always get their power first, and the batteries always help them. This line cannot be moved."),
                ShipPowerPriorityEntry.Loads => PowerCards.OrderRow("loads", position, PowerBars.GroupColour(2), "Sensors and everything else",
                    ShipPowerPriority.LoadsBackedByBatteries(order) ? "batteries help" : "",
                    "Below the line where the batteries fill up, these wait until the batteries are full. Between the two battery lines, the batteries keep them running."),
                ShipPowerPriorityEntry.BatteryDischarge => PowerCards.OrderRow("discharge", position, Kit.Teal, "Batteries help from here down", batteries,
                    "When the plant cannot keep up, the batteries also help what is between this line and the one where they fill up."),
                _ => PowerCards.OrderRow("charge", position, Kit.Teal, "Batteries fill up here", batteries,
                    "The batteries take what is spare at this point. What is below waits until they are full, and never drains them."),
            };
        }

        // ---- The state in words, for other windows --------------------------------------------------------------------

        /// <summary>State words and colour for the whole ship: charging with loads waiting is amber, not "no power".</summary>
        public static (string Words, Vector4 Colour) State(ShipPowerView power)
        {
            // Charging with the loads waiting is not a shortage: the plant runs flat out into the
            // batteries, and the engine serves sensors and other loads once they are full.
            if (power.LoadsWaitOnCharge)
                return ("charging batteries", PowerRing.PartialColour);
            double share = ShipPowerTotals.Share(power);
            return (PowerRing.WordsFor(share), PowerRing.ColourFor(share, PowerRing.BatteryCovers(power)));
        }

        /// <summary>
        /// The state for a narrow column (the ship Summary tab): one word or two that fit on one line,
        /// with the long form for the hover. "Charging" instead of "charging batteries".
        /// </summary>
        public static (string Words, Vector4 Colour, string Tooltip) ShortState(ShipPowerView power)
        {
            var (words, colour) = State(power);
            if (power.LoadsWaitOnCharge)
            {
                string tip = "Charging batteries: the plant runs flat out into the batteries, and sensors and other loads wait until they are full"
                    + (power.Battery_kW > 0 && power.TimeToFullOrEmpty_s is { } full ? $" (full in {Duration(full)})" : "") + ".";
                return ("Charging", colour, tip);
            }
            return (Capitalise(words), colour, Capitalise(words));
        }

        static string Duration(double seconds) => PowerWords.Span(seconds);

        static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
