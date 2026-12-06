using Pulsar4X.Components;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;

namespace Pulsar4X.Industry
{
    /// <summary>
    /// A faction can mark its own component and ship designs obsolete. An obsolete design is not
    /// started as new production; ships, stock and jobs already queued keep working.
    /// See docs/plans/obsolete-designs.md.
    /// </summary>
    public static class ObsoleteDesigns
    {
        public const string Refusal = "That design is obsolete.";

        /// <summary>True for a component or ship design marked obsolete. Materials are never obsolete.</summary>
        public static bool IsObsolete(IConstructableDesign design)
            => design is ComponentDesign { IsObsolete: true } or ShipDesign { IsObsolete: true };
    }
}
