using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// The doom asteroid talks to the player through officer comms (<see cref="CommsBriefings"/>):
/// <list type="bullet">
/// <item><description>Detection: the home administrator's alert, with the impact date (<see cref="CheckDetection"/>, hourly from <see cref="DoomAsteroidProcessor"/>).</description></item>
/// <item><description>Countdown: the administrator again at <see cref="CountdownYears"/> years to impact, while it is inbound.</description></item>
/// <item><description>Alien tech: the surveying ship's captain reports the guidance core (<see cref="AlienTechFound"/>, from <see cref="DoomAsteroidScan"/>).</description></item>
/// <item><description>Outcome: the administrator reports it deflected, shattered or impacted (<see cref="Outcome"/>).</description></item>
/// </list>
/// Each is posted once per faction (comms dedupe keys). See docs/plans/doom-asteroid-comms.md.
/// </summary>
public static class DoomAsteroidComms
{
    /// <summary>
    /// A faction sees the rock once it is within this of one of its colonies' bodies (ground observatories) or of one of
    /// its sensor-carrying entities in the system, or once it is a sensor contact. 0.5 AU: a 1 km rock is about magnitude 20 there.
    /// </summary>
    public const double DetectionRangeM = 0.5 * UniversalConstants.Units.MetersPerAu;

    /// <summary>Years to impact at which an inbound rock is brought up again, largest first.</summary>
    public static readonly int[] CountdownYears = { 10, 1 };

    /// <summary>
    /// Records <paramref name="factionId"/> as knowing about the rock and posts the administrator's alert. Each faction
    /// is alerted once. True when this call was the first detection. Also publishes <see cref="EventType.DoomAsteroidDetected"/>
    /// for the faction, which stops the clock when its event log halts on it (the client turns that on for the player).
    /// </summary>
    public static bool Detected(Entity asteroid, int factionId, DateTime now)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        if (doom.DetectedBy.ContainsKey(factionId) || !asteroid.Manager.Game.Factions.TryGetValue(factionId, out var faction))
            return false;
        doom.DetectedBy[factionId] = now;
        CommsBriefings.AsteroidAlert(faction, asteroid, now);
        asteroid.Manager.Game.Events.Publish(Event.Create(EventType.DoomAsteroidDetected, now,
            $"{asteroid.GetName(factionId)} detected on a collision course with {doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}",
            factionId, asteroid.Manager.ManagerID, asteroid.Id));
        return true;
    }

    /// <summary>Detects the inbound rock for each faction that has not seen it yet and now can (<see cref="CanSee"/>).</summary>
    public static void CheckDetection(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat)
            return;
        var game = asteroid.Manager.Game;
        foreach (var faction in game.Factions.Values.ToList())
        {
            if (faction == game.GameMasterFaction || doom.DetectedBy.ContainsKey(faction.Id))
                continue;
            if (CanSee(asteroid, faction))
                Detected(asteroid, faction.Id, now);
        }
    }

    /// <summary>True when <paramref name="faction"/> has a sensor contact on the rock, or a colony or sensor within <see cref="DetectionRangeM"/> of it.</summary>
    public static bool CanSee(Entity asteroid, Entity faction)
    {
        var manager = asteroid.Manager;
        if (manager.HasSensorContact(faction.Id, asteroid.Id))
            return true;
        var rock = asteroid.GetDataBlob<PositionDB>().AbsolutePosition;
        if (faction.TryGetDataBlob<FactionInfoDB>(out var info))
        {
            foreach (var colony in info.Colonies)
            {
                if (colony.IsValid && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) && colonyInfo.PlanetEntity.IsValid
                    && colonyInfo.PlanetEntity.Manager == manager
                    && (colonyInfo.PlanetEntity.GetDataBlob<PositionDB>().AbsolutePosition - rock).Length() <= DetectionRangeM)
                    return true;
            }
        }
        foreach (var sensor in manager.GetAllEntitiesWithDataBlob<SensorAbilityDB>())
        {
            if (sensor.FactionOwnerID == faction.Id && sensor.TryGetDataBlob<PositionDB>(out var position)
                && (position.AbsolutePosition - rock).Length() <= DetectionRangeM)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Posts each countdown briefing the rock has reached, to each faction that found it with more than that mark left
    /// (a rock found 6 years out gets the 1-year reminder, not the 10-year one).
    /// </summary>
    public static void CheckCountdown(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat)
            return;
        var game = asteroid.Manager.Game;
        foreach (var (factionId, found) in doom.DetectedBy.ToList())
        {
            if (!game.Factions.TryGetValue(factionId, out var faction))
                continue;
            foreach (int years in CountdownYears)
            {
                var mark = doom.PredictedImpactDate.AddDays(-years * 365.25);
                if (now >= mark && found < mark)
                    CommsBriefings.DoomAsteroidCountdown(faction, asteroid, years, now);
            }
        }
    }

    /// <summary>
    /// The captain of <paramref name="surveyor"/> (a ship, or a fleet whose flagship speaks) tells
    /// <paramref name="factionId"/> about the alien guidance core. The faction also counts as having found the rock.
    /// </summary>
    public static void AlienTechFound(Entity asteroid, int factionId, Entity? surveyor, DateTime now)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        if (!asteroid.Manager.Game.Factions.TryGetValue(factionId, out var faction))
            return;
        Detected(asteroid, factionId, now);
        var ship = surveyor;
        if (ship != null && ship.TryGetDataBlob<FleetDB>(out var fleet) && fleet.FlagShipID >= 0
            && ship.Manager!.TryGetGlobalEntityById(fleet.FlagShipID, out var flagship))
            ship = flagship;
        string finding = $"Under the regolith we found something that is not rock: an {doom.AlienDeviceName.ToLowerInvariant()}, "
                         + $"12-20 m down, in an alloy nobody here can name. It has been firing to hold this rock on course for "
                         + $"{doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}. Someone put it there on purpose.";
        string key = $"doom-alien-tech:{asteroid.Id}";
        if (ship != null && ship.IsValid)
            CommsBriefings.SurveyDiscovery(faction, ship, asteroid, finding, now, key);
        else
            FactionComms.PostFromCaptain(faction, CommsCategory.Discovery, $"Survey report: {asteroid.GetName(factionId)}",
                $"{finding} I recommend we follow it up.", now, focus: asteroid, dedupeKey: key);
    }

    /// <summary>
    /// The rock was deflected, shattered or hit: the administrator tells every faction that knew about it, the faction
    /// whose weapons did it (<paramref name="byFactionId"/>), and, on impact, every faction with a colony on the target.
    /// Returns the factions told (empty while it is still a threat).
    /// </summary>
    public static List<int> Outcome(Entity asteroid, int? byFactionId, DateTime now)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        var briefed = new List<int>();
        if (doom.IsThreat)
            return briefed;
        var game = asteroid.Manager.Game;
        var told = new HashSet<int>(doom.DetectedBy.Keys);
        told.UnionWith(doom.AlienTechFoundBy.Keys);
        if (byFactionId is { } by)
            told.Add(by);
        if (doom.State == DoomAsteroidState.Impacted)
        {
            foreach (var colony in asteroid.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (colony.GetDataBlob<ColonyInfoDB>().PlanetEntity.Id == doom.TargetBodyId)
                    told.Add(colony.FactionOwnerID);
            }
        }
        foreach (int factionId in told)
        {
            if (game.Factions.TryGetValue(factionId, out var faction) && faction != game.GameMasterFaction)
            {
                CommsBriefings.DoomAsteroidOutcome(faction, asteroid, now);
                briefed.Add(factionId);
            }
        }
        return briefed;
    }
}
