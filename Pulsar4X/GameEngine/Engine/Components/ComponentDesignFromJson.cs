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

        if(!factionDataStore.ComponentTemplates.ContainsKey(componentDesignBlueprint.TemplateId))
        {
            throw new Exception($"{componentDesignBlueprint.TemplateId} was not found in the faction data store. Please check the TemplateId matches a ComponentTemplate UniqueId");
        }

        var componentTemplateBlueprint = factionDataStore.ComponentTemplates[componentDesignBlueprint.TemplateId];
        var designer = new ComponentDesigner(componentTemplateBlueprint, factionDataStore, faction.GetDataBlob<FactionTechDB>(), componentDesignBlueprint.UniqueID) {
            Name = componentDesignBlueprint.Name
        };

        if(componentDesignBlueprint.Properties != null)
        {
            foreach(var property in componentDesignBlueprint.Properties)
            {
                // A key the template no longer has (and no former name matches) is an error, as before.
                if(!designer.TryGetProperty(property.Key, out var designProperty))
                    throw new KeyNotFoundException($"Component design {componentDesignBlueprint.UniqueID}: template {componentDesignBlueprint.TemplateId} has no property '{property.Key}'.");

                if(property.Value.Type == JTokenType.Integer)
                {
                    designProperty.SetValueFromInput(property.AsInt, clampToTrack: false);
                }
                else if(property.Value.Type == JTokenType.Float)
                {
                    designProperty.SetValueFromInput(property.AsDouble, clampToTrack: false);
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
        }

        componentDesign = designer.CreateDesign(faction);
        factionDataStore.IncrementTechLevel(componentDesign.TechID);

        return componentDesign;
    }
}
