using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Blueprints;

public class ShipDesignBlueprint : Blueprint
{
    public struct ShipArmorBlueprint
    {
        public string Id { get; set; }
        /// <summary>The sides' (belt's) thickness, mm: bow and stern too.</summary>
        public uint Thickness { get; set; }
        /// <summary>The top and bottom's thickness, mm. Left out: as thick as the sides.</summary>
        public uint? TopBottomThickness { get; set; }
    }

    public struct ShipComponentBlueprint
    {
        public string Id { get; set; }
        public uint Amount { get; set; }
    }

    public string Name { get; set; }
    public bool Tanker { get; set; }
    public bool Station { get; set; }
    public ShipArmorBlueprint Armor { get; set; }
    public List<ShipComponentBlueprint> Components { get; set; }
    /// <summary>The design's own layout rules over the default style (null: none), as the designer's Layout Rules panel sets them.</summary>
    public ShipLayoutRules? Layout { get; set; }
    /// <summary>Sensors and scanners mounted dorsal or ventral on the hull's spine (null: none), as a saved design keeps them.</summary>
    public List<ShipSpineMount>? SpineMountSlots { get; set; }
    /// <summary>Slots pinned or held in the design's layout (null: none), as a saved design keeps them.</summary>
    public List<ShipLayoutPin>? LayoutPins { get; set; }

}