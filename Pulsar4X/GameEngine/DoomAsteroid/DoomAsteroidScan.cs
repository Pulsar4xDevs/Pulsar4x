using System;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Finding the alien device in a doom asteroid. A geo survey of the rock (any level, <see cref="Pulsar4X.GeoSurveys.GeoSurveyProcessor"/>)
/// calls <see cref="Scan"/>; so can a dedicated scan order later. The first scan by a faction records the find in
/// <see cref="DoomsdayAsteroidDB.AlienTechFoundBy"/> (the faction's research lead) and publishes
/// <see cref="EventType.AlienTechDiscovered"/>: the rock was put on this course on purpose.
/// </summary>
public static class DoomAsteroidScan
{
    /// <summary>
    /// Scans <paramref name="asteroid"/> for <paramref name="factionId"/>. True when this scan found the device; false when
    /// the faction had already found it or the entity is not a doom asteroid. The captain of <paramref name="surveyor"/>
    /// (any captained ship when null) reports the find on officer comms (<see cref="DoomAsteroidComms.AlienTechFound"/>).
    /// </summary>
    public static bool Scan(Entity asteroid, int factionId, DateTime at, Entity? surveyor = null)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom) || doom.AlienTechFoundBy.ContainsKey(factionId))
            return false;
        doom.AlienTechFoundBy[factionId] = at;
        asteroid.Manager.Game.Events.Publish(Event.Create(EventType.AlienTechDiscovered, at, DiscoveryText(asteroid, doom),
            factionId, asteroid.Manager.ManagerID, asteroid.Id));
        DoomAsteroidComms.AlienTechFound(asteroid, factionId, surveyor, at);
        return true;
    }

    /// <summary>
    /// True when <paramref name="factionId"/> knows the rock's seams and voids (<see cref="AsteroidInteriorDB.Features"/>): once its
    /// crust-level survey is complete. Its materials are read as minerals by the normal survey rules before that.
    /// </summary>
    public static bool FeaturesKnownTo(Entity asteroid, int factionId)
        => asteroid.TryGetDataBlob<Pulsar4X.GeoSurveys.GeoSurveyableDB>(out var geo)
           && Pulsar4X.GeoSurveys.GeoSurveyLevels.HasLevel(geo, factionId, Pulsar4X.GeoSurveys.GeoSurveyLevels.CrustLevel);

    /// <summary>True when <paramref name="factionId"/> has found the device: the hook a research lead or an advisor reads.</summary>
    public static bool HasAlienTechLead(DoomsdayAsteroidDB doom, int factionId) => doom.AlienTechFoundBy.ContainsKey(factionId);

    /// <summary>The discovery as the game log tells it.</summary>
    public static string DiscoveryText(Entity asteroid, DoomsdayAsteroidDB doom)
    {
        string state = doom.AlienCoreDestroyed ? "Its remains" : "It";
        return $"Survey of {asteroid.GetDefaultName()} found an artificial object 12-20 m under the regolith: a {doom.AlienDeviceName.ToLowerInvariant()} of "
               + $"non-human alloy. {state} has been firing to keep the rock on course for {doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}. "
               + "Someone put it there on purpose.";
    }
}
