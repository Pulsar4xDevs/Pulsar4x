using System;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;

namespace Pulsar4X.Comms;

/// <summary>
/// Posting officer comms messages to a faction. Any game system (the tutorial, an asteroid alert, a survey find,
/// first contact) posts in one call; the speaker is picked from the faction's real personnel by
/// <see cref="CommsSpeakerResolver"/>. The client sees the change on the next push (every clock advance, and after
/// every accepted command).
/// </summary>
public static class FactionComms
{
    /// <summary>The faction's comms, added on first use.</summary>
    public static FactionCommsDB Of(Entity faction)
    {
        if (faction.TryGetDataBlob<FactionCommsDB>(out var db))
            return db;
        db = new FactionCommsDB();
        faction.SetDataBlob(db);
        return db;
    }

    /// <summary>
    /// Post a message. <paramref name="about"/> picks the speaker (the colony whose administrator talks, the ship whose
    /// captain talks); <paramref name="focus"/> is what the Focus button jumps to. A message whose
    /// <paramref name="dedupeKey"/> is already on the faction is not posted again: the earlier one is returned.
    /// </summary>
    public static CommsMessage Post(
        Entity faction,
        CommsSpeakerRole role,
        CommsCategory category,
        string title,
        string body,
        DateTime now,
        Entity? about = null,
        Entity? focus = null,
        string? dedupeKey = null,
        string? tutorialStepId = null,
        string? actionHint = null)
    {
        var db = Of(faction);
        if (dedupeKey != null && db.Messages.FirstOrDefault(m => m.DedupeKey == dedupeKey) is { } earlier)
            return earlier;

        var speaker = CommsSpeakerResolver.Resolve(faction, role, about);
        var message = new CommsMessage
        {
            Id = db.NextId++,
            PostedOn = now,
            Category = category,
            Title = title,
            Body = body,
            SpeakerRole = role,
            SpeakerEntityId = speaker.EntityId,
            SpeakerName = speaker.Name,
            SpeakerTitle = speaker.Title,
            PortraitSeed = speaker.PortraitSeed,
            PortraitRole = speaker.PortraitRole,
            PortraitSpecies = speaker.PortraitSpecies,
            FocusEntityId = focus != null && focus.IsValid ? focus.Id : -1,
            TutorialStepId = tutorialStepId,
            ActionHint = actionHint,
            DedupeKey = dedupeKey,
        };
        db.Messages.Add(message);
        Trim(db);
        return message;
    }

    /// <summary>Post as the administrator of <paramref name="colony"/> (or of the home colony when null).</summary>
    public static CommsMessage PostFromAdministrator(Entity faction, CommsCategory category, string title, string body, DateTime now,
        Entity? colony = null, Entity? focus = null, string? dedupeKey = null)
        => Post(faction, CommsSpeakerRole.Administrator, category, title, body, now, colony, focus, dedupeKey);

    /// <summary>Post as the captain of <paramref name="ship"/> (or of a flagship when null). The ship is the focus unless another is given.</summary>
    public static CommsMessage PostFromCaptain(Entity faction, CommsCategory category, string title, string body, DateTime now,
        Entity? ship = null, Entity? focus = null, string? dedupeKey = null)
        => Post(faction, CommsSpeakerRole.Captain, category, title, body, now, ship, focus ?? ship, dedupeKey);

    /// <summary>Mark a message read. Null when done, else the reason.</summary>
    public static string? MarkRead(Entity faction, int messageId)
    {
        var message = Of(faction).Find(messageId);
        if (message == null)
            return $"No comms message {messageId}.";
        message.Read = true;
        return null;
    }

    /// <summary>Acknowledge a message: read, and off the pending list. It stays in the inbox. Null when done, else the reason.</summary>
    public static string? Dismiss(Entity faction, int messageId)
    {
        var message = Of(faction).Find(messageId);
        if (message == null)
            return $"No comms message {messageId}.";
        message.Read = true;
        message.Dismissed = true;
        return null;
    }

    // Oldest acknowledged messages go first; pending ones are kept even past the cap.
    static void Trim(FactionCommsDB db)
    {
        while (db.Messages.Count > FactionCommsDB.MaxKept)
        {
            int oldest = db.Messages.FindIndex(m => m.Dismissed);
            if (oldest < 0)
                return;
            db.Messages.RemoveAt(oldest);
        }
    }
}
