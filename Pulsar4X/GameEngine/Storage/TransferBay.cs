using System;
using Newtonsoft.Json;

namespace Pulsar4X.Storage;

/// <summary>
/// One working transfer bay (a shuttlebay, a rack or a Spaceport) and the rate it gives at a delta-v. Two kinds:
/// <list type="bullet">
/// <item>Flat (<see cref="RatedDv_mps"/> 0): <see cref="RateKgS"/> out to <see cref="RangeDv_mps"/>, 0 beyond. Ship shuttlebays, ordnance
/// racks, the Prefab Spaceport, and every bay in a save from before the curve.</item>
/// <item>Curved (the site-built Spaceport): the launch vehicle's payload by the rocket equation. Its propellant is what lifts
/// <see cref="PayloadKg"/> to <see cref="RatedDv_mps"/>; at a lower delta-v the same propellant lifts more, up to <see cref="MaxPayloadKg"/>,
/// at a higher one less, down to 1 kg at <see cref="RangeDv_mps"/> (<see cref="MaxRangeDv_mps"/>), and 0 beyond.</item>
/// </list>
/// The first two are saved as Item1 and Item2: they were a (rate, range) tuple before the curve, so older saves load.
/// </summary>
/// <param name="RateKgS">kg/s at the rated delta-v (flat: at any delta-v in range).</param>
/// <param name="RangeDv_mps">The furthest delta-v it reaches, m/s.</param>
/// <param name="RatedDv_mps">The delta-v <paramref name="RateKgS"/> is given at, m/s; 0 for a flat bay.</param>
/// <param name="ExhaustVelocity_mps">The vehicles' exhaust velocity, m/s.</param>
/// <param name="PayloadKg">Cargo a launch carries at the rated delta-v, kg.</param>
/// <param name="MaxPayloadKg">The most one vehicle holds, however short the hop, kg.</param>
/// <param name="DryMassKg">A vehicle's own mass, empty, kg.</param>
public readonly record struct TransferBay(
    [property: JsonProperty("Item1")] double RateKgS,
    [property: JsonProperty("Item2")] double RangeDv_mps,
    double RatedDv_mps = 0,
    double ExhaustVelocity_mps = 0,
    double PayloadKg = 0,
    double MaxPayloadKg = 0,
    double DryMassKg = 0)
{
    /// <summary>The payload at the end of a curved bay's range, kg.</summary>
    public const double MinPayloadKg = 1;

    /// <summary>The delta-v (m/s) at which a vehicle that lifts <paramref name="payloadKg"/> to <paramref name="ratedDv_mps"/> lifts only <see cref="MinPayloadKg"/>.</summary>
    public static double MaxRangeDv_mps(double ratedDv_mps, double exhaustVelocity_mps, double payloadKg, double dryMassKg)
        => exhaustVelocity_mps * Math.Log(1 + PropellantKg(ratedDv_mps, exhaustVelocity_mps, payloadKg, dryMassKg) / (dryMassKg + MinPayloadKg));

    static double PropellantKg(double ratedDv_mps, double exhaustVelocity_mps, double payloadKg, double dryMassKg)
        => (dryMassKg + payloadKg) * SpaceportFuel.FuelPerKg(ratedDv_mps, exhaustVelocity_mps);

    /// <summary>The bay's rate (kg/s, before crew) at a delta-v of <paramref name="dv_mps"/>.</summary>
    public double RateAt(double dv_mps)
    {
        // An unknown delta-v (no usable orbit) blocks nothing.
        if (double.IsNaN(dv_mps))
            return RateKgS;
        if (dv_mps > RangeDv_mps)
            return 0;
        if (RatedDv_mps <= 0)
            return RateKgS;
        double fuelPerKg = SpaceportFuel.FuelPerKg(dv_mps, ExhaustVelocity_mps);
        double payload = fuelPerKg > 0
            ? PropellantKg(RatedDv_mps, ExhaustVelocity_mps, PayloadKg, DryMassKg) / fuelPerKg - DryMassKg
            : MaxPayloadKg;
        return RateKgS * Math.Clamp(payload, MinPayloadKg, MaxPayloadKg) / PayloadKg;
    }
}
