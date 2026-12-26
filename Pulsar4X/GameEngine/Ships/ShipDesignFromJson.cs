using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships;

public static class ShipDesignFromJson
{
    public static ShipDesign Create(Entity faction, FactionDataStore factionDataStore, ShipDesignBlueprint shipDesignBlueprint)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var shipComponents = new List<(ComponentDesign, int)>();

        foreach(var component in shipDesignBlueprint.Components)
        {
            if (!factionInfoDB.InternalComponentDesigns.TryGetValue(component.Id, out var componentDesign))
            {
                throw new ModLoadException(new ModLoadError(
                    shipDesignBlueprint.ModNamespace,
                    shipDesignBlueprint.JsonFileName,
                    nameof(ShipDesignBlueprint),
                    shipDesignBlueprint.UniqueID,
                    "Components",
                    component.Id));
            }

            shipComponents.Add((componentDesign, (int)component.Amount));
        }

        if (!factionDataStore.Armor.TryGetValue(shipDesignBlueprint.Armor.Id, out var armor))
        {
            throw new ModLoadException(new ModLoadError(
                shipDesignBlueprint.ModNamespace,
                shipDesignBlueprint.JsonFileName,
                nameof(ShipDesignBlueprint),
                shipDesignBlueprint.UniqueID,
                "Armor.Id",
                shipDesignBlueprint.Armor.Id));
        }

        var design = new ShipDesign(factionInfoDB, shipDesignBlueprint.Name, shipComponents, (armor, shipDesignBlueprint.Armor.Thickness), shipDesignBlueprint.UniqueID, shipDesignBlueprint.Station)
        {
            DamageProfileDB = new EntityDamageProfileDB(shipComponents, (armor, shipDesignBlueprint.Armor.Thickness)),
            Tanker = shipDesignBlueprint.Tanker,
        };
        if (shipDesignBlueprint.Layout != null)
        {
            var overrides = LayoutStyleRules.FromRules(shipDesignBlueprint.Layout, ResolvedLayoutStyle.Defaults.Id, null, LayoutStyleScope.Design, out string? error);
            if (overrides == null)
            {
                throw new ModLoadException(new ModLoadError(
                    shipDesignBlueprint.ModNamespace,
                    shipDesignBlueprint.JsonFileName,
                    nameof(ShipDesignBlueprint),
                    shipDesignBlueprint.UniqueID,
                    "Layout",
                    error ?? "layout rules"));
            }
            design.LayoutStyleOverrides = overrides.IsEmpty ? null : overrides;
        }
        // A blueprint lists its parts in no order that matters: the style gives the stock design's list its order.
        ShipDesignLayout.OrderRowsByStyle(design, ShipDesignLayout.DataFor(factionInfoDB));
        design.Layout = null;
        design.Initialise(factionInfoDB);
        return design;
    }
}
