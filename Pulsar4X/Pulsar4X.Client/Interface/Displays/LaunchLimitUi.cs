using System;
using System.Globalization;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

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
            return limit.ReachesOrbit && group.PadReachesOrbit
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

    public enum Cap { None, Slip, Pads }

    /// <summary>
    /// Which of the two holds ship size down here: the smaller, or the one that is missing (no pad, or none that reaches orbit, before
    /// no yard). None when they match or there is no surface cap.
    /// </summary>
    public static Cap Limiting(LaunchLimitView limit)
    {
        if (!limit.OnSurface)
            return Cap.None;
        if (limit.Pad_kg <= 0 || !limit.ReachesOrbit)
            return Cap.Pads;
        if (!limit.HasGroundYard)
            return Cap.Slip;
        if (limit.Pad_kg == limit.Slip_kg)
            return Cap.None;
        return limit.Pad_kg < limit.Slip_kg ? Cap.Pads : Cap.Slip;
    }

    /// <summary>The colony's limits with one ground yard's own slip in place of the largest.</summary>
    public static LaunchLimitView ForSlip(LaunchLimitView limit, double slip_kg) => limit with { HasGroundYard = true, Slip_kg = slip_kg };

    public static string Slip(LaunchLimitView limit) => limit.HasGroundYard ? Tonnes(limit.Slip_kg) : "none";

    public static string Pads(LaunchLimitView limit)
        => limit.Pad_kg <= 0 ? "none" : limit.ReachesOrbit ? Tonnes(limit.Pad_kg) : "out of reach";

    static string Marker(LaunchLimitView limit) => Limiting(limit) switch
    {
        Cap.Slip => "  <- slip limits",
        Cap.Pads => "  <- pads limit",
        _ => "",
    };

    /// <summary>"Slip 85 t | Pads 64.6 t  &lt;- pads limit": the two limits, and the one that caps ship size.</summary>
    public static string SideBySide(LaunchLimitView limit)
        => limit.OnSurface ? $"Slip {Slip(limit)} | Pads {Pads(limit)}{Marker(limit)}" : NoSurfaceCap;

    /// <summary><see cref="SideBySide"/> on one line for a place on the ground, the capping limit in the warning colour, <see cref="Tooltip"/> on hover.</summary>
    public static void Draw(LaunchLimitView limit)
    {
        var cap = Limiting(limit);
        ImGui.BeginGroup();
        Kit.Small("Slip " + Slip(limit), cap == Cap.Slip ? Kit.Warning : null);
        ImGui.SameLine(0, 0);
        Kit.Small(" | ", Kit.Faint);
        ImGui.SameLine(0, 0);
        Kit.Small("Pads " + Pads(limit), cap == Cap.Pads ? Kit.Warning : null);
        if (cap != Cap.None)
        {
            ImGui.SameLine(0, 0);
            Kit.Small(Marker(limit), Kit.Warning);
        }
        ImGui.EndGroup();
        Tooltip(limit);
    }

    /// <summary>
    /// One yard's slip as a chip with the mass large: "Slip limit 85 t". <paramref name="limit"/> is the colony's limits with this
    /// yard's slip, or null for a yard in orbit; pads that lift less are only named on hover. As tall as a button, to stand beside one.
    /// </summary>
    public static void DrawSlip(double slip_kg, LaunchLimitView? limit, bool brief = false)
    {
        const float pad = SlipPad;
        string label = SlipLabel(brief);
        float height = Kit.Measure(label, Kit.BodyPx).Y + 14;
        string mass = Tonnes(slip_kg);
        var labelSize = Kit.Measure(label, Kit.SmallPx);
        var massSize = Kit.Measure(mass, Kit.TitlePx);
        var at = ImGui.GetCursorScreenPos();
        var size = new Vector2(SlipWidth(slip_kg, brief), height);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(at, at + size, Kit.U32(Kit.Alpha(Kit.Violet, 0.18f)), 7f);
        dl.AddRect(at, at + size, Kit.U32(Kit.Alpha(Kit.Violet, 0.45f)), 7f, ImDrawFlags.None, 1f);
        Kit.TextAt(at + new Vector2(pad, (height - labelSize.Y) / 2), label, Kit.Violet, Kit.SmallPx);
        Kit.TextAt(at + new Vector2(pad + labelSize.X + 8, (height - massSize.Y) / 2), mass, Kit.Text, Kit.TitlePx);
        ImGui.Dummy(size);
        if (Kit.BeginBarTip("Heaviest ship this yard can build", mass))
            Kit.EndBarTip(double.IsPositiveInfinity(slip_kg) ? "" : "For heavier ships, design a shipyard with a bigger slip.", PadsNote(limit));
    }

    const float SlipPad = 10;

    static string SlipLabel(bool brief) => brief ? "Slip" : "Slip limit";

    /// <summary>How wide <see cref="DrawSlip"/> is.</summary>
    public static float SlipWidth(double slip_kg, bool brief = false)
        => SlipPad * 2 + Kit.Measure(SlipLabel(brief), Kit.SmallPx).X + 8 + Kit.Measure(Tonnes(slip_kg), Kit.TitlePx).X;

    /// <summary>What to know of the pads when they lift less than the yard builds, else empty.</summary>
    public static string PadsNote(LaunchLimitView? limit)
        => limit == null || Limiting(limit) != Cap.Pads ? ""
            : limit.Pad_kg <= 0 ? "There is no launch pad here to launch it from."
            : !limit.ReachesOrbit ? "The launch pads here cannot reach orbit."
            : $"The launch pads here lift only {Pads(limit)}.";

    /// <summary>
    /// <see cref="Tip"/> drawn, for the item before it: the figure, the slip and the pads as bars against the most this world allows,
    /// and what to do about it.
    /// </summary>
    public static void Tooltip(LaunchLimitView limit)
    {
        if (!limit.OnSurface)
        {
            Kit.Tip(NoSurfaceCap);
            return;
        }
        if (!Kit.BeginBarTip($"Largest ship you can launch from {limit.BodyName}", Largest(limit), limit.Largest_kg > 0 ? null : Kit.Warning))
            return;
        var cap = Limiting(limit);
        double slip = limit.HasGroundYard ? limit.Slip_kg : 0, pads = limit.ReachesOrbit ? limit.Pad_kg : 0;
        // Against the ceiling here, or the larger of the two where there is none.
        double full = double.IsFinite(limit.BodyCap_kg) && limit.BodyCap_kg > 0 ? limit.BodyCap_kg : Math.Max(slip, pads);
        Kit.BarTipRow("Shipyard slip", Slip(limit), Share(slip), cap == Cap.Slip ? Kit.Warning : null);
        Kit.BarTipRow("Launch pads", Pads(limit), Share(pads), cap == Cap.Pads ? Kit.Warning : null);
        Kit.EndBarTip(Advice(limit), Ceiling(limit));

        float Share(double kg) => double.IsPositiveInfinity(kg) ? 1 : full > 0 && double.IsFinite(full) ? (float)(kg / full) : 0;
    }

    /// <summary>The same in a few plain lines, for a tooltip that is only text.</summary>
    public static string Tip(LaunchLimitView limit)
        => limit.OnSurface ? $"Largest ship from {limit.BodyName}: {Largest(limit)}\n{SideBySide(limit)}\n{Advice(limit)}\n{Ceiling(limit)}" : NoSurfaceCap;

    /// <summary>What would let a heavier ship leave from here.</summary>
    public static string Advice(LaunchLimitView limit)
    {
        if (limit.Pad_kg <= 0)
            return "Build a Spaceport to launch ships from here.";
        if (!limit.ReachesOrbit)
            return $"These pads fall short of orbit. Build a Spaceport rated for {Speed(limit.LowOrbitDv_mps)} or more.";
        if (!limit.HasGroundYard)
            return "Build a shipyard on the ground to build ships here.";
        if (limit.Largest_kg >= limit.BodyCap_kg * 0.999)
            return "This is as heavy as a ship gets here. Build larger ones in orbit.";
        return Limiting(limit) switch
        {
            Cap.Slip => "For heavier ships, build a shipyard with a bigger slip.",
            Cap.Pads => "For heavier ships, build a Spaceport with bigger launch pads.",
            _ => "For heavier ships, you need a bigger slip and bigger launch pads.",
        };
    }

    /// <summary>The most this world allows, whatever is built on it.</summary>
    public static string Ceiling(LaunchLimitView limit)
        => limit.OnSurface ? $"No ship over {Tonnes(limit.BodyCap_kg)} can leave {limit.BodyName}'s surface. Yards in orbit have no such ceiling." : NoSurfaceCap;

    public static string Factor(LaunchLimitView limit) => limit.Factor.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Speed(double dv_mps) => dv_mps.ToString("N0", CultureInfo.InvariantCulture) + " m/s";
}
