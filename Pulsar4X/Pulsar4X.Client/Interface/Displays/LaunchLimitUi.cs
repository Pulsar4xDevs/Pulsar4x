using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The words for how heavy a ship a colony can build and launch (<see cref="LaunchLimitView"/>).</summary>
public static class LaunchLimitUi
{
    public const string NoSurfaceCap = "In orbit: no surface cap. A yard here builds up to its own slip, and needs no launch pad.";

    public static string Tonnes(double kg)
        => double.IsPositiveInfinity(kg) ? "any mass" : (kg / 1000).ToString("#,0.#", CultureInfo.InvariantCulture) + " t";

    /// <summary>What an installation's pads or slip take at this place, or empty when it has neither.</summary>
    public static string Row(InstallationGroup group, LaunchLimitView? limit)
    {
        if (limit == null)
            return "";
        if (group.PadLimit_kg > 0)
            return limit.ReachesOrbit
                ? $"launches ships up to {Tonnes(group.PadLimit_kg)} from {limit.BodyName}"
                : $"launches no ships: low orbit from {limit.BodyName} takes {Speed(limit.LowOrbitDv_mps)}";
        if (group.SlipLimit_kg > 0)
            return group.Orbital || !limit.OnSurface
                ? $"builds hulls up to {Tonnes(group.SlipLimit_kg)} in orbit, no surface cap"
                : $"builds hulls up to {Tonnes(group.SlipLimit_kg)} on {limit.BodyName}";
        return "";
    }

    /// <summary>The largest ship built and launched from the ground, or "none".</summary>
    public static string Largest(LaunchLimitView limit) => limit.Largest_kg > 0 ? Tonnes(limit.Largest_kg) : "none";

    /// <summary>What sets <see cref="Largest"/>, in a few words.</summary>
    public static string LargestNote(LaunchLimitView limit)
    {
        if (limit.Pad_kg <= 0)
            return "no launch pad: build a Spaceport";
        if (!limit.ReachesOrbit)
            return "the Spaceport cannot reach low orbit";
        if (!limit.HasGroundYard)
            return "no ground shipyard";
        if (limit.Pad_kg < limit.Slip_kg)
            return "limited by the launch pads";
        return limit.Slip_kg < limit.Pad_kg ? "limited by the slip" : "slip and pads match";
    }

    /// <summary>The place's own figures, then <see cref="Explain"/>. Broken into lines, as a kit tooltip does not wrap.</summary>
    public static string Tip(LaunchLimitView limit)
    {
        if (!limit.OnSurface)
            return Explain(limit);
        string pads = limit.Pad_kg > 0 ? Tonnes(limit.Pad_kg) : "none";
        string slips = limit.HasGroundYard ? Tonnes(limit.Slip_kg) : "none";
        string orbital = limit.OrbitalSlip_kg > 0 ? $"\nYard in orbit: hulls up to {Tonnes(limit.OrbitalSlip_kg)}, no surface cap" : "";
        return $"Largest ship built and launched from {limit.BodyName}: {Largest(limit)} ({LargestNote(limit)})\n"
               + $"Launch pads: {pads}\nGround slips: {slips}{orbital}\n\n{Explain(limit)}";
    }

    /// <summary>The rule: why the limit differs from the Earth rating.</summary>
    public static string Explain(LaunchLimitView limit)
    {
        if (!limit.OnSurface)
            return NoSurfaceCap;
        return $"Pads and ground slips are rated for Earth, where none takes more than {Tonnes(limit.EarthCap_kg)}.\n"
               + $"The climb from {limit.BodyName} takes {Speed(limit.ClimbDv_mps)}, so a rating counts x{Factor(limit)} here: at most {Tonnes(limit.BodyCap_kg)}.\n"
               + "The same top rating takes about 220 t on Earth, 380 t on Mars and 825 t on Luna.\n"
               + "A ship must fit both the slip that builds it and the pad that launches it.\n"
               + $"The Spaceport's rated delta-v must also reach low orbit: {Speed(limit.LowOrbitDv_mps)} here.\n"
               + "Drydocks in orbit and station yards have no surface cap.";
    }

    public static string Factor(LaunchLimitView limit) => limit.Factor.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Speed(double dv_mps) => dv_mps.ToString("N0", CultureInfo.InvariantCulture) + " m/s";
}
