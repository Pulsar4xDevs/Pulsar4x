using System;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Salvage;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Finding the alien device in a doom asteroid. A geo survey of the rock (any level, <see cref="Pulsar4X.GeoSurveys.GeoSurveyProcessor"/>)
/// calls <see cref="Scan"/>; so can a dedicated scan order later. The first scan by a faction records the find in
/// <see cref="DoomsdayAsteroidDB.AlienTechFoundBy"/> (the faction's research lead) and publishes
/// <see cref="EventType.AlienTechDiscovered"/>: the rock was put on this course on purpose. The find also makes the core a dig
/// site (<see cref="RevealCore"/>): a ship with a salvage module alongside the rock cuts its drive parts out, as it digs precursor
/// ruins (<see cref="Artefacts"/>), and studying one teaches the faction to build it (<see cref="ReverseEngineering"/>).
/// </summary>
public static class DoomAsteroidScan
{
    /// <summary>
    /// The templates of the guidance core's salvageable parts: the alien warp drive that steers the rock, the jump drive that
    /// brought it here, and the power plant that runs them (<see cref="CorePowerPlant"/>). Each is made once as a Game Master design
    /// named "Alien ..." at the template's default sizes, the warp drive at <see cref="CoreWarpDriveMassKg"/> and the power plant at
    /// <see cref="CorePowerPlantMassKg"/>.
    /// </summary>
    public static readonly string[] CoreTemplates = { "alcubierre-warp-drive", "jump-drive", CorePowerPlant };

    /// <summary>
    /// A steam turbine reactor: its fuel is sealed inside, so it needs no fissile fuel or tech the finder lacks. Without it an Early Tech
    /// ship cannot hold the alien warp bubble (about 19 kW) with its solar panels, and the salvaged drive would be no skip at all.
    /// </summary>
    public const string CorePowerPlant = "steam-turbine-reactor";

    /// <summary>The core's power plant mass, kg: about 37 kW, twice the default turbine's mass.</summary>
    public const double CorePowerPlantMassKg = 4000;

    /// <summary>
    /// The core's warp drive mass, kg: half the template's default 2,500 kg, so that since the Alcubierre retune (24 Dec 2026,
    /// sustain 6e-7 and creation 0.04 of the drive's power) its bubble is still about 19 kW to hold and 1,250 MJ to open.
    /// </summary>
    public const double CoreWarpDriveMassKg = 1250;

    public const string CorePartPrefix = "Alien ";

    /// <summary>
    /// Makes the guidance core a dig site on the rock (an <see cref="ArtefactDB"/>, once; its parts are <see cref="CoreTemplates"/>)
    /// and records <paramref name="factionId"/> as having found it. A core already destroyed by weapons leaves no parts. Returns the
    /// site, or null when nothing is left to dig.
    /// </summary>
    public static ArtefactSite? RevealCore(Entity asteroid, DoomsdayAsteroidDB doom, int factionId)
    {
        if (!asteroid.TryGetDataBlob<ArtefactDB>(out var db))
        {
            db = new ArtefactDB();
            if (!doom.AlienCoreDestroyed)
            {
                var site = new ArtefactSite { Name = $"{doom.AlienDeviceName.ToLowerInvariant()} in {asteroid.GetDefaultName()}" };
                var master = asteroid.Manager.Game.GameMasterFaction;
                foreach (string template in CoreTemplates)
                {
                    double? mass = template == CorePowerPlant ? CorePowerPlantMassKg : template == "alcubierre-warp-drive" ? CoreWarpDriveMassKg : null;
                    if (Artefacts.PrecursorDesign(master, template, CorePartPrefix, mass) is { } design)
                        site.Parts.Add(design);
                }
                if (site.Parts.Count > 0)
                    db.Site = site;
            }
            asteroid.SetDataBlob(db);
        }
        db.Site?.FoundBy.Add(factionId);
        return db.Site;
    }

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
        RevealCore(asteroid, doom, factionId);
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
