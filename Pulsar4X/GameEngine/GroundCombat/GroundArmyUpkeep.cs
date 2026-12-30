using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Storage;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Active army upkeep: counting living soldiers, computing daily wages with over-capacity billeting surcharge,
/// drawing food and water from the colony that an army is at, and active-campaign ammo and spares from its home colony. Its fuel, and its food away from colonies, are <see cref="GroundFuel"/>'s.
/// </summary>
public static class GroundArmyUpkeep
{
    public const double CampaignIronKgPerSoldierPerDay = 1.0;
    public const double CampaignPrecisionKgPerSoldierPerDay = 0.05;
    public const string CampaignIronId = "iron";
    public const string CampaignPrecisionId = "precision-assembly";
    public const string CampaignFuelId = "hydrocarbons";

    /// <summary>Living personnel (infantry soldiers and vehicle crew) across the given groups.</summary>
    public static int SoldiersIn(IEnumerable<GroupState> groups, ModDataStore data)
    {
        int total = 0;
        foreach (var g in groups)
        {
            foreach (var m in g.Members)
            {
                if ((m.Condition & GroundCondition.Out) != 0 || m.Count <= 0)
                    continue;
                if (!data.GroundDesigns.TryGetValue(m.DesignId, out var design))
                    continue;
                int peoplePerUnit = design.Species != ""
                    ? 1
                    : design.GearIn(data).Count(c => c.Kind == GroundComponentKind.Crew);
                total += m.Count * peoplePerUnit;
            }
        }
        return total;
    }

    /// <summary>The army's current groups, whether standing, marching, in a field battle (with those of a garrison who are inside meanwhile), or in a colony assault.</summary>
    public static IEnumerable<GroupState> ActiveGroupsOf(Entity armyEntity, ArmyDB army)
    {
        var manager = armyEntity.Manager;
        if (army.BattleId >= 0 && manager.TryGetEntityById(army.BattleId, out var battleEnt)
            && battleEnt.TryGetDataBlob<GroundBattleDB>(out var bdb))
        {
            var ba = bdb.Battle.Armies.FirstOrDefault(a => a.Number == army.NumberInBattle);
            if (ba != null)
                return ba.Groups.Where(g => !g.Surrendered).Concat(army.HeldInside);
        }
        if (army.AssaultId >= 0 && manager.TryGetEntityById(army.AssaultId, out var assaultEnt)
            && assaultEnt.TryGetDataBlob<InteriorFightDB>(out var fight) && fight.Fight != null)
        {
            var party = fight.Parties.FirstOrDefault(p => p.ArmyId == armyEntity.Id);
            if (party != null)
            {
                var inAssault = fight.Fight.Groups.Where(g => g.State.Id / 1000 == party.Number).Select(g => g.State).ToList();
                if (inAssault.Count > 0)
                    return inAssault;
            }
        }
        return army.Groups;
    }

    /// <summary>Whether an army is currently on active campaign (marching, fighting, assaulting, or deployed away from its home colony).</summary>
    public static bool IsOnCampaign(Entity armyEntity, ArmyDB army, Entity homeColony, DateTime now)
    {
        if (army.Marching || army.BattleId >= 0 || army.AssaultId >= 0)
            return true;
        if (!homeColony.IsValid || !homeColony.TryGetDataBlob<ColonyInfoDB>(out var ci)
            || ci.SiteLatitudeDeg is not { } lat || ci.SiteLongitudeDeg is not { } lon)
            return true;
        if (!armyEntity.TryGetDataBlob<PositionDB>(out var pos) || pos.Parent == null || pos.Parent != ci.PlanetEntity)
            return true;
        if (armyEntity.Manager.Game.GroundCombat.Rules.Battle is not { } rules)
            return false;
        double radiusM = pos.Parent.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 1;
        var at = army.PlaceAt(now, rules, radiusM);
        var homeSite = new RoutePoint(lat, lon);
        double distKm = LandRoutes.DistanceKm(at, homeSite, radiusM);
        return distKm > rules.ContactKm;
    }

    /// <summary>
    /// Daily army wages for <paramref name="factionId"/> at <paramref name="baseWage"/> cr/soldier/day,
    /// applying a +25% billeting surcharge to soldiers above their home colony's Ground Training Base housing capacity.
    /// </summary>
    public static decimal ArmyWagesPerDay(Game game, int factionId, decimal baseWage, out long activeSoldiers, out long overCapacitySoldiers)
    {
        activeSoldiers = 0;
        overCapacitySoldiers = 0;
        if (game == null)
            return 0m;
        var data = game.StartingGameData;
        var byHome = new Dictionary<int, long>();
        long unhoused = 0;
        long berthed = 0;

        foreach (var system in game.Systems)
        {
            foreach (var armyEnt in system.GetAllEntitiesWithDataBlob<ArmyDB>())
            {
                if (!armyEnt.IsValid || armyEnt.FactionOwnerID != factionId)
                    continue;
                if (!armyEnt.TryGetDataBlob<ArmyDB>(out var army))
                    continue;
                int soldiers = SoldiersIn(ActiveGroupsOf(armyEnt, army), data);
                if (soldiers <= 0)
                    continue;
                activeSoldiers += soldiers;
                if (army.HomeColonyId >= 0 && system.TryGetEntityById(army.HomeColonyId, out var home)
                    && home.IsValid && home.FactionOwnerID == factionId)
                {
                    byHome[home.Id] = byHome.GetValueOrDefault(home.Id) + soldiers;
                }
                else
                {
                    unhoused += soldiers;
                }
            }

            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipTroopsDB>())
            {
                if (!ship.IsValid || ship.FactionOwnerID != factionId || !ship.TryGetDataBlob<ShipTroopsDB>(out var troops))
                    continue;
                int soldiers = SoldiersIn(troops.Groups, data);
                activeSoldiers += soldiers;
                berthed += soldiers;
            }

            foreach (var flightEnt in system.GetAllEntitiesWithDataBlob<PlanetfallDB>())
            {
                if (!flightEnt.IsValid || flightEnt.FactionOwnerID != factionId || !flightEnt.TryGetDataBlob<PlanetfallDB>(out var flight))
                    continue;
                int soldiers = SoldiersIn(flight.Groups, data);
                activeSoldiers += soldiers;
                berthed += soldiers;
            }
        }

