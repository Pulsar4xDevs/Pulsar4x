using System;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Comms;

/// <summary>
/// Ready-made event briefings for game systems to call. Nothing in the game calls these yet: they are the hook for an
/// asteroid event, a survey find and the like, and the dev-tools preview uses them.
/// </summary>
public static class CommsBriefings
{
    /// <summary>
    /// An administrator warns that <paramref name="asteroid"/> is heading for <paramref name="colony"/> (the home colony
    /// when null). Posted once per asteroid unless another <paramref name="dedupeKey"/> is given.
    /// </summary>
    public static CommsMessage AsteroidAlert(Entity faction, Entity asteroid, DateTime now, Entity? colony = null, string? dedupeKey = null)
    {
        string rock = asteroid.GetName(faction.Id);
        string home = colony?.GetName(faction.Id) ?? HomeColonyName(faction);
        return FactionComms.PostFromAdministrator(faction, CommsCategory.Alert,
            $"Asteroid on approach: {rock}",
            $"Our tracking stations have plotted {rock} on a course that brings it close to {home}. "
            + "The orbit is still being refined, but I want a ship out there to look at it before we decide anything. "
            + "The survey teams also report an odd reflection off its surface that does not match any rock we know.",
            now, colony, focus: asteroid, dedupeKey: dedupeKey ?? $"asteroid-alert:{asteroid.Id}");
    }

    /// <summary>The captain of <paramref name="ship"/> reports a find at <paramref name="body"/>. Posted once per ship, body and finding.</summary>
    public static CommsMessage SurveyDiscovery(Entity faction, Entity ship, Entity body, string finding, DateTime now)
    {
        string where = body.GetName(faction.Id);
        return FactionComms.PostFromCaptain(faction, CommsCategory.Discovery,
            $"Survey report: {where}",
            $"Survey complete at {where}. {finding} I recommend we follow it up.",
            now, ship, focus: body, dedupeKey: $"survey:{ship.Id}:{body.Id}:{finding}");
    }

    /// <summary>
    /// Dev tools: post one sample message so its look can be checked in game. Each call posts a new message.
    /// </summary>
    public static CommsMessage Preview(Entity faction, CommsPreviewKind kind, DateTime now)
    {
        string unique = $"preview:{Guid.NewGuid():N}";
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
            .FirstOrDefault(b => b.GetDataBlob<SystemBodyInfoDB>().BodyType == BodyType.Asteroid);
    }
}
