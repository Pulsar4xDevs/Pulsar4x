namespace Pulsar4X.Api;

/// <summary>
/// The words the UI puts on people on the move: colonists in a ship's hold, and the people waiting in a colony's passenger
/// ledger. One place, so the Shipping and Workforce tabs, the fleet Passengers rows and the cargo lists say the same thing.
/// The engine's cargo projection uses <see cref="CargoKind"/> and <see cref="CargoDescription"/>. No ImGui.
/// </summary>
public static class MigrationLabels
{
    /// <summary>The kind of a colonist cargo row (<see cref="CargoItemView.ItemKind"/>), and the cargo pickers' category for it.</summary>
    public const string CargoKind = "Colonists";

    /// <summary>The tag after a colonist row's or a migration route's name.</summary>
    public const string Badge = "[Colonists]";

    /// <summary>The heading over a colony's migration status.</summary>
    public const string SectionTitle = "Migration (colonists)";

    /// <summary>What a colonist row in a hold is.</summary>
    public const string CargoDescription =
        "People migrating between colonies on the Passengers goal, not ordinary freight. "
        + "They join the population of the colony they land at, as far as it has room for them.";

    /// <summary>The hover text on migration, wherever it is shown.</summary>
    public const string ListingTooltip =
        "Migration offer: colonists, not freight. People who outgrow their colony's support, or are unhappy or starving, sign up "
        + "to leave; so do civilians drawn by a colony in the same system that pays higher wages and has open jobs and housing room. "
        + "No Logistics Office is needed at either end. Any ship with Passenger Quarters carries them on the Passengers goal, "
        + "another faction's too when both sides grant Trade, and the carrier is paid a fare on delivery. Trade and Haul never carry colonists.";

    /// <summary>The Market tab's pointer to migration, which the market does not list.</summary>
    public const string MarketTabNote = "Migration of colonists is on the Shipping tab.";

    /// <summary>True for a colonist row in a hold.</summary>
    public static bool IsColonists(CargoItemView item) => item.ItemKind == CargoKind;

    /// <summary>A market good's name, with <see cref="Badge"/> when it is an old relocation listing.</summary>
    public static string ListingName(MarketGoodView good) => good.Relocation ? good.Name + " " + Badge : good.Name;

    /// <summary>"120 Humans [Colonists] waiting for Luna (80 for wages and jobs, 40 crowded out), 1 ship on the route".</summary>
    public static string RouteLine(PassengerRouteView route)
    {
        var parts = new System.Collections.Generic.List<string>();
        if (route.Voluntary > 0)
            parts.Add(Count(route.Voluntary) + " for wages and jobs");
        if (route.Pushed > 0)
            parts.Add(Count(route.Pushed) + " crowded out");
        string ships = route.Ships switch
        {
            0 => "no ship on the route yet",
            1 => "1 ship on the route",
            _ => route.Ships + " ships on the route",
        };
        return Count(route.Pushed + route.Voluntary) + " " + route.Species + " " + Badge + " waiting for " + route.DestinationName
            + " (" + string.Join(", ", parts) + "), " + ships;
    }

    static string Count(long people) => people.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
}