        if (activeSoldiers <= 0 || baseWage <= 0)
            return 0m;

        decimal total = berthed * baseWage;
        decimal surchargeRate = baseWage * (1m + GameSettings.ArmyBilletingSurcharge);

        // Compute housed vs over-capacity per home colony.
        foreach (var (homeId, count) in byHome)
        {
            Entity? home = null;
            foreach (var system in game.Systems)
            {
                if (system.TryGetEntityById(homeId, out var found))
                {
                    home = found;
                    break;
                }
            }
            int cap = GroundTraining.HousingCapacity(home);
            long housed = Math.Min(count, cap);
            long excess = Math.Max(0, count - cap);
            overCapacitySoldiers += excess;
            total += housed * baseWage + excess * surchargeRate;
        }

        overCapacitySoldiers += unhoused;
        total += unhoused * surchargeRate;
        return total;
    }

    /// <summary>
    /// Daily supply draw on <paramref name="colony"/>: food and water for the armies that are at it, and for those from it that are in a fight with the road to it open;
    /// and ammo and spares for those from it that are on active campaign.
    /// Handles empty stock or missing goods gracefully.
    /// </summary>
    public static void ConsumeSupplies(Entity colony, int days, DateTime now)
    {
        if (days <= 0 || !colony.IsValid || colony.Manager == null)
            return;
        var data = colony.Manager.Game.StartingGameData;
        int factionId = colony.FactionOwnerID;

        foreach (var armyEnt in colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>())
        {
            if (!armyEnt.IsValid || armyEnt.FactionOwnerID != factionId)
                continue;
            if (!armyEnt.TryGetDataBlob<ArmyDB>(out var army))
                continue;
            bool isHome = army.HomeColonyId == colony.Id, eats = EatsFrom(armyEnt, army, colony, now);
            if (!isHome && !eats)
                continue;

            var groups = ActiveGroupsOf(armyEnt, army).ToList();
            int soldiers = SoldiersIn(groups, data);
            if (soldiers <= 0)
                continue;

            // Food as for the people of the colony, and the water ration of armies.
            double gotWater = 0;
            if (eats)
            {
                ColonyNeeds.Draw(colony, ColonyNeeds.FoodId, soldiers * ColonyNeeds.FoodPerPersonPerDay * days);
                gotWater = ColonyNeeds.Draw(colony, ColonyNeeds.WaterId, soldiers * GroundRations.WaterPerPersonPerDay * days);
            }
            if (!isHome)
                continue;

            bool onCampaign = IsOnCampaign(armyEnt, army, colony, now);
            if (!onCampaign && gotWater > 0)
                WaterSector.AddWaste(colony, gotWater * WaterSector.DrinkingWasteShare);

            // Active campaign: small daily ammo/spares when available.
            if (onCampaign)
            {
                DrawByGoodId(colony, CampaignIronId, soldiers * CampaignIronKgPerSoldierPerDay * days);
                DrawByGoodId(colony, CampaignPrecisionId, soldiers * CampaignPrecisionKgPerSoldierPerDay * days);
            }
        }
    }

    /// <summary>Whether an army lives on the stock of a colony: it is at it or next to it, or, in a fight, comes from it and its supply road is open.</summary>
    static bool EatsFrom(Entity armyEntity, ArmyDB army, Entity colony, DateTime now)
    {
        if (army.AssaultId >= 0)
            return army.HomeColonyId == colony.Id;
        if (army.BattleId >= 0)
            return army.HomeColonyId == colony.Id && armyEntity.Manager.TryGetEntityById(army.BattleId, out var battle) && battle.TryGetDataBlob<GroundBattleDB>(out var fought)
                && fought.Battle.Armies.FirstOrDefault(a => a.Number == army.NumberInBattle) is { RouteOpen: true };
        return GroundFuel.ColonyAt(armyEntity, now) == colony;
    }

    internal static double DrawByGoodId(Entity colony, string goodId, double needKg)
    {
        if (needKg <= 0 || !colony.IsValid || !colony.TryGetDataBlob<CargoStorageDB>(out var store))
            return 0;
        var game = colony.Manager?.Game;
        if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return 0;
        var item = info.Data.CargoGoods.GetAny(goodId);
        if (item == null || item.MassPerUnit <= 0)
            return 0;
        long haveUnits = store.GetUnitsStored(item, false);
        if (haveUnits <= 0)
            return 0;
        long wantUnits = (long)Math.Ceiling(needKg / item.MassPerUnit);
        long takeUnits = Math.Min(haveUnits, wantUnits);
        if (takeUnits <= 0)
            return 0;
        store.RemoveCargoByUnit(item, takeUnits);
        return takeUnits * (double)item.MassPerUnit;
    }
}
