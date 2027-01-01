using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Turns a <see cref="ScenarioDesignsDraft"/> into the user scenario's design data files:
/// componentDesigns.json, shipDesigns.json, colonies.json and factions.json, each a list of mod
/// instructions. The draft is checked first against the base scenario's own store, and every
/// problem is reported together.
/// </summary>
public static class ScenarioDesignWriter
{
    public const string ComponentDesignsFile = "componentDesigns.json";
    public const string ShipDesignsFile = "shipDesigns.json";
    public const string ColoniesFile = "colonies.json";
    public const string FactionsFile = "factions.json";

    /// <summary>Every file the writer can write, in DataFiles order: designs before the colonies
    /// and factions that name them.</summary>
    public static readonly IReadOnlyList<string> Files = new[] { ComponentDesignsFile, ShipDesignsFile, ColoniesFile, FactionsFile };

    /// <summary>The templates, designs, armor, colonies and factions of a loaded store.</summary>
    public static ScenarioDesignCatalog CatalogFrom(ModDataStore store)
    {
        var catalog = new ScenarioDesignCatalog
        {
            Templates = store.ComponentTemplates.ToDictionary(
                t => t.Key,
                t => (t.Value.Properties ?? new List<ComponentTemplatePropertyBlueprint>()).Select(p => p.Name).ToList()),
            ComponentDesignIds = store.ComponentDesigns.Keys.ToHashSet(),
            ShipDesignIds = store.ShipDesigns.Keys.ToHashSet(),
            ShipDesignComponents = store.ShipDesigns.ToDictionary(
                s => s.Key,
                s => (s.Value.Components ?? new List<ShipDesignBlueprint.ShipComponentBlueprint>()).Select(c => c.Id).ToList()),
            BaseShipDesigns = store.ShipDesigns.ToDictionary(
                s => s.Key,
                s => new ShipDesignDraft
                {
                    Id = s.Key,
                    Name = s.Value.Name ?? "",
                    ArmorId = s.Value.Armor.Id ?? "",
                    ArmorThickness = (int)s.Value.Armor.Thickness,
                    ArmorTopBottomThickness = (int?)s.Value.Armor.TopBottomThickness,
                    Tanker = s.Value.Tanker,
                    Components = (s.Value.Components ?? new List<ShipDesignBlueprint.ShipComponentBlueprint>())
                        .Select(c => new DesignAmountDraft { Id = c.Id, Amount = (int)c.Amount })
                        .ToList(),
                }),
            ArmorIds = store.Armor.Keys.ToHashSet(),
        };

        foreach (var colony in store.Colonies.Values)
        {
            catalog.Colonies[colony.UniqueID] = new StartingOwnerDraft
            {
                Kind = StartingOwnerKind.Colony,
                Id = colony.UniqueID,
                ComponentDesigns = new List<string>(colony.ComponentDesigns ?? new List<string>()),
                ShipDesigns = new List<string>(colony.ShipDesigns ?? new List<string>()),
            };
        }
        foreach (var faction in store.Factions.Values)
        {
            catalog.Factions[faction.UniqueID] = new StartingOwnerDraft
            {
                Kind = StartingOwnerKind.Faction,
                Id = faction.UniqueID,
                ComponentDesigns = new List<string>(faction.ComponentDesigns ?? new List<string>()),
                ShipDesigns = new List<string>(faction.ShipDesigns ?? new List<string>()),
            };
        }

        return catalog;
    }

