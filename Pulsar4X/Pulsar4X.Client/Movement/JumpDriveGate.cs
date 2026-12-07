namespace Pulsar4X.Client
{
    /// <summary>
    /// Why the fleet window greys out Jump. The snapshot's <c>CanJump</c> only says a jump drive is fitted (for a fleet,
    /// on some ship). A hull too heavy for its drive or a store too small ever to hold a jump is not on the snapshot,
    /// so the server refuses or fails those when the order runs.
    /// </summary>
    public static class JumpDriveGate
    {
        /// <summary>Null when Jump may be offered, else the tooltip.</summary>
        public static string? Refusal(bool canJump, bool fleet)
        {
            if (canJump)
                return null;
            return fleet
                ? "No ship in this fleet has a jump drive, so it cannot jump."
                : "This ship has no jump drive, so it cannot jump.";
        }
    }
}
