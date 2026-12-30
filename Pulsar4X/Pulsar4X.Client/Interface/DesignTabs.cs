using System;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The Design window's tabs: All designs | Ships | Stations | Ship Parts | Facilities | Ground Units | Ground Parts | Ground Groups. Each tab but the first is a
/// designer with its own working draft, by dev tool key; the missile designer has no tab and is reached from All designs. No ImGui
/// here, so it can be tested.
/// </summary>
public static class DesignTabs
{
    public const string Ship = "ship-design";
    public const string Station = "station-design";
    public const string Component = "component-design";
    public const string Facility = "facility-design";
    public const string Missile = "missile-design";
    public const string GroundUnit = "ground-unit-design";
    public const string GroundKit = "ground-kit-design";
    public const string GroundGroup = "ground-group-design";

    public static readonly string[] Labels = { "All designs", "Ships", "Stations", "Ship Parts", "Facilities", "Ground Units", "Ground Parts", "Ground Groups" };

    /// <summary>The designer behind each of <see cref="Labels"/>; null is the list of designs.</summary>
    static readonly string?[] Keys = { null, Ship, Station, Component, Facility, GroundUnit, GroundKit, GroundGroup };

    /// <summary>The tab lit while the designer <paramref name="key"/> shows (null: the list of designs), or -1 when it has no tab.</summary>
    public static int IndexOf(string? key) => Array.IndexOf(Keys, key);

    public static string? KeyAt(int index) => Keys[index];

    /// <summary>
    /// A colony installation: it stands on a planet and cannot be fitted to a ship, a fighter or a missile. Its mounts say so, not
    /// its ComponentType, as warehouses and power plants are not of type "Facility" and one ship part is.
    /// </summary>
    public static bool IsFacility(ComponentTemplateSummary template)
        => (template.MountFlags & ComponentMountFlags.PlanetInstallation) != 0
           && (template.MountFlags & (ComponentMountFlags.ShipComponent | ComponentMountFlags.Fighter | ComponentMountFlags.Missile)) == 0;

    /// <summary>
    /// The designer that opens the saved design <paramref name="designId"/>: a part made from a facility template opens under Facility,
    /// and a station design opened as a ship opens under Stations.
    /// </summary>
    public static string DesignerFor(string key, string? designId, ComponentDesignsSnapshot? designs)
    {
        if (key == Ship && designId != null && designs?.ShipDesigns.FirstOrDefault(d => d.Id == designId) is { IsStation: true })
            return Station;
        if (key != Component || designs?.Designs.FirstOrDefault(d => d.Id == designId) is not { } design)
            return key;
        return designs.Templates.FirstOrDefault(t => t.Id == design.TemplateId) is { } template && IsFacility(template) ? Facility : Component;
    }
}
