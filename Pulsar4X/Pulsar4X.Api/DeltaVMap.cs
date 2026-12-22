using System;
using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>
/// ADA-284: a star system's delta-v map, KSP subway style, from one body (the hub: the faction's home planet in the system). Each row
/// is one planet or moon: its line leaves its <see cref="DeltaVBodyLeg.FromBodyId"/>'s low orbit with a transfer burn, captures into
/// its own low orbit, and lands. The launch and landing legs are the ones a Spaceport pays launch fuel for (ADA-352).
/// </summary>
/// <param name="SystemId">The star system.</param>
/// <param name="HubId">The planet whose low orbit the planets' transfers leave from.</param>
/// <param name="OriginId">The body asked for (the colony's), the hub or one of its moons.</param>
/// <param name="Bodies">The hub first, then each planet by distance from the star with its moons after it.</param>
/// <param name="Reason">Empty on success; why the map is empty otherwise.</param>
public sealed record DeltaVMapView(string SystemId, int HubId, int OriginId, IReadOnlyList<DeltaVBodyLeg> Bodies, string Reason)
{
    public static DeltaVMapView None(string systemId, string reason) => new(systemId, -1, -1, Array.Empty<DeltaVBodyLeg>(), reason);
}

/// <summary>
/// One body's legs on the delta-v map, m/s. <see cref="Depth"/> 0 is the hub, 1 a planet (or a moon of the hub), 2 a moon of another
/// planet. <see cref="TransferDv_mps"/> leaves <see cref="FromBodyId"/>'s low orbit (its intercept, <see cref="FromIntercept"/>); <see cref="CaptureDv_mps"/> brakes into this
/// body's low orbit (an aerocapture could do it with air, <see cref="Atmosphere"/>); <see cref="LandingDv_mps"/> and
/// <see cref="LaunchDv_mps"/> are between low orbit and the ground (0 landing with air: aerobraking). <see cref="FromHubDv_mps"/> is
/// the whole way from the hub's low orbit to this body's.
/// </summary>
public sealed record DeltaVBodyLeg(int BodyId, string Name, int FromBodyId, int Depth)
{
    public double TransferDv_mps { get; init; }
    public double CaptureDv_mps { get; init; }
    public double LandingDv_mps { get; init; }
    public double LaunchDv_mps { get; init; }
    public double FromHubDv_mps { get; init; }
    public double LowOrbitAltitude_m { get; init; }
    public bool Atmosphere { get; init; }
    /// <summary>False for a gas or ice giant: no ground to land on.</summary>
    public bool Landable { get; init; }
    public bool IsMoon { get; init; }
    /// <summary>
    /// A moon of a planet other than the hub: its line leaves the planet's intercept (the arrival hyperbola), not its low orbit, and
    /// <see cref="TransferDv_mps"/> brakes that arrival at the moon's orbit; <see cref="CaptureDv_mps"/> then brakes the fall into
    /// the moon's low orbit.
    /// </summary>
    public bool FromIntercept { get; init; }
}
