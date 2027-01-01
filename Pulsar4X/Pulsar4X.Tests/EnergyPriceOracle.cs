using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Hand-derived embodied energy and prices for tests (energy economy phase 5). Written out from the
/// data files and the delivery settings, not from EmbodiedEnergy or EnergyPricing, so a test that
/// compares the two checks the calculator.
/// </summary>
static class EnergyPriceOracle
{
    static Dictionary<string, double>? _extraction;

    /// <summary>"ExtractionEnergy" of every mineral, kWh/kg, read straight from minerals.json.</summary>
    public static IReadOnlyDictionary<string, double> ExtractionFromData
    {
        get
        {
            if (_extraction != null)
                return _extraction;
            var map = new Dictionary<string, double>();
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine("Data", "basemod", "TemplateFiles", "minerals.json")));
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.GetProperty("Type").GetString() != "Mineral")
                    continue;
                var payload = entry.GetProperty("Payload");
                map[payload.GetProperty("UniqueID").GetString()!] = payload.GetProperty("ExtractionEnergy").GetDouble();
            }
            return _extraction = map;
        }
    }

    /// <summary>One mineral's extraction energy, kWh per kg (every mineral is 1 kg a unit).</summary>
    public static double Ext(string mineral) => ExtractionFromData[mineral];

    public static double Iron_kWh => Ext("iron");
    public static double Water_kWh => Ext("water");

    /// <summary>materials.json methalox: 4,250 kWh and 4,250 hydrocarbons per 8,500 units.</summary>
    public static double Methalox_kWh => (1748 + 1950 * Ext("hydrocarbons") + 6650 * Oxygen_kWh) / 8500;
    /// <summary>Oxygen's stated kWh a kg (air separation; no recipe).</summary>
    public static double Oxygen_kWh => 0.48;

    /// <summary>materials.json stainless steel: 70 kWh, 88 iron + 11 chromium + 1 hydrocarbons per 100 units.</summary>
    public static double Steel_kWh => (70 + 88 * Ext("iron") + 11 * Ext("chromium") + 1 * Ext("hydrocarbons")) / 100;

    /// <summary>
    /// Delivery to the Ceres depot by hand, kWh per kg: the stock miner (dry 50,809 kg with its crew quarters and bunks, warp power 2 MW,
    /// bleed 0.5, bubble 4/3 GJ to open, 15 kW to hold) warps the settings' distance along the belt
    /// (radial 0 is priced as falling: bleed-capped at half its drive speed of
    /// int(2e6 / 50,809 x 1000) = 39,363 m/s; 42,174 before the crew-rules bunks and reactor), back full with 1,000 t and out empty.
    /// Energy per leg = 4e6/3 kJ + 15 kW x distance / speed; over the 1,000,000 kg hold.
    /// </summary>
    /// <summary>
    /// Embodied energy of fissile fuel, kWh/kg, from its recipe in the data (checked by
    /// EnergyPhase6Tests against EmbodiedEnergy).
    /// </summary>
    public const double Fissile_kWhPerKg = 400 + 100 * 10.0 + 10 * 0.3; // EnergyCost + 100 fissionables x 10 + 10 hydrocarbons x 0.3, one 1 kg unit

    public static double Delivery_kWhPerKg(Game game)
    {
        double au = game.Settings.DepotDeliveryDistance_AU;
        if (!(au > 0))
            return 0;
        // Crew rules: the miner's 6 crew bunks (+1,387 kg dry, 50,809 kg) slow its drive: int(2e6 / 50,809 x 1000) = 39,363 m/s
        // (40,467 at 49,422 kg). Item 19: its 1 t jump drive (+4 kg armour, 51,813 kg): int(2e6 / 51,813 x 1000) = 38,600 m/s.
        // Fuel tanks (11 Dec 2026): 50 kg fittings on each of its two tanks (51,913 kg): int(2e6 / 51,913 x 1000) = 38,525 m/s.
        // Designer-3d item 7: its structural supports (+260 kg, 52,173 kg): int(2e6 / 52,173 x 1000) = 38,334 m/s.
        // 19-23 Dec part changes (+72 kg, 52,245 kg, EnergyPricing.ReferenceHauler): int(2e6 / 52,245 x 1000) = 38,281 m/s.
        // Two-tier warp (24 Dec 2026): four 330 kg drives at EvP 4 (1.32e8 warp power) and a 10 t reactor (57,568 kg):
        // 1.32e8 / 57,568 x 1000 = 2,292,941 m/s, no longer rounded to whole m/s. Bleed-capped at 0.73 (level 1).
        // Bubble: 1.32e8 x 0.04 x 0.88^2 = 4,088,832 kJ to open, 1.32e8 x 6e-7 x 0.88^2 = 61.33 kW to hold (level 2).
        // 25-28 Dec structural supports and hull sections (-489 kg, 57,079 kg): 1.32e8 / 57,079 x 1000 = 2,312,584 m/s.
        double speed = 1.32e8 / 60336 * 1000 * 0.73;
        double legKJ = 1.32e8 * 0.04 * 0.88 * 0.88 + 1.32e8 * 0.0000006 * 0.88 * 0.88 * (au * UniversalConstants.Units.MetersPerAu / speed);
        // Energy phase 6: the turbine's fissile fuel for that energy (50 kW of heat per 15 kW,
        // 40e9 kJ per kg) at its embodied energy.
        double fuelKWh = legKJ * 50 / 40e9 / 15 * Fissile_kWhPerKg;
        int legs = game.Settings.DepotDeliveryRoundTrip ? 2 : 1;
        return legs * (legKJ / 3600 + fuelKWh) / 1_000_000;
    }

    /// <summary>E x credits per kWh x (1 + markup), to the cent.</summary>
    public static decimal Ask(Game game, double kWh)
        => Cents(kWh * game.Settings.CreditsPerKWh * (1 + game.Settings.PriceMarkup));

    public static decimal Bid(Game game, double kWh)
        => Cents(kWh * game.Settings.CreditsPerKWh * (1 + game.Settings.PriceMarkup) * game.Settings.SeedBidShare);

    public static decimal FuelAsk(Game game) => Ask(game, Methalox_kWh + Delivery_kWhPerKg(game));
    public static decimal IronAsk(Game game) => Ask(game, Iron_kWh + Delivery_kWhPerKg(game));
    public static decimal IronBid(Game game) => Bid(game, Iron_kWh + Delivery_kWhPerKg(game));
    public static decimal WaterAsk(Game game) => Ask(game, Water_kWh + Delivery_kWhPerKg(game));

    /// <summary>Half the iron bid, to 4 places.</summary>
    public static decimal LotPrice(Game game) => Math.Max(0.01m, Math.Round(IronBid(game) / 2m, 4, MidpointRounding.AwayFromZero));

    static decimal Cents(double credits)
    {
        if (!(credits > 0))
            return 0;
        decimal d = Math.Round((decimal)credits, 2, MidpointRounding.AwayFromZero);
        return d < 0.01m ? 0.01m : d;
    }
}
