using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Factions;

namespace Pulsar4X.Engine.Factories;

public static class ComponentDesignFromJson
{
    public static ComponentDesign Create(Entity faction, FactionDataStore factionDataStore, ComponentDesignBlueprint componentDesignBlueprint)
    {
        var designer = Designer(faction, factionDataStore, componentDesignBlueprint);
        if (SolarPanelInputs.Problem(designer) is { } problem)
            throw new InvalidOperationException($"Component design {componentDesignBlueprint.UniqueID}: {problem}");
        ComponentDesign componentDesign = designer.CreateDesign(faction);
        factionDataStore.IncrementTechLevel(componentDesign.TechID);

        return componentDesign;
    }

    /// <summary>A designer with the blueprint's inputs set, as <see cref="Create"/> builds the design from; nothing is registered.</summary>
    public static ComponentDesigner Designer(Entity faction, FactionDataStore factionDataStore, ComponentDesignBlueprint componentDesignBlueprint)
    {
        string templateId = componentDesignBlueprint.TemplateId;
        var properties = new List<ComponentDesignBlueprint.Property>();
        if(!factionDataStore.ComponentTemplates.TryGetValue(templateId, out var componentTemplateBlueprint) || componentTemplateBlueprint == null)
            throw new Exception($"{templateId} was not found in the faction data store. Please check the TemplateId matches a ComponentTemplate UniqueId");
        if(componentDesignBlueprint.Properties != null)
            properties.AddRange(componentDesignBlueprint.Properties);

        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(componentTemplateBlueprint, factionDataStore, factionTechDB, componentDesignBlueprint.UniqueID) {
            Name = componentDesignBlueprint.Name
        };

        foreach(var property in properties)
        {
            if(componentTemplateBlueprint.RetiredPropertyNames != null && componentTemplateBlueprint.RetiredPropertyNames.Contains(property.Key))
                continue;
            // A key the template no longer has (and no former name matches) is an error, as before.
            if(!designer.TryGetProperty(property.Key, out var designProperty))
                throw new KeyNotFoundException($"Component design {componentDesignBlueprint.UniqueID}: template {templateId} has no property '{property.Key}'.");

            if(property.Value.Type == JTokenType.Integer)
            {
                designProperty.SetValueFromInput(property.AsInt, clampToTrack: false);
            }
            else if(property.Value.Type == JTokenType.Float)
            {
                designProperty.SetValueFromInput(property.AsDouble, clampToTrack: false);
            }
            else if(property.AsString != null && designProperty.GuidDictionary != null && designProperty.GuidDictionary.ContainsKey(property.AsString))
            {
                // A dropdown label (e.g. "Aluminium") picks that option.
                designProperty.SetValueFromDictionaryExpression(property.AsString);
            }
            else if(property.AsString != null)
            {
                designProperty.SetValueFromString(property.AsString);
            }
            else
            {
                designProperty.SetValueFromString(property.Value.ToString());
            }
        }

        return designer;
    }
}
