using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Factions;

namespace Pulsar4X.Engine.Factories;

public static class ComponentDesignFromJson
{
    public static ComponentDesign Create(Entity faction, FactionDataStore factionDataStore, ComponentDesignBlueprint componentDesignBlueprint)
    {
        ComponentDesign componentDesign;

        // A template id that was merged into another (e.g. the two old fuel tanks) gets that template, with the
        // old template's defaults applied first so the design comes out as it did.
        string templateId = componentDesignBlueprint.TemplateId;
        var properties = new List<ComponentDesignBlueprint.Property>();
        if(!factionDataStore.ComponentTemplates.TryGetValue(templateId, out var componentTemplateBlueprint) || componentTemplateBlueprint == null)
        {
            componentTemplateBlueprint = ComponentTemplateBlueprint.FindByFormerId(factionDataStore.ComponentTemplates.Values, templateId);
            if(componentTemplateBlueprint == null)
                throw new Exception($"{templateId} was not found in the faction data store. Please check the TemplateId matches a ComponentTemplate UniqueId");
            properties.AddRange(componentTemplateBlueprint.FormerIds![templateId]);
        }
        if(componentDesignBlueprint.Properties != null)
            properties.AddRange(componentDesignBlueprint.Properties);

        var designer = new ComponentDesigner(componentTemplateBlueprint, factionDataStore, faction.GetDataBlob<FactionTechDB>(), componentDesignBlueprint.UniqueID) {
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

        componentDesign = designer.CreateDesign(faction);
        factionDataStore.IncrementTechLevel(componentDesign.TechID);

        return componentDesign;
    }
}
