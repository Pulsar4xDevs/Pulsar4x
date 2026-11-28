using System;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.People;

namespace Pulsar4X.GeoSurveys;

public class GeoSurveyProcessor : IInstanceProcessor
{
    public Entity Fleet { get; internal set; }
    public Entity Target { get; internal set; }

    public GeoSurveyProcessor() {}

    public GeoSurveyProcessor(Entity fleet, Entity target)
    {
        Fleet = fleet;
        Target = target;
    }

    internal override void ProcessEntity(Entity entity, DateTime atDateTime)
    {
        // TODO: need to only get the survey points from ships that are at the survey location
        uint totalSurveyPoints = GetSurveyPoints(Fleet);

        if(Target.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB))
        {
            int factionId = Fleet.FactionOwnerID;
            FactionInfoDB? info = null;
            if (Fleet.Manager?.Game != null
                && Fleet.Manager.Game.Factions.TryGetValue(factionId, out var owner)
                && owner.TryGetDataBlob<FactionInfoDB>(out info))
            { }
            else if (Fleet.TryGetDataBlob<FactionInfoDB>(out var selfInfo))
                info = selfInfo;

            int tier = GeoSurveyLevels.ShipSurveyTier(info);
            GeoSurveyLevels.EnsureDerived(geoSurveyableDB, factionId);
            if (!geoSurveyableDB.NeedsSurvey(factionId, tier))
                return;

            uint points = totalSurveyPoints;
            var game = Target.Manager?.Game ?? Fleet.Manager?.Game;
            // Loop while points remain, even after the ship is capped: leftover from
            // finishing L1 must be banked into L2 rather than discarded because
            // NeedsSurvey becomes false at the cap.
            while (points > 0)
            {
                int next = GeoSurveyLevels.GetLevel(geoSurveyableDB, factionId) + 1;
                if (next > 4)
                    break;
                if (next > tier)
                {
                    // Bank leftover toward the next unpaid level so it carries over once
                    // the ship can survey that level (e.g. after tech-crust-survey).
                    GeoSurveyLevels.BankTowardNextLevel(geoSurveyableDB, factionId, next, points);
                    break;
                }
                if (!geoSurveyableDB.NeedsSurvey(factionId, tier))
                    break;
                if (!geoSurveyableDB.LevelPointsLeft.TryGetValue(factionId, out var left))
                {
                    left = GeoSurveyLevels.LevelCost(geoSurveyableDB.PointsRequired, next);
                    geoSurveyableDB.LevelPointsLeft[factionId] = left;
                    geoSurveyableDB.GeoSurveyStatus[factionId] = left;
                }

                if (points >= left)
                {
                    points -= left;
                    GeoSurveyLevels.MarkComplete(geoSurveyableDB, factionId, (byte)next);
                    GrantForLevel(info, game, (byte)next);
                    EventManager.Instance.Publish(
                        Event.Create(
                            EventType.GeoSurveyCompleted,
                            atDateTime,
                            $"Geo Survey of {Target.GetName(factionId)} complete ({GeoSurveyLevels.LevelName(next)})",
                            factionId,
                            Target.Manager.ManagerID,
                            Target.Id));
                }
                else
                {
                    left -= points;
                    geoSurveyableDB.LevelPointsLeft[factionId] = left;
                    geoSurveyableDB.GeoSurveyStatus[factionId] = left;
                    points = 0;
                }
            }
        }
    }

    void GrantForLevel(FactionInfoDB? info, Game? game, byte level)
    {
        if (info == null || !Target.TryGetDataBlob<MineralsDB>(out var mineralsDB))
            return;
        if (level >= GeoSurveyLevels.CrustLevel)
            mineralsDB.GrantFactionPartialAccess(info.FactionMask);
        else if (level == GeoSurveyLevels.ReconLevel)
            GeoSurveyLevels.GrantReconAccess(mineralsDB, Target, info.FactionMask, game);
    }

    private uint GetSurveyPoints(Entity entity)
    {
        uint totalSurveyPoints = 0;

        if(entity.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB))
        {
            // Crew plan phase 3: a surveyor short of crew works at F².
            totalSurveyPoints += Pulsar4X.Ships.ShipCrew.ScaleSurvey(entity, CommanderSkills.SurveyRate(geoSurveyAbilityDB.Speed, entity), grav: false);
        }

        if(entity.TryGetDataBlob<FleetDB>(out var fleetDB))
        {
            foreach(var child in fleetDB.Children)
            {
                totalSurveyPoints += GetSurveyPoints(child);
            }
        }

        return totalSurveyPoints;
    }
}