    /// <summary>The design files for <paramref name="designs"/>, in DataFiles order; a file with
    /// no entries is left out. Throws <see cref="InvalidOperationException"/> listing every problem
    /// when the draft names a template, design, armor, colony or faction the base does not have.</summary>
    /// <param name="baseStore">The base scenario's store: the mods it requires plus the base scenario.</param>
    public static List<(string File, string Json)> Build(ScenarioDesignsDraft designs, ModDataStore baseStore)
    {
        var problems = ScenarioDesignRules.Validate(designs, CatalogFrom(baseStore));
        if (problems.Count > 0)
            throw new InvalidOperationException("The designs cannot be saved. " + string.Join(" ", problems));

        var serializer = JsonSerializer.Create(ScenarioManifest.SerializerSettings);
        var componentDesigns = new JArray();
        var shipDesigns = new JArray();
        var colonies = new JArray();
        var factions = new JArray();

        foreach (var design in designs.ComponentDesigns)
        {
            var properties = new JArray();
            foreach (var property in design.Properties)
                properties.Add(new JObject { ["Key"] = property.Key, ["Value"] = PropertyValue(property.Value) });

            var payload = new JObject
            {
                ["UniqueId"] = design.Id,
                ["Name"] = design.Name,
                ["TemplateId"] = design.TemplateId,
            };
            if (properties.Count > 0)
                payload["Properties"] = properties;
            componentDesigns.Add(Instruction(ModInstruction.DataType.ComponentDesign, payload));
        }

        foreach (var ship in designs.ShipDesigns)
        {
            var components = new JArray();
            foreach (var component in ship.Components)
                components.Add(new JObject { ["Id"] = component.Id, ["Amount"] = component.Amount });

            var payload = new JObject
            {
                ["UniqueID"] = ship.Id,
                ["Name"] = ship.Name,
                ["Armor"] = new JObject { ["Id"] = ship.ArmorId, ["Thickness"] = ship.ArmorThickness },
                ["Components"] = components,
            };
            if (ship.ArmorTopBottomThickness is int topBottom)
                payload["Armor"]!["TopBottomThickness"] = topBottom;
            if (ship.Tanker)
                payload["Tanker"] = true;
            shipDesigns.Add(Instruction(ModInstruction.DataType.ShipDesign, payload));
        }

        foreach (var owner in designs.Owners)
        {
            // A whole copy of the base entry: the loader overwrites every property that is not
            // null, so an entry with only the lists would reset StartingFunds and the flags.
            if (owner.Kind == StartingOwnerKind.Colony)
            {
                var payload = JObject.FromObject(baseStore.Colonies[owner.Id], serializer);
                SetDesignsAndShips(payload, owner);
                colonies.Add(Instruction(ModInstruction.DataType.Colony, payload));
            }
            else
            {
                var payload = JObject.FromObject(baseStore.Factions[owner.Id], serializer);
                SetDesignsAndShips(payload, owner);
                factions.Add(Instruction(ModInstruction.DataType.Faction, payload));
            }
        }

        var files = new List<(string File, string Json)>();
        AddIfAny(files, ComponentDesignsFile, componentDesigns);
        AddIfAny(files, ShipDesignsFile, shipDesigns);
        AddIfAny(files, ColoniesFile, colonies);
        AddIfAny(files, FactionsFile, factions);
        return files;
    }

    /// <summary>Replaces the design lists and adds the starting ships to the fleet with their
    /// fleet name, making that fleet when there is none.</summary>
    private static void SetDesignsAndShips(JObject payload, StartingOwnerDraft owner)
    {
        payload["ComponentDesigns"] = new JArray(owner.ComponentDesigns);
        payload["ShipDesigns"] = new JArray(owner.ShipDesigns);
        if (owner.Ships.Count == 0)
            return;

        if (payload["Fleets"] is not JArray fleets)
        {
            fleets = new JArray();
            payload["Fleets"] = fleets;
        }

        foreach (var ship in owner.Ships)
        {
            var fleet = fleets.OfType<JObject>().FirstOrDefault(f => (string?)f["Name"] == ship.FleetName);
            if (fleet == null)
            {
                fleet = new JObject { ["Name"] = ship.FleetName, ["Ships"] = new JArray() };
                fleets.Add(fleet);
            }
            if (fleet["Ships"] is not JArray ships)
            {
                ships = new JArray();
                fleet["Ships"] = ships;
            }
            ships.Add(new JObject { ["DesignId"] = ship.DesignId, ["Name"] = ship.Name });
        }
    }

    /// <summary>A whole number is written as an integer, the way the shipped designs write
    /// Berths or Mass; the design loader reads integers and decimals differently.</summary>
    private static JToken PropertyValue(double value)
    {
        if (value == Math.Floor(value) && Math.Abs(value) <= int.MaxValue)
            return new JValue((long)value);
        return new JValue(value);
    }

    private static JObject Instruction(ModInstruction.DataType type, JObject payload)
        => new () { ["Type"] = type.ToString(), ["Payload"] = payload };

    private static void AddIfAny(List<(string File, string Json)> files, string file, JArray entries)
    {
        if (entries.Count > 0)
            files.Add((file, entries.ToString(Formatting.Indented)));
    }
}
