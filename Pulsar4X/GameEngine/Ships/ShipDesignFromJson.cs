using System;
using System.Collections.Generic;
using System.Linq;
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

        var design = new ShipDesign(factionInfoDB, shipDesignBlueprint.Name, shipComponents, (armor, shipDesignBlueprint.Armor.Thickness), shipDesignBlueprint.UniqueID, shipDesignBlueprint.Station,
            shipDesignBlueprint.Armor.TopBottomThickness)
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
        ApplyLayoutPlacements(design, factionInfoDB, shipDesignBlueprint);
        design.Initialise(factionInfoDB);
        return design;
    }

    /// <summary>The blueprint's spine mounts and layout pins, applied as a saved design's are. The next <see cref="ShipDesign.Recalculate"/> lays the design out round them.</summary>
    static void ApplyLayoutPlacements(ShipDesign design, FactionInfoDB info, ShipDesignBlueprint blueprint)
    {
        if (blueprint.SpineMountSlots == null && blueprint.LayoutPins == null)
            return;
        ModLoadException Bad(string field, string? value) => new ModLoadException(new ModLoadError(
            blueprint.ModNamespace, blueprint.JsonFileName, nameof(ShipDesignBlueprint), blueprint.UniqueID, field, value ?? ""));

        var data = ShipDesignLayout.DataFor(info);
        if (blueprint.SpineMountSlots != null)
        {
            var scanners = ShipDesignLayout.SlotInputs(design, data)
                .Where(s => LayoutRules.CanMountOnSpine(s) && !LayoutRules.SpineByDefault(s))
                .Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
            var mounts = new Dictionary<string, SpineMount>(StringComparer.Ordinal);
            foreach (var mount in blueprint.SpineMountSlots)
            {
                if (mount?.SlotId == null || !scanners.Contains(mount.SlotId) || mounts.ContainsKey(mount.SlotId))
                    throw Bad(nameof(ShipDesignBlueprint.SpineMountSlots), mount?.SlotId);
                mounts[mount.SlotId] = mount.Ventral ? SpineMount.Ventral : SpineMount.Dorsal;
            }
            design.SetSpineMountSlots(mounts, data);
        }
        if (blueprint.LayoutPins != null)
        {
            design.GetOrCreateLayout(data);
            design.UnpinAllSlots();
            foreach (var pin in blueprint.LayoutPins)
            {
                if (pin?.SlotId == null || design.Layout!.Find(pin.SlotId) == null || !LayoutRules.IsValidRotation(pin.RotationDeg)
                    || !double.IsFinite(pin.CentreX) || !double.IsFinite(pin.CentreY) || pin.ZM is double z && !double.IsFinite(z)
                    || !double.IsFinite(pin.TiltDeg) || Math.Abs(pin.TiltDeg) > 45 + 1e-9)
                    throw Bad(nameof(ShipDesignBlueprint.LayoutPins), pin?.SlotId);
                if (pin.Held)
                    design.HoldSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
                else
                    design.PinSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
            }
            var abreast = blueprint.LayoutPins.Where(p => p.SideBySide).Select(p => p.SlotId).ToHashSet(StringComparer.Ordinal);
            design.Layout = design.Layout! with { Slots = design.Layout!.Slots.Select(s => s with { SideBySide = abreast.Contains(s.SlotId) }).ToList() };
        }
    }
}
