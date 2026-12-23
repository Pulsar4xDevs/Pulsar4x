using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Comms;

/// <summary>
/// Ready-made event briefings for game systems to call. The doom asteroid posts them through
/// <see cref="DoomAsteroidComms"/>; the dev-tools preview uses them too.
/// </summary>
public static class CommsBriefings
{
    /// <summary>
    /// An administrator warns that <paramref name="asteroid"/> is heading for <paramref name="colony"/> (the home colony
    /// when null). For a doom asteroid it names the target and the impact date. Posted once per asteroid unless another
    /// <paramref name="dedupeKey"/> is given. <paramref name="announcedBy"/>: the NPC faction that came across the rock and made
    /// it public (<see cref="DoomAsteroidComms.CheckLateDiscovery"/>); null when the faction's own sensors found it.
    /// <paramref name="sightedBy"/>: what of the NPC's saw it, named in the alert: its belt prospector (<see cref="DoomAsteroidComms.CheckBeltSighting"/>)
    /// or its colony's observatory (<see cref="DoomAsteroidComms.CheckNpcSighting"/>); null for a find by chance.
    /// </summary>
    public static CommsMessage AsteroidAlert(Entity faction, Entity asteroid, DateTime now, Entity? colony = null, string? dedupeKey = null,
        Entity? announcedBy = null, Entity? sightedBy = null)
    {
        string rock = asteroid.GetName(faction.Id);
        string home = colony?.GetName(faction.Id) ?? HomeColonyName(faction);
        string found = announcedBy == null
            ? $"Our tracking stations have plotted {rock} on a collision course with "
            : sightedBy != null && sightedBy.HasDataBlob<ColonyInfoDB>()
                ? $"{announcedBy.GetName(faction.Id)} has gone public with a find: their observatory at {sightedBy.GetName(faction.Id)} picked up "
                  + $"{rock} on its passive sensor, and after some days checking its orbit they put it on a collision course with "
            : sightedBy != null
                ? $"{announcedBy.GetName(faction.Id)} has gone public with a find: their belt prospector {sightedBy.GetName(faction.Id)} picked up "
                  + $"{rock} on its passive sensor out in the asteroid belt, and their tracking puts it on a collision course with "
                : $"{announcedBy.GetName(faction.Id)} has gone public with a find: one of their observatories caught {rock} by chance "
                  + "while looking for something else, and their tracking puts it on a collision course with ";
        string course = asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)
            ? $"{found}{doom.TargetName}. "
              + (announcedBy != null ? "We had missed it. Our stations have it now. " : "")
              + $"Impact is predicted on {doom.PredictedImpactDate:yyyy-MM-dd}, {YearsLeft(doom, now)} from now. "
            : $"Our tracking stations have plotted {rock} on a course that brings it close to {home}. ";
        return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
            $"Asteroid on approach: {rock}",
            course
            + "The orbit is still being refined, but I want a ship out there to look at it before we decide anything. "
            + "The survey teams also report an odd reflection off its surface that does not match any rock we know.",
            now, colony, focus: asteroid, dedupeKey: dedupeKey ?? $"asteroid-alert:{asteroid.Id}");
    }

    /// <summary>
    /// An administrator reminds the faction that the doom asteroid is still inbound, <paramref name="yearsMark"/> years from impact.
    /// Posted once per asteroid and mark.
    /// </summary>
    public static CommsMessage DoomAsteroidCountdown(Entity faction, Entity asteroid, int yearsMark, DateTime now)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        string rock = asteroid.GetName(faction.Id);
        string body = yearsMark <= 1
            ? $"{rock} is less than a year out and still on course for {doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}. "
              + "Every month we wait, it takes a harder push to move it. If we have anything that can break it up, now is the time."
            : $"{rock} is {yearsMark} years out and still on course for {doom.TargetName}, impact {doom.PredictedImpactDate:yyyy-MM-dd}. "
              + "A small push now does what a large one cannot later. I would like a plan to deflect or destroy it.";
        return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
            yearsMark <= 1 ? $"One year to impact: {rock}" : $"{yearsMark} years to impact: {rock}",
            body, now, focus: asteroid, dedupeKey: $"doom-countdown-{yearsMark}:{asteroid.Id}");
    }

    /// <summary>
    /// An administrator reports how the doom asteroid's story turned: deflected, split into pieces, or impacted (sombre).
    /// Posted once per asteroid and outcome. Nothing is posted while it is still inbound.
    /// </summary>
    public static CommsMessage? DoomAsteroidOutcome(Entity faction, Entity asteroid, DateTime now)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        string rock = asteroid.GetName(faction.Id);
        string key = $"doom-{doom.State.ToString().ToLowerInvariant()}:{asteroid.Id}";
        switch (doom.State)
        {
            case DoomAsteroidState.Deflected:
                return FactionComms.PostFromAdministrator(faction, CommsCategory.Event,
                    $"{rock} deflected",
                    $"The tracking stations confirm it: {rock} has been pushed off course and will miss {doom.TargetName} by about "
                    + $"{DoomAsteroidDamage.PredictedMissDistanceM(doom, now) / 1000:N0} km. "
                    + "Whoever put it on that course will know it failed. Well done.",
                    now, focus: asteroid, dedupeKey: key);
            case DoomAsteroidState.Split:
            {
                var pieces = asteroid.Manager!.GetAllEntitiesWithDataBlob<DoomFragmentDB>()
                    .Where(e => (e.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB) ? doomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).ParentId == asteroid.Id).ToList();
                bool cloud = asteroid.Manager.GetAllEntitiesWithDataBlob<DebrisCloudDB>().Any(e => (e.TryGetDataBlob<DebrisCloudDB>(out var debrisCloudDB) ? debrisCloudDB : throw new KeyNotFoundException(nameof(DebrisCloudDB))).SplitDate == now);
                var largest = pieces.Select(e => e.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).OrderByDescending(d => d.MassKg).FirstOrDefault();
                return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
                    $"{rock} has split",
                    $"{rock} has broken up into {pieces.Count} pieces big enough to track"
                    + (largest != null ? $", the largest about {2 * largest.RadiusM:N0} m across" : "")
                    + (cloud ? ", and a cloud of smaller debris" : "") + ". "
                    + $"Every piece is a body of its own, and the big ones can still hit {doom.TargetName}. "
                    + "The tracking stations are working out where each one goes; their chances of hitting will be rough for a few weeks "
                    + "and firm up as we watch them.",
                    now, focus: asteroid, dedupeKey: key);
            }
            case DoomAsteroidState.Impacted:
                double energyMt = 0.5 * doom.MassKg * doom.ImpactSpeedMs * doom.ImpactSpeedMs / 4.184e15;
                return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
                    $"Impact on {doom.TargetName}",
                    $"{rock} struck {doom.TargetName} at {doom.ImpactSpeedMs / 1000:N1} km/s, about {energyMt:N0} megatons. "
                    + "We have lost contact with much of the surface. I have no numbers yet, and I am not sure I want them. "
                    + "We will do what we can for the survivors.",
                    now, focus: asteroid, dedupeKey: key);
        }
        return null;
    }

    /// <summary>
    /// The captain of <paramref name="ship"/> reports a find at <paramref name="body"/>. Posted once per ship, body and finding
    /// unless another <paramref name="dedupeKey"/> is given.
    /// </summary>
    public static CommsMessage SurveyDiscovery(Entity faction, Entity ship, Entity body, string finding, DateTime now, string? dedupeKey = null)
    {
        string where = body.GetName(faction.Id);
        return FactionComms.PostFromCaptain(faction, CommsCategory.Discovery,
            $"Survey report: {where}",
            $"Survey complete at {where}. {finding} I recommend we follow it up.",
            now, ship, focus: body, dedupeKey: dedupeKey ?? $"survey:{ship.Id}:{body.Id}:{finding}");
    }

    // ----- a captain about their orders: only what the player can act on, at most once a month a ship (CaptainReports) -----

    /// <summary>The third failure at one place. <paramref name="where"/> names it, or both ends of a route.</summary>
    internal static void KeepsFailing(Entity ship, MemoryEntry entry, string where, string why, DateTime now)
    {
        string trouble = entry.Kind switch
        {
            MemoryKind.Unreachable => $"We have tried {where} three times and cannot make the burn. I would like a tanker or a different target.",
            MemoryKind.Dry => $"We have called at {where} three times and found nothing to load. I would like another source.",
            MemoryKind.RouteClosed => $"We have tried the run {where} three times and the trade was closed each time. I would like another run.",
            _ => $"We have tried {where} three times and could not finish there. The last time: {why}. I would like different orders.",
        };
        ship.Manager!.TryGetGlobalEntityById(entry.SubjectId, out var focus);
        ship.Manager.Game.CaptainReports.Add(ship, $"No luck: {where}", trouble, focus, now);
    }

    /// <summary>A stop for fuel on the way of a given order.</summary>
    internal static void FuelDetour(Entity ship, Entity source, string why, DateTime now)
        => ship.Manager!.Game.CaptainReports.Add(ship, "A stop for fuel",
            $"We are putting in at {source.GetName(ship.FactionOwnerID)} for fuel first: {why}. Then we carry on with your orders.", null, now);

    /// <summary>A given order failed for want of Δv, and no fuel in reach would have helped.</summary>
    internal static void LacksFuel(Entity ship, string why, DateTime now)
        => ship.Manager!.Game.CaptainReports.Add(ship, "Not enough fuel",
            $"We cannot carry out your orders: the trip {why}, and there is no fuel in reach that would get us there. "
            + "I would like a tanker, or a target nearer by.", null, now);

    /// <summary>A captain who picks their own work would have some, were it not all tried lately.</summary>
    internal static void NothingLeft(Entity ship, DateTime now)
        => ship.Manager!.Game.CaptainReports.Add(ship, "Nothing left to do",
            "Every job I can find is one we have just failed at. I will try them again in time. Until then we are waiting for your orders.",
            null, now);

    /// <summary>
    /// Dev tools: post one sample message so its look can be checked in game. Each call posts a new message.
    /// </summary>
    public static CommsMessage Preview(Entity faction, CommsPreviewKind kind, DateTime now)
    {
        // The id the posted message will take: unique on the faction, saved with it, and seeded (the determinism scan).
        string unique = $"preview:{FactionComms.Of(faction).NextId}";
        switch (kind)
        {
            case CommsPreviewKind.CaptainTransmission:
            {
                var ship = CommsSpeakerResolver.CaptainedShip(faction);
                return FactionComms.PostFromCaptain(faction, CommsCategory.Event,
                    "Transmission from the bridge",
                    "All systems green and the crew is in good spirits. We are holding station and ready for orders. "
                    + "Say the word and we are under way.",
                    now, ship, dedupeKey: unique);
            }
            case CommsPreviewKind.AsteroidAlert:
            {
                var asteroid = SomeAsteroid(faction);
                if (asteroid != null)
                    return AsteroidAlert(faction, asteroid, now, dedupeKey: unique);
                return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
                    "Asteroid on approach",
                    "Our tracking stations report a rock on a close approach. (No asteroid is known in this system, so there is nothing to focus.)",
                    now, dedupeKey: unique);
            }
            default:
                return FactionComms.PostFromAdministrator(faction, CommsCategory.Event,
                    "Administrator's briefing",
                    $"Production at {HomeColonyName(faction)} is on schedule and the stockpiles are holding. "
                    + "I will let you know when the industry queue runs short.",
                    now, dedupeKey: unique);
        }
    }

    static string YearsLeft(DoomsdayAsteroidDB doom, DateTime now)
    {
        double years = (doom.PredictedImpactDate - now).TotalDays / 365.25;
        return years >= 2 ? $"{years:N0} years" : years >= 1 ? "a little over a year" : $"{Math.Max(0, (doom.PredictedImpactDate - now).TotalDays):N0} days";
    }

    static string HomeColonyName(Entity faction)
    {
        if (faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.Colonies.FirstOrDefault(c => c.IsValid) is { } colony)
            return colony.GetName(faction.Id);
        return "our colony";
    }

    // The first asteroid in the home colony's system, for the preview.
    static Entity? SomeAsteroid(Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;
        var colony = info.Colonies.FirstOrDefault(c => c.IsValid);
        if (colony?.Manager == null)
            return null;
        return colony.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .FirstOrDefault(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Asteroid);
    }
}
