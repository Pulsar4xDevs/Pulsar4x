namespace Pulsar4X.Api;

/// <summary>
/// Where a part of a ship's hull tree stands when nothing holds it (<see cref="ShipHullNode.Loose"/>): its middle, metres in the
/// ship's frame (+X fore, +Y port, +Z up), and the ways its own fore and up point there.
/// </summary>
public readonly record struct ShipHullPose(double X, double Y, double Z,
    double ForeX = 1, double ForeY = 0, double ForeZ = 0, double UpX = 0, double UpY = 0, double UpZ = 1);

/// <summary>How a hull section holds a part (<see cref="ShipHullNode.Place"/>).</summary>
public enum ShipHullPlace
{
    /// <summary>Two hull sections joined end to end: <see cref="ShipHullNode.Point"/> on <see cref="ShipHullNode.ParentPoint"/>.</summary>
    End,
    /// <summary>A component inside the section. Where in it is worked out from all it holds.</summary>
    Inside,
    /// <summary>On the section's skin: a component standing on it, or another section strapped to its side.</summary>
    Skin,
}

/// <summary>
/// One part of a ship built from hull sections: a section, or a component in or on one. It is held by the section
/// <see cref="ParentId"/>, or it is loose (<see cref="ParentId"/> null) at <see cref="Loose"/>. The ship itself hangs from its one loose
/// part: a design with more than one is not finished.
/// </summary>
/// <param name="Id">The part's number, its own within the design.</param>
/// <param name="ComponentDesignId">The component design it is a copy of.</param>
public sealed record ShipHullNode(int Id, string ComponentDesignId)
{
    public int? ParentId { get; init; }
    public ShipHullPlace Place { get; init; }

    /// <summary>The end of the holder it is joined to; for a part on the skin, "side" or the end face ("fore", "aft") it stands on.</summary>
    public string? ParentPoint { get; init; }

    /// <summary>Its own end it is joined by; for a component on the skin, the side of it that stands on the hull. Null: the usual one.</summary>
    public string? Point { get; init; }

    /// <summary>On the skin: how far along the holder, -1 its aft end to 1 its fore end; on an end face, how far out from the middle, 0 to 1.</summary>
    public double Along { get; init; }

    /// <summary>On the skin: where round the holder's axis, degrees from port (0) up over the top (90).</summary>
    public double AngleDeg { get; init; }

    /// <summary>How far it is turned about the joint, degrees.</summary>
    public double RollDeg { get; init; }

    /// <summary>Parts put on together, evenly round their holder, share a number: the designer moves them as one. Null: it stands alone.</summary>
    public int? Group { get; init; }

    /// <summary>Where it stands when it is loose; null for the middle of the ship, facing fore.</summary>
    public ShipHullPose? Loose { get; init; }
}

/// <summary>
/// How a ship built from hull sections goes together: its parts and what holds each. The k-th part of a component design here is copy k
/// of it on the ship (its layout slot), and the design's component list counts the same parts.
/// </summary>
public sealed record ShipHullSpec(IReadOnlyList<ShipHullNode> Nodes);
