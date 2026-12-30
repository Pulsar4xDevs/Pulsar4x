using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.GroundCombat;

/// <summary>A colony that is taken by force changes hands: the place, its people, its installations and stocks. Its old owner's orders and officials do not.</summary>
public static class ColonyCapture
{
    /// <summary>Gives a colony to another faction, and puts it under occupation unless that is whom it was taken from before.</summary>
    internal static void Take(Entity colony, int toId, DateTime at)
    {
        var game = colony.Manager.Game;
        int fromId = colony.FactionOwnerID;
        int formerId = colony.TryGetDataBlob<ColonyOccupationDB>(out var before) ? before.FormerOwnerId : fromId;
        Entity from = game.Factions[fromId], to = game.Factions[toId];
        FactionInfoDB fromInfo = from.Need<FactionInfoDB>(), toInfo = to.Need<FactionInfoDB>();

        HandOverGoods(colony, from, to);
        LeavePosts(colony, fromInfo);
        fromInfo.Colonies.Remove(colony);
        if (!toInfo.Colonies.Contains(colony))
            toInfo.Colonies.Add(colony);
        if (!toInfo.KnownSystems.Contains(colony.Manager.ManagerID))
            toInfo.KnownSystems.Add(colony.Manager.ManagerID);
        FactionSpawner.Rehome(colony, from, to);
        foreach (var lab in Labs(colony, fromId))
        {
            // What was being studied, and who studied it, was the old owner's.
            var research = lab.Need<ResearcherDB>();
            while (research.TechQueue.TryDequeue(out _)) { }
            research.ScientistId = -1;
            ResearchProcessor.RefreshPointModifiers(research, null, null);
            FactionSpawner.Rehome(lab, from, to);
            ResearchProcessor.PublishQueueChanged(lab);
        }

        var info = colony.Need<ColonyInfoDB>();
        foreach (int id in info.Population.Keys)
            if (colony.Manager.TryGetGlobalEntityById(id, out var species) && !toInfo.Species.Contains(species))
                toInfo.Species.Add(species);
        SpeciesCargo.Register(toInfo.Data, toInfo.Species);

        ClearOrders(colony);
        GroundTraining.SendHome(colony);
        // Aircraft that cannot leave any more are wrecked by their crews.
        if (colony.TryGetDataBlob<AirfieldDB>(out var airfield))
            airfield.Groups.RemoveAll(g => g.FactionId != toId);
        // The new owner's people are at home there now.
        if (colony.TryGetDataBlob<ColonyWorkforceDB>(out var workforce))
            workforce.Commuters.Remove(toId);

        if (info.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals))
        {
            minerals.GrantFactionAccess(toInfo.FactionMask);
            GeoSurveyLevels.HandOverReadings(minerals, fromInfo.FactionMask, toInfo.FactionMask);
        }
        MiningHelper.RefreshBodyMiningRates(info.PlanetEntity);
        Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(colony);

