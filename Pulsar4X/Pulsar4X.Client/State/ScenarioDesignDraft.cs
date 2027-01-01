using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>
/// The designs a user scenario adds or changes: component designs, starting ship designs, and
/// which designs and starting ships each base colony or faction has. Engine-free; the host's
/// writer turns it into componentDesigns.json, shipDesigns.json, colonies.json and factions.json.
/// An id already in the base replaces that base design.
/// </summary>
public sealed class ScenarioDesignsDraft
{
    public List<ComponentDesignDraft> ComponentDesigns { get; set; } = new ();
    public List<ShipDesignDraft> ShipDesigns { get; set; } = new ();
    public List<StartingOwnerDraft> Owners { get; set; } = new ();

    public bool IsEmpty => ComponentDesigns.Count == 0 && ShipDesigns.Count == 0 && Owners.Count == 0;
}

/// <summary>A component design: a template and the values of some of its properties. Properties
/// left out keep the template's default.</summary>
public sealed class ComponentDesignDraft
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public List<DesignPropertyDraft> Properties { get; set; } = new ();
}

public sealed class DesignPropertyDraft
{
    public string Key { get; set; } = "";
    public double Value { get; set; }
}

/// <summary>A ship design: armor and component designs with counts.</summary>
public sealed class ShipDesignDraft
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ArmorId { get; set; } = "";
    public int ArmorThickness { get; set; } = 1;
    /// <summary>The top and bottom's armour; null: as thick as the sides' (<see cref="ArmorThickness"/>).</summary>
    public int? ArmorTopBottomThickness { get; set; }
    public bool Tanker { get; set; }
    public List<DesignAmountDraft> Components { get; set; } = new ();
}

public sealed class DesignAmountDraft
{
    public string Id { get; set; } = "";
    public int Amount { get; set; } = 1;
}

public enum StartingOwnerKind
{
    Colony,
    Faction,
}

/// <summary>A base colony or faction whose design lists this scenario sets. The lists are the
/// whole lists the owner starts with, not additions. <see cref="Ships"/> are added to its fleets.</summary>
public sealed class StartingOwnerDraft
{
    public StartingOwnerKind Kind { get; set; }
    public string Id { get; set; } = "";
    public List<string> ComponentDesigns { get; set; } = new ();
    public List<string> ShipDesigns { get; set; } = new ();
    public List<StartingShipDraft> Ships { get; set; } = new ();
}

