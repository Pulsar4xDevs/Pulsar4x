using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>Where a plot is in its life: held for a facility, claimed by a queued build, built on, or left free for a later one that fits.</summary>
    public enum PlotStatus
    {
        Reserved,
        Queued,
        Built,
        Freed,
    }

    /// <summary>Ground kept clear of buildings and unrelated roads.</summary>
    public enum ClearanceKind
    {
        /// <summary>Beyond the end of a runway.</summary>
        Approach,
        /// <summary>Downrange of a launch pad.</summary>
        LaunchCorridor,
    }

    public enum LayoutRoadKind
    {
        /// <summary>A branch to a lot.</summary>
        Local,
        /// <summary>Between major complexes, wider than a branch.</summary>
        Main,
        /// <summary>A road of the terrain map, rerouted round the colony (<see cref="ColonyLayoutRoad.RegionalRoadId"/>).</summary>
        Regional,
        /// <summary>Inside a complex, such as the shipyard's road to the launch pads.</summary>
        Service,
        Taxiway,
    }

    /// <summary>Where a complex's own frame lies in the colony frame: its origin, and the heading of its local +X.</summary>
    public readonly record struct ColonyTransform(Vec2 OriginM, double HeadingRad);

    /// <summary>A straight bridge deck between two dry banks, colony frame.</summary>
    public readonly record struct ColonyBridge(Vec2 FromM, Vec2 ToM);

    /// <summary>A launch pad, colony frame, and the heading launches leave it on, radians counter-clockwise from east.</summary>
    public readonly record struct ColonyLaunchPad(Vec2 PositionM, double DownrangeRad);

    /// <summary>
    /// One placed facility complex (such as the spaceport complex): its definition, where and how it is turned and mirrored, which variant,
    /// the ground it reserves and the growth corridor kept free beyond it on its outward side.
    /// </summary>
    public sealed class ColonyComplex
    {
        public string Id { get; set; } = "";
        public string DefinitionId { get; set; } = "";
        public ColonyTransform Transform { get; set; }
        public bool Mirrored { get; set; }
        public string Variant { get; set; } = "";
        /// <summary>The reserved plot, colony frame: a simple polygon, which need not be convex.</summary>
        public List<Vec2> ReservedBoundary { get; set; } = new();
        /// <summary>Kept free for upgrades past the reserved tier, which extend the plot into it; null when there is none.</summary>
        public RotatedRect? GrowthCorridor { get; set; }
        /// <summary>Whether it was reserved when the colony was founded; that reservation is kept when its members are gone.</summary>
        public bool Founding { get; set; }
        /// <summary>The spaceport's launch pads, each with its stored downrange heading (away from the runway).</summary>
        public List<ColonyLaunchPad> LaunchPads { get; set; } = new();
        /// <summary>
        /// Whether its members are packed together in rows from its gate as they are built (every complex not reserved at founding), rather
        /// than each standing in a fixed envelope of the blueprint. Its plots are then made as members come, each its footprint.
        /// </summary>
        public bool Packed { get; set; }
        /// <summary>For a packed complex, the lanes after the first (the blueprint's way), as distances out from its anchor edge, metres.</summary>
        public List<double> Lanes { get; set; } = new();

        public ColonyComplex Clone() => new()
        {
            Id = Id, DefinitionId = DefinitionId, Transform = Transform, Mirrored = Mirrored, Variant = Variant,
            ReservedBoundary = new List<Vec2>(ReservedBoundary), GrowthCorridor = GrowthCorridor, Founding = Founding,
            LaunchPads = new List<ColonyLaunchPad>(LaunchPads), Packed = Packed, Lanes = new List<double>(Lanes),
        };
    }

    /// <summary>
    /// The ground of one facility: in a complex (<see cref="ComplexId"/>) or standalone. <see cref="Envelope"/> is what is reserved, room to
    /// upgrade included; <see cref="Footprint"/> is what stands there now, null until built. Keyed to its installation by
    /// <see cref="Pulsar4X.Components.ComponentInstance.UniqueID"/>, since freed slot ids are reused.
    /// </summary>
    public sealed class ColonyPlot
    {
        public string Id { get; set; } = "";
        public PlotStatus Status { get; set; }
        public string? InstallationId { get; set; }
        public string? DesignId { get; set; }
        /// <summary>Its role in its complex, such as "spaceport" or "shipyard"; for a standalone plot the facility's kind.</summary>
        public string Role { get; set; } = "";
        public string? ComplexId { get; set; }
        public RotatedRect Envelope { get; set; }
        public RotatedRect? Footprint { get; set; }

        public ColonyPlot Clone() => new()
        {
            Id = Id, Status = Status, InstallationId = InstallationId, DesignId = DesignId, Role = Role, ComplexId = ComplexId, Envelope = Envelope, Footprint = Footprint,
        };
    }

    /// <summary>Ground kept clear (see <see cref="ClearanceKind"/>), colony frame; a simple polygon, as an approach zone widens outward.</summary>
    public sealed class ColonyClearanceZone
    {
        public string Id { get; set; } = "";
        public ClearanceKind Kind { get; set; }
        public string? ComplexId { get; set; }
        public List<Vec2> Polygon { get; set; } = new();

        public ColonyClearanceZone Clone() => new() { Id = Id, Kind = Kind, ComplexId = ComplexId, Polygon = new List<Vec2>(Polygon) };
    }

    /// <summary>
    /// A road of the colony, colony frame: a polyline <see cref="WidthM"/> wide, with its bridges. A rerouted regional road names the terrain
    /// road it replaces and keeps that road's ends (<see cref="OriginM"/>, <see cref="DestinationM"/>); only the path between changes.
    /// </summary>
    public sealed class ColonyLayoutRoad
    {
        public string Id { get; set; } = "";
        public LayoutRoadKind Kind { get; set; }
        public double WidthM { get; set; }
        public List<Vec2> Points { get; set; } = new();
        public List<ColonyBridge> Bridges { get; set; } = new();
        /// <summary>The <see cref="ColonyRegionalRoad.Id"/> it reroutes, for a <see cref="LayoutRoadKind.Regional"/> road.</summary>
        public string? RegionalRoadId { get; set; }
        public Vec2? OriginM { get; set; }
        public Vec2? DestinationM { get; set; }

        public ColonyLayoutRoad Clone() => new()
        {
            Id = Id, Kind = Kind, WidthM = WidthM, Points = new List<Vec2>(Points), Bridges = new List<ColonyBridge>(Bridges),
            RegionalRoadId = RegionalRoadId, OriginM = OriginM, DestinationM = DestinationM,
        };
    }

    /// <summary>
    /// The saved layout of a surface colony: its ground (<see cref="Terrain"/>, which fixes the colony frame) and what stands or is reserved on it.
    /// The simulation changes it when facilities are installed, upgraded or removed; views only read it and key their caches to
    /// <see cref="LayoutRevision"/>. Seeded choices use the game seed, the colony and <see cref="AllocationCounter"/>, never the order of a
    /// dictionary, the clock or the client. Orbital stations have none.
    /// </summary>
    public class ColonyLayoutDB : BaseDataBlob
    {
        /// <summary>The placement rules this layout was made by. A layout from older rules is converted once.</summary>
        public const int CurrentGeneratorVersion = 1;

        [JsonProperty] public int GeneratorVersion { get; set; } = CurrentGeneratorVersion;

        /// <summary>One more with each change to the layout.</summary>
        [JsonProperty] public int LayoutRevision { get; set; }

        /// <summary>
        /// Attached when the colony was founded (<see cref="ColonyLayouts.Found"/>) but not made yet: no terrain, complexes or plots. The first
        /// read through <see cref="ColonyLayouts.Saved"/> or <see cref="ColonyLayouts.Ensure"/> makes it, so founding and game start stay cheap.
        /// </summary>
        [JsonProperty] public bool Pending { get; set; }

        /// <summary>One more with each allocation; seeds variation and new ids.</summary>
        [JsonProperty] public long AllocationCounter { get; set; }

        /// <summary>The base terrain, saved with the colony. It never changes, so copies share it.</summary>
        [JsonProperty] public ColonyTerrain Terrain { get; set; } = ColonyTerrain.Flat();

        [JsonIgnore] public ColonyFrame Frame => Terrain.Frame;

        [JsonProperty] public List<ColonyComplex> Complexes { get; set; } = new();
        [JsonProperty] public List<ColonyPlot> Plots { get; set; } = new();
        [JsonProperty] public List<ColonyClearanceZone> ClearanceZones { get; set; } = new();
        [JsonProperty] public List<ColonyLayoutRoad> Roads { get; set; } = new();

        public ColonyLayoutDB() { }

        public ColonyLayoutDB(ColonyTerrain terrain) => Terrain = terrain;

        public ColonyLayoutDB(ColonyLayoutDB db)
        {
            GeneratorVersion = db.GeneratorVersion;
            LayoutRevision = db.LayoutRevision;
            Pending = db.Pending;
            AllocationCounter = db.AllocationCounter;
            Terrain = db.Terrain;
            Complexes = db.Complexes.Select(c => c.Clone()).ToList();
            Plots = db.Plots.Select(p => p.Clone()).ToList();
            ClearanceZones = db.ClearanceZones.Select(z => z.Clone()).ToList();
            Roads = db.Roads.Select(r => r.Clone()).ToList();
        }

        public override object Clone() => new ColonyLayoutDB(this);
    }
}
