namespace Pulsar4X.Api;

/// <summary>
/// Wording the engine and the API share for ships with no Ship Bridge (automated ships, docs/plans/bridge-levels-review.md).
/// The engine's CommandGate refuses with <see cref="AutomatedNoOrders"/>: its cause, then its fix.
/// </summary>
public static class CrewText
{
    /// <summary>Why an automated ship refuses an order of its own.</summary>
    public const string AutomatedCause = "Automated: this ship has no Ship Bridge, so it takes no orders of its own.";

    /// <summary>What would let it act: a fleet run by a Flag Bridge, or a Ship Bridge.</summary>
    public const string AutomatedFix =
        "Put it in a fleet whose flagship or HQ has a working Flag Bridge with a Flag Officer (it follows that fleet and uses fire control), or refit it with a Command Room.";

    /// <summary>The whole refusal: cause, then fix.</summary>
    public const string AutomatedNoOrders = AutomatedCause + " " + AutomatedFix;

    /// <summary>Why no captain can be seated on a ship whose rooms are all operations rooms.</summary>
    public const string NoCaptainSeat = "No room on this ship has a Captain seat. Refit a Command Room with one.";

    /// <summary>The ship designer's warning for the same ship.</summary>
    public const string NoCaptainSeatDesign = "No room has a Captain seat: the ship can only fly plotted actions.";

    /// <summary>The command line and reach fix for an automated ship: no Ship Bridge, no chair, no captain, so no reach to describe.</summary>
    public const string AutomatedSpan = "Automated: no Ship Bridge, takes no orders of its own; follows a Flag Bridge's fleet and uses fire control.";
}
