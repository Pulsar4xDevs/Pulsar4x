namespace Pulsar4X.Api;

/// <summary>
/// Where a part of a ship's hull tree stands when nothing holds it (<see cref="ShipHullNode.Loose"/>): its middle, metres in the
/// ship's frame (+X fore, +Y port, +Z up), and the ways its own fore and up point there.
/// </summary>
public readonly record struct ShipHullPose(double X, double Y, double Z,
    double ForeX = 1, double ForeY = 0, double ForeZ = 0, double UpX = 0, double UpY = 0, double UpZ = 1);

/// <summary>
/// One part of a ship built on hull mounts: a hull mount (a ring, a truss, a hub) or a component. It is held by mount point
/// <see cref="ParentPoint"/> of part <see cref="ParentId"/>, by its own mount point <see cref="Point"/>, the two facing each other;
/// or it is loose (<see cref="ParentId"/> null) at <see cref="Loose"/>. The ship itself hangs from its one loose part: a design with
/// more than one is not finished.
/// </summary>
/// <param name="Id">The part's number, its own within the design.</param>
/// <param name="ComponentDesignId">The component design it is a copy of.</param>
public sealed record ShipHullNode(int Id, string ComponentDesignId)
{
    public int? ParentId { get; init; }
    public string? ParentPoint { get; init; }
    public string? Point { get; init; }

    /// <summary>How far it is turned about the joint, degrees.</summary>
    public double RollDeg { get; init; }

    /// <summary>Where it stands when it is loose; null for the middle of the ship, facing fore.</summary>
    public ShipHullPose? Loose { get; init; }
}

/// <summary>
/// How a ship built on hull mounts goes together: its parts and what holds each. The k-th part of a component design here is copy k
/// of it on the ship (its layout slot), and the design's component list counts the same parts.
/// </summary>
public sealed record ShipHullSpec(IReadOnlyList<ShipHullNode> Nodes);
