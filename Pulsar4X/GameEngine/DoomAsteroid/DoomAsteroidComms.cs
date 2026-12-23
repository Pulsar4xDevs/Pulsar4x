using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Datablobs;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Salvage;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// The doom asteroid talks to the player through officer comms (<see cref="CommsBriefings"/>):
/// <list type="bullet">
/// <item><description>Detection: the home administrator's alert, with the impact date (<see cref="CheckDetection"/>, hourly from <see cref="DoomAsteroidProcessor"/>).</description></item>
/// <item><description>NPC sighting: the first NPC with a colony in the rock's system whose own sensors pick the rock up checks its orbit
/// for <see cref="SightingCheckDays"/>, then makes it public to every faction it is not hostile to (<see cref="CheckNpcSighting"/>).</description></item>
/// <item><description>Belt sighting: an NPC belt miner's passive sensor picks the rock up on its confirming pass through the belt and
/// the NPC makes it public (<see cref="CheckBeltSighting"/>, from <see cref="PublicSightingYears"/> before the impact).</description></item>
/// <item><description>Late discovery, the fallback: in a campaign start, if no NPC has made it public <see cref="LateDiscoveryYears"/>
/// before the impact, an NPC comes across it by chance and makes it public (<see cref="CheckLateDiscovery"/>).</description></item>
/// <item><description>Countdown: the administrator again at <see cref="CountdownYears"/> years to impact, while it is inbound.</description></item>
/// <item><description>Alien tech: the surveying ship's captain reports the guidance core (<see cref="AlienTechFound"/>, from <see cref="DoomAsteroidScan"/>).</description></item>
/// <item><description>Outcome: the administrator reports it deflected, split or impacted (<see cref="Outcome"/>).</description></item>
/// </list>
/// Each is posted once per faction (comms dedupe keys). See docs/plans/doom-asteroid-comms.md.
/// </summary>
public static class DoomAsteroidComms
{
    /// <summary>Years to impact at which an inbound rock is brought up again, largest first.</summary>
    public static readonly int[] CountdownYears = { 10, 1 };

    /// <summary>
    /// Years before the impact from which a belt miner's sighting makes the rock public (<see cref="CheckBeltSighting"/>). The Sol
    /// start's rock (a about 2.0 AU, e about 0.57, a 2.86-year orbit) is back up in the belt near its second-to-last aphelion then
    /// (about 3.0 AU; that aphelion is about 4.4 years before the impact). On the passes before, a sighting is only an odd rock: its
    /// orbit is not yet known well enough to call it a collision course, so it stays with the faction that saw it.
    /// </summary>
    public const double PublicSightingYears = 4.75;

    /// <summary>
    /// The fallback (<see cref="CheckLateDiscovery"/>): years before the impact at which an NPC faction makes public a rock that no belt
    /// miner has. It was 5; at 4 it never cuts in ahead of a belt sighting on the confirming pass (<see cref="PublicSightingYears"/>),
    /// and still leaves time to deflect or break the rock up.
    /// </summary>
    public const double LateDiscoveryYears = 4;

    /// <summary>
    /// Days an NPC spends checking the orbit after its own sensors first pick the rock up, before it makes it public
    /// (<see cref="CheckNpcSighting"/>). Long enough that the player's own stations, which usually see it within days of Luna's, often
    /// get there first; short enough that a sighting weeks ahead of the player's still reaches the player weeks early.
    /// </summary>
    public const double SightingCheckDays = 5;

    /// <summary>When a belt miner's sighting starts to count as a public find (<see cref="PublicSightingYears"/> before the impact).</summary>
    public static DateTime PublicSightingFrom(DoomsdayAsteroidDB doom) => doom.PredictedImpactDate.AddDays(-365.25 * PublicSightingYears);

    /// <summary>
    /// The late discovery never comes before this share of the time from the start to the impact has passed, so a short
    /// timeline keeps its last quarter for the player's own sensors (<see cref="LateDiscoveryDate"/>).
    /// </summary>
    public const double LateDiscoveryEarliestShare = 0.75;

