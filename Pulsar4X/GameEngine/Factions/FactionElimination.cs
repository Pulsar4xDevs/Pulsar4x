using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Fleets;
using Pulsar4X.GroundCombat;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Factions;

/// <summary>
/// Removes NPC factions that have lost all of their colonies. While any former colony is still under
/// occupation (<see cref="ColonyOccupationDB"/>), the faction stays dormant so an uprising can bring it
/// back; once every occupation settles (or if none exist), the faction and its remaining assets are removed.
/// </summary>
public static class FactionElimination
{
    /// <summary>True when a faction is exempt from colonyless elimination (human players, GM, neutral, pirates, creatures/Thrumbrood).</summary>
    public static bool IsExempt(Game game, Entity faction, FactionInfoDB info)
    {
        if (faction.Id == game.GameMasterFaction.Id || faction.Id == Game.NeutralFactionId)
            return true;
        if (game.IsHumanFaction(faction.Id))
            return true;
        // Player factions do not auto-hire either.
        if (!info.AutoHires)
            return true;
        if (faction.HasDataBlob<ThrumbroodFactionDB>())
            return true;
        if (faction.TryGetDataBlob<FactionAiDB>(out var ai) && (ai.Kind == FactionAiProfileKind.Pirate || ai.Kind == FactionAiProfileKind.Creature))
            return true;
        return false;
    }

    /// <summary>Checks every faction in deterministic id order, updating dormancy and eliminating fallen NPC factions.</summary>
    public static void Sweep(Game game, DateTime now)
    {
        if (game == null)
            return;
        var occupiedFormerOwners = CollectOccupiedFormerOwners(game);
        foreach (int id in game.Factions.Keys.OrderBy(k => k).ToList())
        {
            if (!game.Factions.TryGetValue(id, out var faction) || !faction.IsValid || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                continue;
            EvaluateInternal(game, faction, info, occupiedFormerOwners.Contains(id), now);
        }
    }

    /// <summary>Evaluates a single faction by id (e.g. right after a colony is captured or an occupation settles).</summary>
    public static void EvaluateById(Game game, int factionId, DateTime now)
    {
        if (game == null || !game.Factions.TryGetValue(factionId, out var faction) || !faction.IsValid
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        EvaluateInternal(game, faction, info, HasOccupiedFormerColony(game, factionId), now);
    }

    static HashSet<int> CollectOccupiedFormerOwners(Game game)
    {
        var ids = new HashSet<int>();
        foreach (var system in game.Systems)
        {
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyOccupationDB>())
            {
                if (colony.IsValid && colony.TryGetDataBlob<ColonyOccupationDB>(out var occ))
                    ids.Add(occ.FormerOwnerId);
            }
        }
        return ids;
    }

    static bool HasOccupiedFormerColony(Game game, int factionId)
    {
        foreach (var system in game.Systems)
        {
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyOccupationDB>())
            {
                if (colony.IsValid && colony.TryGetDataBlob<ColonyOccupationDB>(out var occ) && occ.FormerOwnerId == factionId)
                    return true;
            }
        }
        return false;
    }

    static void EvaluateInternal(Game game, Entity faction, FactionInfoDB info, bool hasOccupiedFormer, DateTime now)
    {
        info.Colonies.RemoveAll(c => c == null || !c.IsValid || c.FactionOwnerID != faction.Id);

        if (info.Colonies.Count > 0)
        {
            info.HasHeldColony = true;
            if (info.IsDormant)
                info.IsDormant = false;
            return;
        }

        if (IsExempt(game, faction, info))
            return;

        // An existing occupation proves this faction held a colony (even in older saves before HasHeldColony existed).
        if (hasOccupiedFormer)
        {
            info.HasHeldColony = true;
            info.IsDormant = true;
            return;
        }

        if (!info.HasHeldColony)
            return;

        Eliminate(game, faction, info, now);
    }

    static void Eliminate(Game game, Entity faction, FactionInfoDB info, DateTime now)
    {
        int factionId = faction.Id;
        string name = faction.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB.DefaultName : $"Faction {factionId}";

        // Determine who knew this faction so they receive the fallen event.
        var recipients = new List<int>();
        foreach (var (otherId, other) in game.Factions)
        {
            if (otherId == factionId)
                continue;
            if (otherId == game.GameMasterFaction.Id)
            {
                recipients.Add(otherId);
                continue;
            }
            if (!other.TryGetDataBlob<FactionInfoDB>(out var otherInfo))
                continue;
            bool knew = (otherInfo.Stances != null && otherInfo.Stances.ContainsKey(factionId))
                || (otherInfo.Grants != null && otherInfo.Grants.ContainsKey(factionId))
                || (info.Stances != null && info.Stances.ContainsKey(otherId))
                || (info.Grants != null && info.Grants.ContainsKey(otherId));
            if (knew)
                recipients.Add(otherId);
        }

        game.Events.Publish(Event.Create(
            EventType.FactionFallen,
            now,
            $"{name} has fallen.",
            factionId,
            null,
            null,
            recipients));

        // Remove leftover ships, fleets, armies, labs and commanders owned by this faction.
        // Shared species are deliberately kept so other factions' colonies using them keep working.
        foreach (var system in game.Systems)
        {
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
                ship.Destroy();
            // A lab is its own entity beside the colony; left behind, the research processor looks up a faction that is gone.
            foreach (var lab in system.GetAllEntitiesWithDataBlob<ResearcherDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
                lab.Destroy();
            foreach (var fleet in system.GetAllEntitiesWithDataBlob<FleetDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
                fleet.Destroy();
            foreach (var army in system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
                army.Destroy();
            foreach (var cmd in system.GetAllEntitiesWithDataBlob<CommanderDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
                cmd.Destroy();

            // Cancel/clean shipments referencing the fallen faction.
            foreach (var holder in system.GetAllEntitiesWithDataBlob<CargoStorageDB>())
            {
                if (!holder.IsValid || !holder.TryGetDataBlob<CargoStorageDB>(out var storage))
                    continue;
                foreach (var shipment in ShipmentBook.At(holder).ToList())
                {
                    if (shipment.BuyerFactionId != factionId && shipment.SellerFactionId != factionId)
                        continue;
                    if (storage.TypeStores.TryGetValue(shipment.CargoTypeID, out var store))
                    {
                        store.FreeVolume += shipment.VolumePerUnit;
                        storage.TotalStoredMass -= shipment.MassPerUnit;
                        store.CurrentStoreInUnits.Remove(shipment.ID);
                        store.Cargoables.Remove(shipment.ID);
                    }
                }
            }

            // Remove commuter entries pointing at the fallen faction.
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyWorkforceDB>())
            {
                if (colony.IsValid && colony.TryGetDataBlob<ColonyWorkforceDB>(out var wf))
                    wf.Commuters.Remove(factionId);
            }
        }

        // Destroy any commanders stored only on global manager or faction list.
        foreach (var cmd in game.GlobalManager.GetAllEntitiesWithDataBlob<CommanderDB>().Where(e => e.IsValid && e.FactionOwnerID == factionId).ToList())
            cmd.Destroy();

        info.EventLog?.Unsubscribe();
        game.Factions.Remove(factionId);
        game.NpcCompanies?.Spawned?.RemoveAll(r => r.FactionId == factionId);

        foreach (var other in game.Factions.Values)
        {
            if (!other.TryGetDataBlob<FactionInfoDB>(out var otherInfo))
                continue;
            otherInfo.Stances?.Remove(factionId);
            otherInfo.Grants?.Remove(factionId);
            otherInfo.AccruedCommuterWages?.Remove(factionId);
        }
    }
}
