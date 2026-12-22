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

            int tier = GeoSurveyLevels.ShipSurveyTier(Fleet);
            GeoSurveyLevels.EnsureDerived(geoSurveyableDB, factionId);
            if (!geoSurveyableDB.NeedsSurvey(factionId, tier))
                return;

            var game = Target.Manager?.Game ?? Fleet.Manager?.Game;
            var completed = GeoSurveyLevels.ApplyCrustSurveyPoints(geoSurveyableDB, factionId, totalSurveyPoints, tier);
            foreach (var level in completed)
            {
                GrantForLevel(info, game, level);
                // ADA-354: a finished crust survey may find precursor ruins.
                Pulsar4X.Salvage.Artefacts.OnCrustSurveyed(Target, factionId, level, atDateTime, Fleet);
                Target.Manager.Game.Events.Publish(
                    Event.Create(
                        EventType.GeoSurveyCompleted,
                        atDateTime,
                        $"Geo Survey of {Target.GetName(factionId)} complete ({GeoSurveyLevels.LevelName(level)})",
                        factionId,
                        Target.Manager.ManagerID,
                        Target.Id));
            }
            // Surveying a doom asteroid finds the alien device inside it.
            if (completed.Count > 0)
                DoomAsteroid.DoomAsteroidScan.Scan(Target, factionId, atDateTime, Fleet);
        }
    }

    void GrantForLevel(FactionInfoDB? info, Game? game, byte level)
    {
        if (info == null || !Target.TryGetDataBlob<MineralsDB>(out var mineralsDB))
            return;
        GeoSurveyLevels.GrantCrustAccess(mineralsDB, Target, info, game, level);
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