    /// <summary>
    /// When an NPC makes the rock public, for a rock placed at <paramref name="start"/> to hit at <paramref name="impact"/>:
    /// <see cref="LateDiscoveryYears"/> before the impact, or later when that is before <see cref="LateDiscoveryEarliestShare"/>
    /// of the time has passed. The 50-year start's rock is made public 5 years out; a 10-year rock 2.5 years out.
    /// </summary>
    public static DateTime LateDiscoveryDate(DateTime start, DateTime impact)
    {
        var lead = TimeSpan.FromDays(365.25 * LateDiscoveryYears);
        var lastShare = TimeSpan.FromTicks((long)((impact - start).Ticks * (1 - LateDiscoveryEarliestShare)));
        return impact - (lead < lastShare ? lead : lastShare);
    }

    /// <summary>
    /// Records <paramref name="factionId"/> as knowing about the rock and posts the administrator's alert. Each faction
    /// is alerted once. True when this call was the first detection. Also publishes <see cref="EventType.DoomAsteroidDetected"/>
    /// for the faction, which stops the clock when its event log halts on it (the client turns that on for the player).
    /// The faction tracks the rock from here (<see cref="DoomTracking.Track"/>): its contact is pushed to its clients, so the
    /// alert's rock is on the map, and it is kept (<see cref="KeepTracked"/>). <paramref name="announcedBy"/>: the NPC that made
    /// the rock public (<see cref="MakePublic"/>), named in the alert; null when the faction found it itself. <paramref name="sightedBy"/>:
    /// the NPC's belt miner whose sensor saw it, named in the alert too; null for the fallback's chance find.
    /// </summary>
    public static bool Detected(Entity asteroid, int factionId, DateTime now, Entity? announcedBy = null, Entity? sightedBy = null)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (doom.DetectedBy.ContainsKey(factionId) || !asteroid.Manager.Game.Factions.TryGetValue(factionId, out var faction))
            return false;
        doom.DetectedBy[factionId] = now;
        // Tracking of its orbit starts with the first sighting: its chance of hitting firms up from here (DoomTracking).
        if (doom.TrackedSince == default)
            doom.TrackedSince = now;
        // A sensor scan's own contact is not pushed to the clients (agent-notes), so without this the alert came with no rock on the map.
        DoomTracking.Track(asteroid, factionId, now);
        CommsBriefings.AsteroidAlert(faction, asteroid, now, announcedBy: announcedBy, sightedBy: sightedBy);
        string how = announcedBy == null ? "detected" : $"made public by {announcedBy.GetName(factionId)}";
        asteroid.Manager.Game.Events.Publish(Event.Create(EventType.DoomAsteroidDetected, now,
            $"{asteroid.GetName(factionId)} {how}: on a collision course with {doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}",
            factionId, asteroid.Manager.ManagerID, asteroid.Id));
        return true;
    }

    /// <summary>
    /// Each faction that has found the rock keeps a contact on it: its observatories track the orbit from the first sighting on.
    /// A passive sensor drops the rock when its faint reflection fades as it swings away (about three months after the Warp Tech
    /// Start's first sighting); this puts it back (<see cref="DoomTracking.Track"/>).
    /// </summary>
    public static void KeepTracked(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        foreach (int factionId in doom.DetectedBy.Keys)
        {
            if (!asteroid.Manager.HasSensorContact(factionId, asteroid.Id))
                DoomTracking.Track(asteroid, factionId, now);
        }
    }

    /// <summary>
    /// On the rock's <see cref="DoomsdayAsteroidDB.LateDiscoveryDate"/>, an NPC faction comes across it by chance
    /// (<see cref="LateDiscoverer"/>) and makes it public: every faction that has not seen it yet gets the administrator's alert
    /// naming that NPC, and the rock on its map. A faction that already found it hears nothing more. Runs once; with no NPC in the
    /// rock's system nothing happens and the rock stays unseen until a faction's own sensors find it. Returns the NPC, or null.
    /// An NPC colony's own sensor sighting earlier makes it public already (<see cref="CheckNpcSighting"/>), and then this does nothing.
    /// </summary>
    public static Entity? CheckLateDiscovery(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat || doom.LateDiscoveryDate is not { } due || now < due)
            return null;
        doom.LateDiscoveryDate = null;
        // A belt miner made it public already: nothing more to say.
        if (doom.LateDiscoveryBy != null)
            return null;
        var finder = LateDiscoverer(asteroid, doom);
        if (finder == null)
            return null;
        MakePublic(asteroid, doom, finder, now);
        return finder;
    }

    /// <summary>
    /// <paramref name="finder"/> (an NPC faction) makes the rock public: it records its own detection, and every faction that has not
    /// seen it gets the alert naming it (and <paramref name="sightedBy"/>, its ship, when one saw it), the event and the rock on its map.
    /// The fallback date is cleared, so it is made public once.
    /// </summary>
    public static void MakePublic(Entity asteroid, DoomsdayAsteroidDB doom, Entity finder, DateTime now, Entity? sightedBy = null)
    {
        doom.LateDiscoveryBy = finder.Id;
        doom.LateDiscoveryDate = null;
        var game = asteroid.Manager.Game;
        Detected(asteroid, finder.Id, now);
        foreach (var faction in game.Factions.Values.ToList())
        {
            if (faction != game.GameMasterFaction)
                Detected(asteroid, faction.Id, now, finder, sightedBy);
        }
    }

    /// <summary>
    /// <see cref="SightingCheckDays"/> after the first NPC's own sensors picked the rock up (<see cref="DoomsdayAsteroidDB.NpcSightingBy"/>,
    /// set by <see cref="CheckDetection"/>), that NPC makes it public, unless the rock already is. Every faction it is not hostile to
    /// (<see cref="FactionSituation.IsHostile"/>: its own stance Hostile, or none) and that has not seen the rock gets the alert naming
    /// the NPC and its colony's observatory, the event and the rock on its map. Its enemies are not told; they still find it with their
    /// own sensors. Runs once (<see cref="DoomsdayAsteroidDB.LateDiscoveryBy"/>), so the belt sighting and the fallback then do nothing.
    /// Returns the NPC, or null.
    /// </summary>
    public static Entity? CheckNpcSighting(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat || doom.LateDiscoveryBy != null || doom.NpcSightingBy is not { } by || doom.NpcSightingOn is not { } on
            || now < on.AddDays(SightingCheckDays))
            return null;
        var game = asteroid.Manager.Game;
        if (!game.Factions.TryGetValue(by, out var npc))
            return null;
        var observatory = NpcColony(asteroid, by);
        if (!npc.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        doom.LateDiscoveryBy = by;
        doom.LateDiscoveryDate = null;
        foreach (var faction in game.Factions.Values.ToList())
        {
            if (faction != game.GameMasterFaction && faction != npc && !FactionSituation.IsHostile(game, info, faction.Id))
                Detected(asteroid, faction.Id, now, npc, observatory);
        }
        return npc;
    }

    /// <summary>The colony of <paramref name="factionId"/> in the rock's system, one with a sensor first, then the lowest id; or null.</summary>
    static Entity? NpcColony(Entity asteroid, int factionId)
        => asteroid.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.FactionOwnerID == factionId)
            .OrderByDescending(c => c.HasDataBlob<SensorAbilityDB>())
            .ThenBy(c => c.Id)
            .FirstOrDefault();

    /// <summary>
    /// From <see cref="PublicSightingFrom"/> on, the first NPC belt miner whose passive sensor picks the rock up (<see cref="SightedBy"/>)
    /// makes it public (<see cref="MakePublic"/>), naming the ship. The player's ships do not count: the player's own sighting is
    /// <see cref="CheckDetection"/>. Runs until the rock is public, by a sighting or by the fallback. Returns the NPC, or null.
    /// </summary>
    public static Entity? CheckBeltSighting(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat || doom.LateDiscoveryBy != null || now < PublicSightingFrom(doom))
            return null;
        var game = asteroid.Manager.Game;
        foreach (var ship in asteroid.Manager.GetAllEntitiesWithDataBlob<ShipInfoDB>().OrderBy(s => s.Id))
        {
            int owner = ship.FactionOwnerID;
            if (!ship.IsValid || owner == game.LocalHumanFactionId || owner == game.GameMasterFaction.Id
                || !game.Factions.TryGetValue(owner, out var npc) || Wrecks.IsWreck(ship))
                continue;
            if (!SightedBy(ship, asteroid, now))
                continue;
            MakePublic(asteroid, doom, npc, now, ship);
            return npc;
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="ship"/> is a belt miner (a working passive sensor and an asteroid miner,
    /// <see cref="CatalogShipDesignSource.IsBeltMiner"/>) and one of its passive sensors picks up the rock's reflected sunlight from
    /// where the ship is now (<see cref="SensorTools.GetDetectedEntites"/>, the scan's own sums). The Passive Sensor S50 sees the Sol
    /// start's 5.5 km rock only about 0.02-0.03 AU away, so the miner has to go and look (<see cref="ProspectPlanner"/>).
    /// </summary>
    public static bool SightedBy(Entity ship, Entity asteroid, DateTime now)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || !ship.TryGetDataBlob<PositionDB>(out var position))
            return false;
        var working = instances.AllComponents.Values.Where(p => p.Design != null && p.IsWorking).Select(p => p.Design).Distinct().ToList();
        if (!CatalogShipDesignSource.IsBeltMiner(working))
            return false;
        var targets = new List<Entity> { asteroid };
        foreach (var sensor in working.Where(CatalogShipDesignSource.IsPassiveSensor))
        {
            var seen = SensorTools.GetDetectedEntites(sensor.GetAttribute<SensorReceiverAtb>(), position.AbsolutePosition, targets, now, ship.FactionOwnerID);
            if (seen[0] is { } value && value.SignalStrength_W > 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The NPC faction that comes across the rock: one with a colony on the target, else anywhere in the rock's system; among those,
    /// one whose colony there has a sensor first, then the lowest faction id. Not the player's faction (<see cref="Game.LocalHumanFactionId"/>)
    /// or the game master. Null when there is none.
    /// </summary>
    public static Entity? LateDiscoverer(Entity asteroid, DoomsdayAsteroidDB doom)
    {
        var game = asteroid.Manager.Game;
        return asteroid.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.FactionOwnerID != game.LocalHumanFactionId && c.FactionOwnerID != game.GameMasterFaction.Id
                        && game.Factions.ContainsKey(c.FactionOwnerID))
            .OrderByDescending(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.Id == doom.TargetBodyId)
            .ThenByDescending(c => c.HasDataBlob<SensorAbilityDB>())
            .ThenBy(c => c.FactionOwnerID)
            .Select(c => game.Factions[c.FactionOwnerID])
            .FirstOrDefault();
    }

    /// <summary>
    /// Detects the inbound rock for each faction that has not seen it yet and now can (<see cref="CanSee"/>). The first NPC (not the
    /// player's faction or the game master) with a colony in the rock's system to see it while it is not yet public is kept
    /// (<see cref="DoomsdayAsteroidDB.NpcSightingBy"/>): it makes the rock public a few days later (<see cref="CheckNpcSighting"/>).
    /// </summary>
    public static void CheckDetection(Entity asteroid, DoomsdayAsteroidDB doom, DateTime now)
    {
        if (!doom.IsThreat)
            return;
        var game = asteroid.Manager.Game;
        foreach (var faction in game.Factions.Values.ToList())
        {
            if (faction == game.GameMasterFaction || doom.DetectedBy.ContainsKey(faction.Id))
                continue;
            if (!CanSee(asteroid, faction))
                continue;
            Detected(asteroid, faction.Id, now);
            if (faction.Id != game.LocalHumanFactionId && doom.NpcSightingBy == null && doom.LateDiscoveryBy == null
                && NpcColony(asteroid, faction.Id) != null)
            {
                doom.NpcSightingBy = faction.Id;
                doom.NpcSightingOn = now;
            }
        }
    }

    /// <summary>
    /// True when <paramref name="faction"/> has a sensor contact on the rock: a passive sensor picked up the sunlight it
    /// reflects (<see cref="Galaxy.AsteroidFactory.DoomAlbedo"/>, docs/plans/sensor-rework.md). Surveying it also counts
    /// (<see cref="AlienTechFound"/>).
    /// </summary>
    public static bool CanSee(Entity asteroid, Entity faction)
        => asteroid.Manager.HasSensorContact(faction.Id, asteroid.Id);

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
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (!asteroid.Manager.Game.Factions.TryGetValue(factionId, out var faction))
            return;
        Detected(asteroid, factionId, now);
        var ship = surveyor;
        if (ship != null && ship.TryGetDataBlob<FleetDB>(out var fleet) && fleet.FlagShipID >= 0
            && ship.Manager!.TryGetGlobalEntityById(fleet.FlagShipID, out var flagship))
            ship = flagship;
        string finding = $"Under the regolith we found something that is not rock: an {doom.AlienDeviceName.ToLowerInvariant()}, "
                         + $"12-20 m down, in an alloy nobody here can name. It has been firing to hold this rock on course for "
                         + $"{doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}. Someone put it there on purpose."
                         + (Artefacts.FoundSite(asteroid, factionId) is { Parts.Count: > 0 }
                             ? " Its drive hardware looks intact: a ship with a salvage module alongside could cut it out for our engineers."
                             : "");
        string key = $"doom-alien-tech:{asteroid.Id}";
        if (ship != null && ship.IsValid)
            CommsBriefings.SurveyDiscovery(faction, ship, asteroid, finding, now, key);
        else
            FactionComms.PostFromCaptain(faction, CommsCategory.Discovery, $"Survey report: {asteroid.GetName(factionId)}",
                $"{finding} I recommend we follow it up.", now, focus: asteroid, dedupeKey: key);
    }

    /// <summary>
    /// The game log's line for a split: how many pieces, the largest, and the debris cloud. Not which pieces will hit: that is each
    /// piece's chance of hitting, rough until it has been tracked a while (<see cref="DoomTracking"/>).
    /// </summary>
    public static string SplitText(Entity asteroid, DoomsdayAsteroidDB doom, DoomSplitOutcome split, DateTime at)
    {
        var docs = split.Pieces.Select(p => p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).ToList();
        string largest = docs.Count > 0 ? $", the largest {2 * docs.Max(d => d.RadiusM):N0} m" : "";
        string cloud = split.Cloud != null && split.Cloud.TryGetDataBlob<DebrisCloudDB>(out var c) ? $"; a debris cloud of {c.TotalMassKg / 1000:N0} t spreading at {c.DispersalMs:0.##} m/s" : "";
        return $"{asteroid.GetDefaultName()} split into {split.Pieces.Count} tracked pieces{largest}{cloud}. Each piece's chance of hitting {doom.TargetName} firms up as it is tracked";
    }

    /// <summary>
    /// The rock was deflected, split or hit: the administrator tells every faction that knew about it, the faction
    /// whose weapons did it (<paramref name="byFactionId"/>), and, on impact, every faction with a colony on the target.
    /// Returns the factions told (empty while it is still a threat).
    /// </summary>
    public static List<int> Outcome(Entity asteroid, int? byFactionId, DateTime now)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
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
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                if (colonyColonyInfoDB.PlanetEntity.Id == doom.TargetBodyId)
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
