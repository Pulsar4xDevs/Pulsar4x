using System;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// Daily colony survey-station processor. A station surveys only its own body's layers
/// for its owner faction. Unpowered or uncrewed stations stall (power and crew shares
/// multiply the day's points, the same way mines do).
/// </summary>
public class GroundSurveyProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromDays(1);

    public TimeSpan FirstRunOffset => TimeSpan.FromHours(1);

    public Type GetParameterType => typeof(GroundSurveyAbilityDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (!entity.TryGetDataBlob<GroundSurveyAbilityDB>(out var ability)
            || !entity.TryGetDataBlob<ColonyInfoDB>(out var colony)
            || colony.PlanetEntity == null)
            return;

        var body = colony.PlanetEntity;
        int factionId = entity.FactionOwnerID;
        var game = entity.Manager?.Game ?? body.Manager?.Game;
        FactionInfoDB? info = null;
        if (game != null && game.Factions.TryGetValue(factionId, out var owner))
            owner.TryGetDataBlob(out info);

        var geo = GeoSurveyLevels.EnsureSurveyRecord(body, game);
        double efficiency = StationEfficiency(entity);
        var atDateTime = body.StarSysDateTime;

        foreach (var (key, speed) in ability.SpeedByLayer)
        {
            if (speed <= 0 || !GeoSurveyLevels.TryParseLayer(key, out var layer))
                continue;
            if (!GeoSurveyLevels.CanSurveyLayer(body, layer))
                continue;
            if (!GeoSurveyLevels.LayerNeedsSurvey(geo, factionId, layer, game))
                continue;

            uint points = 0;
            if (efficiency > 0)
                points = (uint)Math.Floor(speed * efficiency);
            if (points == 0)
                continue;

            if (layer == DepositLayer.Crust)
                ApplyCrust(entity, body, geo, info, game, factionId, points, atDateTime);
            else
                ApplyLayer(body, geo, info, factionId, layer, points, atDateTime);
        }

        ColonyPowerProcessor.RefreshIfIdleStateChanged(entity);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var entities = manager.GetAllEntitiesWithDataBlob<GroundSurveyAbilityDB>();
        foreach (var entity in entities)
            ProcessEntity(entity, deltaSeconds);
        return entities.Count;
    }

    /// <summary>
    /// Power satisfaction of the stations' PowerConsumerAtb tier, times workforce share
    /// of the matching StaffTier. Missing power or crew blobs, or no draw / no CrewReq,
    /// count as 1 (fully supplied). Tweaker should put PowerConsumerAtb(drawKw, tier)
    /// and CrewReq on the station template; Industry (tier 4) is the usual default.
    /// </summary>
    internal static double StationEfficiency(Entity colony)
    {
        double power = 1;
        double crew = 1;
        if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            && instances.TryGetComponentsByAttribute<GroundSurveyAtb>(out var stations))
        {
            foreach (var instance in stations)
            {
                if (!instance.IsEnabled)
                    continue;
                var design = instance.Design;
                if (design.TryGetAttribute<PowerConsumerAtb>(out var consumer) && consumer.Draw_kW > 0)
                    power = Math.Min(power, ColonyPowerProcessor.Satisfaction(colony, consumer.Tier));
                if (design.CrewReq > 0)
                    crew = Math.Min(crew, Workforce.Share(colony, Workforce.TierOf(design)));
            }
        }
        return Math.Clamp(power * crew, 0, 1);
    }

    static void ApplyCrust(Entity colony, Entity body, GeoSurveyableDB geo, FactionInfoDB? info, Game? game, int factionId, uint points, DateTime atDateTime)
    {
        // A colony survey station is not a ship scanner: it reaches Crust once tech-crust-survey is known
        // (the same tech unlocks the Crust Survey Station itself).
        int tier = GeoSurveyLevels.FactionSurveyTierCap(info);
        GeoSurveyLevels.EnsureDerived(geo, factionId);
        var completed = GeoSurveyLevels.ApplyCrustSurveyPoints(geo, factionId, points, tier);
        foreach (var level in completed)
        {
            GrantCrust(info, game, body, level);
            // ADA-354: a finished crust survey may find precursor ruins.
            Pulsar4X.Salvage.Artefacts.OnCrustSurveyed(body, factionId, level, atDateTime, colony);
            PublishCompleted(body, factionId, atDateTime,
                $"Geo Survey of {body.GetName(factionId)} complete ({GeoSurveyLevels.LevelName(level)})");
        }
    }

    static void ApplyLayer(Entity body, GeoSurveyableDB geo, FactionInfoDB? info, int factionId, DepositLayer layer, uint points, DateTime atDateTime)
    {
        uint cost = GeoSurveyLevels.LayerCost(geo, layer);
        var dict = GeoSurveyLevels.LayerPointsDict(geo, layer);
        if (dict == null)
            return;
        if (!dict.TryGetValue(factionId, out var left))
            left = cost;
        if (left == 0)
            return;

        if (points >= left)
        {
            dict[factionId] = 0;
            if (info != null && body.TryGetDataBlob<MineralsDB>(out var minerals))
                minerals.GrantLayerAccess(layer, info.FactionMask);
            MiningHelper.RefreshBodyMiningRates(body);
            PublishCompleted(body, factionId, atDateTime,
                $"{layer} survey of {body.GetName(factionId)} complete");
        }
        else
        {
            dict[factionId] = left - points;
        }
    }

    static void GrantCrust(FactionInfoDB? info, Game? game, Entity body, byte level)
    {
        if (info == null || !body.TryGetDataBlob<MineralsDB>(out var minerals))
            return;
        GeoSurveyLevels.GrantCrustAccess(minerals, body, info, game, level);
    }

    static void PublishCompleted(Entity body, int factionId, DateTime atDateTime, string text)
    {
        body.Manager.Game.Events.Publish(
            Event.Create(
                EventType.GeoSurveyCompleted,
                atDateTime,
                text,
                factionId,
                body.Manager?.ManagerID,
                body.Id));
    }
}