/// <summary>A starting ship, added to the owner's fleet named <see cref="FleetName"/> (made when
/// the owner has no fleet of that name).</summary>
public sealed class StartingShipDraft
{
    public string FleetName { get; set; } = "";
    public string DesignId { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>What the base scenario has loaded, for checking and filling a designs draft.</summary>
public sealed class ScenarioDesignCatalog
{
    /// <summary>Component template id to the names of its properties.</summary>
    public Dictionary<string, List<string>> Templates { get; set; } = new ();
    public HashSet<string> ComponentDesignIds { get; set; } = new ();
    public HashSet<string> ShipDesignIds { get; set; } = new ();

    /// <summary>Ship design id to the component design ids it uses.</summary>
    public Dictionary<string, List<string>> ShipDesignComponents { get; set; } = new ();

    /// <summary>Ship design id to the base design as a draft, which the creator copies to tweak it.</summary>
    public Dictionary<string, ShipDesignDraft> BaseShipDesigns { get; set; } = new ();
    public HashSet<string> ArmorIds { get; set; } = new ();

    /// <summary>Colony id to its design lists as the base has them.</summary>
    public Dictionary<string, StartingOwnerDraft> Colonies { get; set; } = new ();

    /// <summary>Faction id to its design lists as the base has them.</summary>
    public Dictionary<string, StartingOwnerDraft> Factions { get; set; } = new ();
}

/// <summary>The checks a designs draft must pass before it is written. Each problem names the
/// design or owner and the id that is wrong, so a typo never fails silently in game.</summary>
public static class ScenarioDesignRules
{
    public static List<string> Validate(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        var problems = new List<string>();

        var componentIds = new HashSet<string>(catalog.ComponentDesignIds, StringComparer.Ordinal);
        var draftComponentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var design in designs.ComponentDesigns)
        {
            string label = $"Component design '{design.Id}'";
            if (string.IsNullOrWhiteSpace(design.Id))
                problems.Add($"A component design ('{design.Name}') has no id.");
            else if (!draftComponentIds.Add(design.Id))
                problems.Add($"{label} is listed twice.");
            componentIds.Add(design.Id);

            if (string.IsNullOrWhiteSpace(design.Name))
                problems.Add($"{label} has no name.");

            if (!catalog.Templates.TryGetValue(design.TemplateId ?? "", out var propertyNames))
            {
                problems.Add($"{label}: the template '{design.TemplateId}' is not a loaded component template.");
                continue;
            }

            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in design.Properties)
            {
                if (!propertyNames.Contains(property.Key))
                    problems.Add($"{label}: the template '{design.TemplateId}' has no property '{property.Key}'.");
                else if (!seenKeys.Add(property.Key))
                    problems.Add($"{label}: the property '{property.Key}' is set twice.");
            }
        }

        var shipIds = new HashSet<string>(catalog.ShipDesignIds, StringComparer.Ordinal);
        var shipComponents = new Dictionary<string, List<string>>(catalog.ShipDesignComponents, StringComparer.Ordinal);
        var draftShipIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ship in designs.ShipDesigns)
        {
            string label = $"Ship design '{ship.Id}'";
            if (string.IsNullOrWhiteSpace(ship.Id))
                problems.Add($"A ship design ('{ship.Name}') has no id.");
            else if (!draftShipIds.Add(ship.Id))
                problems.Add($"{label} is listed twice.");
            shipIds.Add(ship.Id);
            shipComponents[ship.Id] = ship.Components.Select(c => c.Id).ToList();

            if (string.IsNullOrWhiteSpace(ship.Name))
                problems.Add($"{label} has no name.");
            if (!catalog.ArmorIds.Contains(ship.ArmorId ?? ""))
                problems.Add($"{label}: the armor '{ship.ArmorId}' is not a loaded armor.");
            if (ship.ArmorThickness < 0 || ship.ArmorTopBottomThickness < 0)
                problems.Add($"{label}: the armor thickness cannot be negative.");
            if (ship.Components.Count == 0)
                problems.Add($"{label} has no components.");

            foreach (var component in ship.Components)
            {
                if (!componentIds.Contains(component.Id))
                    problems.Add($"{label}: the component design '{component.Id}' is not in the base or this scenario.");
                if (component.Amount < 1)
                    problems.Add($"{label}: the amount of '{component.Id}' must be at least 1.");
            }
        }

        var seenOwners = new HashSet<(StartingOwnerKind, string)>();
        foreach (var owner in designs.Owners)
        {
            string kind = owner.Kind == StartingOwnerKind.Colony ? "Colony" : "Faction";
            string label = $"{kind} '{owner.Id}'";
            var known = owner.Kind == StartingOwnerKind.Colony ? catalog.Colonies : catalog.Factions;
            if (!known.ContainsKey(owner.Id ?? ""))
            {
                problems.Add($"{label} is not a {kind.ToLowerInvariant()} in the base scenario.");
                continue;
            }
            if (!seenOwners.Add((owner.Kind, owner.Id!)))
                problems.Add($"{label} is listed twice.");

            foreach (var id in owner.ComponentDesigns)
            {
                if (!componentIds.Contains(id))
                    problems.Add($"{label}: the component design '{id}' is not in the base or this scenario.");
            }

            var ownerComponents = new HashSet<string>(owner.ComponentDesigns, StringComparer.Ordinal);
            foreach (var id in owner.ShipDesigns)
            {
                if (!shipIds.Contains(id))
                {
                    problems.Add($"{label}: the ship design '{id}' is not in the base or this scenario.");
                    continue;
                }
                foreach (var componentId in shipComponents.GetValueOrDefault(id) ?? new List<string>())
                {
                    if (!ownerComponents.Contains(componentId))
                        problems.Add($"{label}: the ship design '{id}' uses the component design '{componentId}', which is not in its component designs.");
                }
            }

            var ownerShips = new HashSet<string>(owner.ShipDesigns, StringComparer.Ordinal);
            foreach (var ship in owner.Ships)
            {
                if (!ownerShips.Contains(ship.DesignId))
                    problems.Add($"{label}: the starting ship '{ship.Name}' uses the ship design '{ship.DesignId}', which is not in its ship designs.");
                if (string.IsNullOrWhiteSpace(ship.Name))
                    problems.Add($"{label}: a starting ship of design '{ship.DesignId}' has no name.");
                if (string.IsNullOrWhiteSpace(ship.FleetName))
                    problems.Add($"{label}: the starting ship '{ship.Name}' has no fleet name.");
            }
        }

        return problems;
    }
}
