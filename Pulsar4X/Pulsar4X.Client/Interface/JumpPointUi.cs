using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Where a jump point leads, as the player knows it. The server names a destination only once one of our ships has
    /// been through (or we know that system some other way); until then the point leads to an unexplored star.
    /// </summary>
    public static class JumpPointUi
    {
        public const string Unexplored = "Leads to an unexplored star";

        /// <summary>"Leads to Sol", or <see cref="Unexplored"/> while we do not know the system there.</summary>
        public static string LeadsTo(JumpPointView jump, IClientGalaxy? galaxy)
        {
            string? name = null;
            if (jump.DestinationSystemId is { } id && galaxy != null)
                name = galaxy.KnownSystems.FirstOrDefault(k => k.SystemId == id)?.Name ?? galaxy.GetSystem(id)?.Name;
            return string.IsNullOrEmpty(name) ? Unexplored : "Leads to " + name;
        }
    }
}
