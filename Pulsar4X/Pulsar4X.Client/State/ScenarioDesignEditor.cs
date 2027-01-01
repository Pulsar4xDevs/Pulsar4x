using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>
/// The edits the scenario creator's Designs section makes to a <see cref="ScenarioDesignsDraft"/>,
/// without ImGui (plans/scenario-creator.md, Designs, slice 2). Nothing here checks the draft;
/// <see cref="ScenarioDesignRules.Validate"/> does, and the window shows its problems.
/// </summary>
public static class ScenarioDesignEditor
{
    /// <summary><paramref name="prefix"/>-1, -2 ... : the first that is not in <paramref name="taken"/>.</summary>
    public static string NewId(string prefix, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.Ordinal);
        int n = 1;
        while (used.Contains(prefix + "-" + n))
            n++;
        return prefix + "-" + n;
    }

    /// <summary>Every component design id the base or the draft has, sorted.</summary>
    public static List<string> ComponentDesignIds(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
        => catalog.ComponentDesignIds.Concat(designs.ComponentDesigns.Select(d => d.Id))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    /// <summary>Every ship design id the base or the draft has, sorted.</summary>
    public static List<string> ShipDesignIds(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
        => catalog.ShipDesignIds.Concat(designs.ShipDesigns.Select(d => d.Id))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    /// <summary>A new component design on <paramref name="templateId"/>, with a free
    /// <c>user-&lt;template&gt;-N</c> id and no properties set (each keeps the template's default).</summary>
    public static ComponentDesignDraft AddComponentDesign(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog, string templateId)
    {
        string id = NewId("user-" + templateId, ComponentDesignIds(designs, catalog));
        var design = new ComponentDesignDraft { Id = id, Name = templateId + " " + id.Substring(id.LastIndexOf('-') + 1), TemplateId = templateId };
        designs.ComponentDesigns.Add(design);
        return design;
    }

    /// <summary>Changes the template and drops the properties the new template does not have.</summary>
    public static void SetTemplate(ComponentDesignDraft design, string templateId, ScenarioDesignCatalog catalog)
    {
        design.TemplateId = templateId;
        var names = catalog.Templates.GetValueOrDefault(templateId) ?? new List<string>();
        design.Properties.RemoveAll(p => !names.Contains(p.Key));
    }

    /// <summary>The template's properties this design does not set yet, in template order.</summary>
    public static List<string> UnsetProperties(ComponentDesignDraft design, ScenarioDesignCatalog catalog)
    {
        var names = catalog.Templates.GetValueOrDefault(design.TemplateId) ?? new List<string>();
        return names.Where(n => design.Properties.All(p => p.Key != n)).ToList();
    }

    /// <summary>A new, empty ship design with a free <c>user-ship-N</c> id and the first armor.</summary>
    public static ShipDesignDraft AddShipDesign(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        string id = NewId("user-ship", ShipDesignIds(designs, catalog));
        var ship = new ShipDesignDraft
        {
            Id = id,
            Name = "Ship " + id.Substring(id.LastIndexOf('-') + 1),
            ArmorId = catalog.ArmorIds.OrderBy(a => a, StringComparer.Ordinal).FirstOrDefault() ?? "",
            ArmorThickness = 1,
        };
        designs.ShipDesigns.Add(ship);
        return ship;
    }

    /// <summary>A copy of the base ship design <paramref name="baseId"/>. With
    /// <paramref name="keepId"/> it keeps the base id, so it replaces that design in game;
    /// otherwise it gets a free <c>&lt;baseId&gt;-N</c> id and is a new design.</summary>
    public static ShipDesignDraft CopyBaseShipDesign(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog, string baseId, bool keepId)
    {
        var source = catalog.BaseShipDesigns[baseId];
        var ship = new ShipDesignDraft
        {
            Id = keepId ? baseId : NewId(baseId, ShipDesignIds(designs, catalog)),
            Name = keepId ? source.Name : source.Name + " (copy)",
            ArmorId = source.ArmorId,
            ArmorThickness = source.ArmorThickness,
            ArmorTopBottomThickness = source.ArmorTopBottomThickness,
            Tanker = source.Tanker,
            Components = source.Components.Select(c => new DesignAmountDraft { Id = c.Id, Amount = c.Amount }).ToList(),
        };
        designs.ShipDesigns.Add(ship);
        return ship;
    }

    /// <summary>One more of <paramref name="componentId"/> on the ship: its amount goes up, or it
    /// is added with amount 1.</summary>
    public static void AddComponent(ShipDesignDraft ship, string componentId)
    {
        var existing = ship.Components.FirstOrDefault(c => c.Id == componentId);
        if (existing != null)
            existing.Amount++;
        else
            ship.Components.Add(new DesignAmountDraft { Id = componentId, Amount = 1 });
    }

    /// <summary>The draft's entry for a base colony or faction, or null when the scenario keeps
    /// the base lists for it.</summary>
    public static StartingOwnerDraft? FindOwner(ScenarioDesignsDraft designs, StartingOwnerKind kind, string id)
        => designs.Owners.FirstOrDefault(o => o.Kind == kind && o.Id == id);

    /// <summary>The draft's entry for the owner, made from a copy of the base lists when there is
    /// none (the catalog's own entry is never changed).</summary>
    public static StartingOwnerDraft CustomiseOwner(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog, StartingOwnerKind kind, string id)
    {
        var owner = FindOwner(designs, kind, id);
        if (owner != null)
            return owner;

        var known = kind == StartingOwnerKind.Colony ? catalog.Colonies : catalog.Factions;
        var source = known[id];
        owner = new StartingOwnerDraft
        {
            Kind = kind,
            Id = id,
            ComponentDesigns = new List<string>(source.ComponentDesigns),
            ShipDesigns = new List<string>(source.ShipDesigns),
        };
        designs.Owners.Add(owner);
        return owner;
    }

    /// <summary>Adds or removes <paramref name="id"/> in <paramref name="list"/>, keeping one copy.</summary>
    public static void SetKnown(List<string> list, string id, bool known)
    {
        if (known && !list.Contains(id))
            list.Add(id);
        else if (!known)
            list.RemoveAll(x => x == id);
    }

    /// <summary>Ticks or unticks a ship design for the owner. Ticking also ticks the component
    /// designs it uses, since the owner must know them; unticking leaves the components.</summary>
    public static void SetShipDesignKnown(StartingOwnerDraft owner, ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog, string shipId, bool known)
    {
        SetKnown(owner.ShipDesigns, shipId, known);
        if (!known)
            return;

        var draftShip = designs.ShipDesigns.FirstOrDefault(s => s.Id == shipId);
        var components = draftShip != null
            ? draftShip.Components.Select(c => c.Id).ToList()
            : catalog.ShipDesignComponents.GetValueOrDefault(shipId) ?? new List<string>();
        foreach (var componentId in components)
            SetKnown(owner.ComponentDesigns, componentId, true);
    }
}
