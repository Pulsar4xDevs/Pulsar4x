using System;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Where the brain gets a ship design for a role (Q7). Only <see cref="CatalogShipDesignSource"/> exists now; a runtime
    /// designer that lays out its own hulls can be added behind this interface later without touching the planners.
    /// </summary>
    public interface IAiShipDesignSource
    {
        /// <summary>A design the faction holds (or has just been granted) for <paramref name="role"/>, or null.</summary>
        ShipDesign? DesignFor(Game game, Entity faction, AiShipRole role);
    }

    /// <summary>
    /// Catalog designs first (Q7): a held, not obsolete design for the role; else a stock ship design from the scenario catalog
    /// (<see cref="Game.StartingGameData"/>) whose every component design the faction already holds and whose armour it knows,
    /// granted the way <see cref="NpcCatalogDesigns"/> grants component designs. Nothing is researched for it and no part is
    /// designed: a catalog design whose parts the faction lacks is skipped.
    /// </summary>
    public sealed class CatalogShipDesignSource : IAiShipDesignSource
    {
        public ShipDesign? DesignFor(Game game, Entity faction, AiShipRole role)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            var held = info.ShipDesigns.Values
                .Where(d => d != null && !d.IsObsolete && Fits(d, role))
                .OrderBy(d => d.UniqueID, StringComparer.Ordinal)
                .FirstOrDefault();
            if (held != null)
                return held;

            if (game.StartingGameData?.ShipDesigns == null)
                return null;
            foreach (var blueprint in game.StartingGameData.ShipDesigns.Values
                .Where(b => b != null && !string.IsNullOrEmpty(b.UniqueID))
                .OrderBy(b => b.UniqueID, StringComparer.Ordinal))
            {
                if (info.ShipDesigns.ContainsKey(blueprint.UniqueID) || !Grantable(info, blueprint, role))
                    continue;
                return ShipDesignFromJson.Create(faction, info.Data, blueprint);
            }
            return null;
        }

        static bool Grantable(FactionInfoDB info, ShipDesignBlueprint blueprint, AiShipRole role)
        {
            if (blueprint.Components == null || blueprint.Components.Count == 0 || string.IsNullOrEmpty(blueprint.Armor.Id)
                || !info.Data.Armor.ContainsKey(blueprint.Armor.Id))
                return false;
            bool fits = false;
            foreach (var component in blueprint.Components)
            {
                if (!info.InternalComponentDesigns.TryGetValue(component.Id, out var design))
                    return false;
                fits |= PartFits(design, role);
            }
            return fits && (role != AiShipRole.Freighter || !blueprint.Components.Any(c => info.InternalComponentDesigns[c.Id].HasAttribute<GenericBeamWeaponAtb>()));
        }

        /// <summary>The design carries a part for the role (a geo surveyor, a hold, a weapon; a colony ship carries a hold and berths).</summary>
        internal static bool Fits(ShipDesign design, AiShipRole role)
        {
            bool part = design.Components.Any(c => PartFits(c.design, role));
            if (role == AiShipRole.Freighter)
                return part && !design.Components.Any(c => c.design.HasAttribute<GenericBeamWeaponAtb>());
            return part;
        }

        static bool PartFits(ComponentDesign part, AiShipRole role) => role switch
        {
            AiShipRole.Surveyor => part.HasAttribute<GeoSurveyAtb>(),
            AiShipRole.Freighter => part.HasAttribute<CargoStorageAtb>(),
            AiShipRole.ColonyShip => part.HasAttribute<CargoStorageAtb>(),
            AiShipRole.Warship => part.HasAttribute<GenericBeamWeaponAtb>(),
            _ => false,
        };
    }
}
