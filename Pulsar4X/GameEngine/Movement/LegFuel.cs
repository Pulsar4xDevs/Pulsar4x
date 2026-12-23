using System;

namespace Pulsar4X.Movement;

/// <summary>
/// How much fuel one leg needs, and how much to leave with (docs/design/goals-memory-and-convenience.md, "Refuelling at
/// move boundaries"). Kilograms and m/s, no entities. A ship decides this before it departs, never from a share of its tank.
/// </summary>
public static class LegFuel
{
    /// <summary>Spare Δv we load for, on top of the leg.</summary>
    public const double LoadMargin = 0.10;

    /// <summary>
    /// Spare Δv the fuel aboard must cover, or we stop for more. Below <see cref="LoadMargin"/>, so a ship that has just
    /// loaded for the leg does not stop again when the window moved a little.
    /// </summary>
    public const double StopMargin = 0.05;

    /// <summary>Fuel burnt for <paramref name="deltaV"/>. <paramref name="dry"/> is everything but usable fuel, cargo included.</summary>
    public static double Burn(double dry, double deltaV, double exhaustVelocity)
        => dry * (Math.Exp(deltaV / exhaustVelocity) - 1);

    /// <summary>The fuel aboard flies the leg and its margin.</summary>
    public static bool Covers(double dry, double stored, double legDv, double exhaustVelocity)
        => stored >= Burn(dry, legDv * (1 + StopMargin), exhaustVelocity);

    /// <summary>
    /// The fuel to have aboard when we leave, at most the tank. It may be less than is aboard already.
    /// <para><paramref name="destinationPrice"/> is what a kilogram costs there, or null when it has none, or too little to
    /// come back on. A kilogram carried there costs e^(Δv / ve) kilograms here, so we carry only what the leg needs unless
    /// fuel there is dearer than that. Otherwise we want enough for both ways, and once we have to load, a full tank.</para>
    /// </summary>
    public static double Target(double dry, double stored, double capacity, double legDv, double exhaustVelocity,
        double priceHere, double? destinationPrice)
    {
        if (destinationPrice is { } there && there <= priceHere * Math.Exp(legDv / exhaustVelocity))
            return Math.Min(capacity, Burn(dry, legDv * (1 + LoadMargin), exhaustVelocity));

        double bothWays = Burn(dry, 2 * legDv * (1 + LoadMargin), exhaustVelocity);
        return stored >= bothWays ? bothWays : capacity;
    }
}