        ColonyOccupations.Begin(colony, formerId, at);
        ArmyHomes.AfterLossOf(colony, fromId, at);
    }

    /// <summary>What a colony or ship holds is its new owner's, the old one's part in shipments there too.</summary>
    internal static void HandOverGoods(Entity place, Entity from, Entity to)
    {
        // What its mines dig and its stores hold must be goods that the new owner can name. How to make them it does not learn: that is in IndustryDesigns.
        var goods = from.Need<FactionInfoDB>().Data.CargoGoods;
        var toData = to.Need<FactionInfoDB>().Data;
        foreach (var good in goods.GetAll().Values.Where(g => goods.IsMineral(g.ID) || goods.IsMaterial(g.ID)).ToList())
            if (toData.LockedCargoGoods.Contains(good.UniqueID))
                toData.Unlock(good.UniqueID);
        foreach (var shipment in ShipmentBook.At(place))
        {
            if (shipment.BuyerFactionId == from.Id)
                shipment.BuyerFactionId = to.Id;
            if (shipment.SellerFactionId == from.Id)
                shipment.SellerFactionId = to.Id;
        }
    }

    static List<Entity> Labs(Entity colony, int factionId) => colony.Manager.GetAllEntitiesWithDataBlob<ResearcherDB>()
        .Where(l => l.IsValid && l.FactionOwnerID == factionId && l.Need<ResearcherDB>().LocationId == colony.Id).ToList();

    /// <summary>The old owner's officials and scientists leave their posts there. They stay in its service.</summary>
    static void LeavePosts(Entity colony, FactionInfoDB from)
    {
        var places = Labs(colony, colony.FactionOwnerID).Select(l => l.Id).Append(colony.Id).ToHashSet();
        foreach (var person in from.Commanders.ToList())
            if (person.TryGetDataBlob<CommanderDB>(out var commander) && places.Contains(commander.AssignedTo))
                commander.AssignedTo = -1;
        if (colony.TryGetDataBlob<AdminSpaceDB>(out var chairs))
            foreach (var chair in chairs.CommanderSeats)
                (chair.CommanderID, chair.Commander) = (-1, null);
        if (colony.TryGetDataBlob<IndustrySeatDB>(out var industry))
            industry.HeadId = IndustrySeatDB.Empty;
        if (colony.TryGetDataBlob<MarketSeatDB>(out var market))
            market.HeadId = MarketSeatDB.Empty;
    }

    /// <summary>Production and construction are of the old owner's designs, and its standing orders and market rules are its own.</summary>
    static void ClearOrders(Entity colony)
    {
        if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            foreach (var line in industry.ProductionLines.Values)
                line.Jobs.Clear();
        if (colony.TryGetDataBlob<LocalConstructionDB>(out var construction))
        {
            construction.BuildQueue.Clear();
            construction.MaterialHolds.Clear();
        }
        if (colony.TryGetDataBlob<GoalsDB>(out var goals))
        {
            if (colony.TryGetDataBlob<ActionQueueDB>(out var queue))
                foreach (var goal in new[] { goals.ActiveGoal, goals.GivenGoal }.OfType<Goal>().Distinct())
                    queue.ClearFor(goal);
        }
        if (colony.HasDataBlob<ColonyMarketPolicyDB>())
            colony.SetDataBlob(new ColonyMarketPolicyDB());
        if (colony.HasDataBlob<ColonyStockRulesDB>())
            colony.SetDataBlob(new ColonyStockRulesDB());
    }
}

/// <summary>
/// The time after a colony was taken (<see cref="ColonyOccupationDB"/>). Every day a garrison of the owner's armies there wins control over
/// it, and one that is too small loses some. With full control the colony is settled; without any its people go back to its former owner.
/// </summary>
public static class ColonyOccupations
{
    static GroundOccupationRulesBlueprint? RulesOf(Entity colony) => colony.Manager.Game.GroundCombat.Rules.Occupation;

    internal static void Begin(Entity colony, int formerId, DateTime at)
    {
        if (colony.HasDataBlob<ColonyOccupationDB>())
            colony.RemoveDataBlob<ColonyOccupationDB>();
        if (RulesOf(colony) is not { } rules || formerId == colony.FactionOwnerID)
            return;
        var db = new ColonyOccupationDB { FormerOwnerId = formerId, Since = at, Control = rules.StartControl };
        colony.SetDataBlob(db);
        Schedule(colony, db, at);
    }

    static void Schedule(Entity colony, ColonyOccupationDB db, DateTime at)
    {
        db.NextEvent = at.AddDays(1);
        colony.Manager.ManagerSubpulses.AddEntityInterupt(db.NextEvent, nameof(ColonyOccupationProcessor), colony);
    }

