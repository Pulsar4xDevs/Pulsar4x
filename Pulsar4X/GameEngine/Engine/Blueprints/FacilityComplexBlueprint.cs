using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    /// <summary>
    /// A facility complex (basemod <c>facilityComplexes.json</c>), such as the spaceport complex: the members that stand together, the ground
    /// reserved for each of them, the ways and clear ground inside it, and the growth corridor kept free on its outward side.
    /// <para>All lengths are metres in the complex's own frame: +X along its long axis, +Y outward, away from the colony. The anchor edge is
    /// y = 0; members grow from it outward, so nothing built moves.</para>
    /// </summary>
    public class FacilityComplexBlueprint : Blueprint
    {
        /// <summary>A rectangle in the complex's frame: its middle, its length along X and width along Y.</summary>
        public class RectBlueprint
        {
            public double X { get; set; }
            public double Y { get; set; }
            public double Length { get; set; }
            public double Width { get; set; }
        }

        /// <summary>One role in the complex, such as "spaceport", with the envelopes reserved for its copies.</summary>
        public class MemberBlueprint
        {
            public string Role { get; set; } = "";
            /// <summary>Component templates that fill this role. Matched first.</summary>
            public List<string> TemplateIds { get; set; } = new();
            /// <summary>The facility kind (<see cref="Pulsar4X.Colonies.Layout.FacilityFootprints.KindOf"/>) that fills it when no template id matches; empty: none.</summary>
            public string Kind { get; set; } = "";
            /// <summary>One envelope per copy, filled in this order.</summary>
            public List<RectBlueprint> Envelopes { get; set; } = new();
            /// <summary>The largest facility the reserved tier holds, length by width; mod validation checks each envelope holds it.</summary>
            public double MaxLengthM { get; set; }
            public double MaxWidthM { get; set; }
            /// <summary>Steepest ground it stands on, rise over run.</summary>
            public double SlopeLimit { get; set; } = 0.18;
            /// <summary>The roles it must stand directly beside.</summary>
            public List<string> Adjoins { get; set; } = new();
        }

        /// <summary>The shared runway: reserved at its longest (<see cref="MaxLength"/> by <see cref="MaxWidth"/>), first laid at the start size.</summary>
        public class RunwayBlueprint
        {
            public double X { get; set; }
            public double Y { get; set; }
            public double StartLength { get; set; } = 600;
            public double StartWidth { get; set; } = 30;
            public double MaxLength { get; set; } = 900;
            public double MaxWidth { get; set; } = 45;
            /// <summary>How far the approach zone reaches past each end of the longest runway, and how wide it is out there.</summary>
            public double ApproachLength { get; set; } = 300;
            public double ApproachFarWidth { get; set; } = 120;
            public double SlopeLimit { get; set; } = 0.03;
        }

        /// <summary>A launch pad of the spaceport, in the complex's frame. Its downrange leads away from the runway.</summary>
        public class PadBlueprint
        {
            public double X { get; set; }
            public double Y { get; set; }
        }

        /// <summary>A way inside the complex: from, to and width.</summary>
        public class WayBlueprint
        {
            /// <summary>"Service" or "Taxiway".</summary>
            public string Kind { get; set; } = "Service";
            public double FromX { get; set; }
            public double FromY { get; set; }
            public double ToX { get; set; }
            public double ToY { get; set; }
            public double Width { get; set; } = 12;
        }

        /// <summary>Another set of members for constrained sites, with its own envelopes; only tried when no full complex fits.</summary>
        public class VariantBlueprint
        {
            public string Name { get; set; } = "";
            public List<MemberBlueprint> Members { get; set; } = new();
            public RunwayBlueprint? Runway { get; set; }
            public List<PadBlueprint> LaunchPads { get; set; } = new();
            public List<WayBlueprint> Ways { get; set; } = new();
            /// <summary>Depth of the growth corridor beyond the outward edge, metres.</summary>
            public double GrowthDepth { get; set; } = 400;
        }

        /// <summary>What players read, such as "Spaceport Complex".</summary>
        public string Name { get; set; } = "";

        /// <summary>The full complex.</summary>
        public VariantBlueprint Full { get; set; } = new() { Name = "full" };

        /// <summary>The compact variant, last resort; null: none.</summary>
        public VariantBlueprint? Compact { get; set; }

        /// <summary>Whether a surface colony reserves one of these when it is founded, before anything else is placed.</summary>
        public bool ReservedAtFounding { get; set; }

        /// <summary>Whether the mirrored arrangement may be tried as well.</summary>
        public bool AllowMirror { get; set; } = true;
    }
}
