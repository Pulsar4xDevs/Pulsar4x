namespace Pulsar4X.Api;

/// <summary>
/// The words the UI puts on people on the move: colonists in a ship's hold, and the migration offers (relocation
/// listings) a logistics office posts for them. One place, so the Shipping tab, the fleet Trade and Haul pairs and the
/// cargo lists say the same thing. The engine's cargo projection uses <see cref="CargoKind"/> and
/// <see cref="CargoDescription"/>. No ImGui.
/// </summary>
public static class MigrationLabels
{
    /// <summary>The kind of a colonist cargo row (<see cref="CargoItemView.ItemKind"/>), and the cargo pickers' category for it.</summary>
    public const string CargoKind = "Colonists";

    /// <summary>The tag after a colonist row's or a migration offer's name.</summary>
    public const string Badge = "[Colonists]";

    /// <summary>The Shipping tab's heading over the migration offers.</summary>
    public const string SectionTitle = "Migration offers (colonists)";

    /// <summary>What a colonist row in a hold is.</summary>
    public const string CargoDescription =
        "People migrating between colonies through migration offers, not ordinary freight. "
        + "They join the population of the colony they land at, as far as it has room for them.";

    /// <summary>The hover text on a migration offer, wherever it is listed.</summary>
    public const string ListingTooltip =
        "Migration offer: colonists, not freight. A colony whose people outgrow its support, or are unhappy or starving, "
        + "posts how many want to leave; a colony in the same system with room for them posts how many it will take. "
        + "Both need a Logistics Office. Any ship with Passenger Quarters can carry them on a Trade order, "
        + "another faction's too when both sides grant Trade, and the carrier is paid a fare on delivery. "
        + "The offer follows the population and does not use an office slot.";

    /// <summary>The Market tab's pointer when the book carries migration offers, which it does not list itself.</summary>
    public const string MarketTabNote = "Migration offers for colonists are on the Shipping tab.";

    /// <summary>True for a colonist row in a hold.</summary>
    public static bool IsColonists(CargoItemView item) => item.ItemKind == CargoKind;

    /// <summary>A market good's name, with <see cref="Badge"/> when it is a migration offer.</summary>
    public static string ListingName(MarketGoodView good) => good.Relocation ? good.Name + " " + Badge : good.Name;
}