    /// <summary>The fit people of the owner's armies that stand at the colony, or fight a battle at it.</summary>
    public static int Garrison(Entity colony, DateTime at)
    {
        if (GroundArmies.SiteOf(colony) is not { } site || colony.Manager.Game.GroundCombat.Rules.Battle is not { } battle)
            return 0;
        var body = colony.Need<ColonyInfoDB>().PlanetEntity;
        double radius = GroundArmies.RadiusM(body);
        // A battle is fought between the two armies, so its place can be further off than one that stands at the colony may be.
        var fighting = body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid && GroundArmies.BodyOf(e) == body).Select(e => (Entity: e, Army: e.Need<ArmyDB>())).Where(a => a.Army.BattleId >= 0 && !a.Army.Aboard);
        return GroundArmies.FreeArmies(body).Where(a => !a.Army.Marching).Concat(fighting)
            .Where(a => a.Entity.FactionOwnerID == colony.FactionOwnerID && LandRoutes.DistanceKm(a.Army.PlaceAt(at, battle, radius), site, radius) <= (a.Army.BattleId >= 0 ? battle.Types.NearColonyKm : battle.ContactKm))
            .Sum(a => GroundArmyUpkeep.ActiveGroupsOf(a.Entity, a.Army).Sum(g => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out)));
    }

    /// <summary>How many a full garrison has.</summary>
    public static int Needed(Entity colony)
        => RulesOf(colony) is { } rules ? (int)Math.Clamp(Math.Ceiling(Workforce.PopulationOf(colony) / 1000.0 * rules.GarrisonPerThousand), rules.LeastGarrison, rules.MostGarrison) : 0;

    /// <summary>What control changes by in a day with the garrison there is now.</summary>
    public static double ChangePerDay(Entity colony, DateTime at)
    {
        if (RulesOf(colony) is not { } rules)
            return 0;
        double share = Math.Min(1, (double)Garrison(colony, at) / Math.Max(1, Needed(colony)));
        return share * rules.GainPerDay - (1 - share) * rules.LossPerDay;
    }

    /// <summary>What a colony's industry, mines and labs do under occupation, as a share of the usual; 1 for any other colony.</summary>
    internal static double OutputShare(Entity colony)
        => colony.TryGetDataBlob<ColonyOccupationDB>(out var db) && RulesOf(colony) is { } rules ? rules.OutputWithoutControl + (1 - rules.OutputWithoutControl) * db.Control / 100 : 1;

    /// <summary>A day of occupation.</summary>
    internal static void Goes(Entity colony, DateTime at)
    {
        if (!colony.IsValid || !colony.TryGetDataBlob<ColonyOccupationDB>(out var db) || db.NextEvent != at)
            return;
        var game = colony.Manager.Game;
        // While it is fought over, nobody's hold on it grows or shrinks.
        if (!(colony.TryGetDataBlob<InteriorFightDB>(out var fight) && !fight.Over))
            db.Control = Math.Clamp(db.Control + ChangePerDay(colony, at), 0, 100);
        string name = colony.Need<NameDB>().DefaultName;
        int ownerId = colony.FactionOwnerID;
        if (db.Control >= 100)
        {
            colony.RemoveDataBlob<ColonyOccupationDB>();
            ColonyAssaults.Tell(colony, at, $"The people of {name} have settled down under their new government.", ownerId, db.FormerOwnerId);
        }
        // A former owner that is no more has nobody to come back.
        else if (db.Control <= 0 && game.Factions.ContainsKey(db.FormerOwnerId))
        {
            ColonyCapture.Take(colony, db.FormerOwnerId, at);
            ColonyAssaults.Tell(colony, at, $"{name} has risen against its occupiers and is back with {game.Factions[db.FormerOwnerId].Need<NameDB>().DefaultName}.", ownerId, db.FormerOwnerId);
            foreach (var (army, _) in GroundArmies.FreeArmies(colony.Need<ColonyInfoDB>().PlanetEntity).ToList())
                GroundArmies.Plan(army, at);
        }
        else
            Schedule(colony, db, at);
    }
}

/// <summary>Runs a day of an occupation (<see cref="ColonyOccupationDB.NextEvent"/>).</summary>
public class ColonyOccupationProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => ColonyOccupations.Goes(entity, atDateTime);
}
