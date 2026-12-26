using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;

namespace Pulsar4X.Movement;

/// <summary>A moment of a pass: where the ship is and how it moves about the body, and the heat flux into its skin.</summary>
public class AerobrakePoint
{
    [JsonProperty] public DateTime At { get; internal set; }
    [JsonProperty] public Vector3 Position { get; internal set; }
    [JsonProperty] public Vector3 Velocity { get; internal set; }
    [JsonProperty] public double HeatFluxWm2 { get; internal set; }
}

/// <summary>
/// The ship is in the air on a pass, from coming into it to leaving it. The flight was worked out on the way in
/// (<see cref="DragArc.Fly"/>) and <see cref="AerobrakeProcessor"/> moves the ship from one <see cref="Points"/> entry to the next: it
/// keeps an <see cref="Orbits.OrbitDB"/> all through, the path it would coast on from the last point. The pass belongs to the ship and
/// not to the order that led to it: cancelling the order stops the burn still to come, not the air.
/// </summary>
public class AerobrakeDB : BaseDataBlob
{
    [JsonProperty] public Entity Body { get; internal set; }
    [JsonProperty] public List<AerobrakePoint> Points { get; internal set; } = new();
    /// <summary>The next point to reach.</summary>
    [JsonProperty] public int Next { get; internal set; } = 1;
    /// <summary>A burn is planned at the lowest point: the points end there, and the rest of the pass is flown out from it.</summary>
    [JsonProperty] public bool EndsAtLowest { get; internal set; }
    /// <summary>That burn, against the path, m/s; 0 once it is called off.</summary>
    [JsonProperty] public double BurnMs { get; internal set; }
    /// <summary>The hull's heat limit, W/m² (<see cref="Ships.AerobrakeHeatLimit"/>).</summary>
    [JsonProperty] public double HeatLimitWm2 { get; internal set; }

    /// <summary>Heat flux over the hull's limit at <paramref name="at"/>, 0..1.</summary>
    public double HeatShareAt(DateTime at)
    {
        if (!(HeatLimitWm2 > 0) || Points.Count < 2 || at <= Points[0].At || (at >= Points[^1].At && !EndsAtLowest))
            return 0;
        int i = 1;
        while (i < Points.Count - 1 && Points[i].At < at)
            i++;
        var a = Points[i - 1];
        var b = Points[i];
        double u = Math.Clamp((at - a.At).TotalSeconds / Math.Max((b.At - a.At).TotalSeconds, 1e-3), 0, 1);
        return Math.Clamp((a.HeatFluxWm2 + u * (b.HeatFluxWm2 - a.HeatFluxWm2)) / HeatLimitWm2, 0, 1);
    }

    public override object Clone() => new AerobrakeDB
    {
        Body = Body, Points = new List<AerobrakePoint>(Points), Next = Next, EndsAtLowest = EndsAtLowest, BurnMs = BurnMs, HeatLimitWm2 = HeatLimitWm2,
    };
}
