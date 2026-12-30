using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Comms;

/// <summary>
/// One officer comms message on a faction. The speaker's name, title and portrait are copied in when it is posted
/// (<see cref="CommsSpeakerResolver"/>), so it reads the same after that person changes post. Saved with the faction.
/// </summary>
public class CommsMessage
{
    [JsonProperty] public int Id { get; internal set; }
    [JsonProperty] public DateTime PostedOn { get; internal set; }
    [JsonProperty] public CommsCategory Category { get; internal set; }
    [JsonProperty] public string Title { get; internal set; } = "";
    [JsonProperty] public string Body { get; internal set; } = "";

    [JsonProperty] public CommsSpeakerRole SpeakerRole { get; internal set; }
    /// <summary>The person who speaks, or -1 when an office speaks because the post is empty.</summary>
    [JsonProperty] public int SpeakerEntityId { get; internal set; } = -1;
    [JsonProperty] public string SpeakerName { get; internal set; } = "";
    /// <summary>For example "Administrator of Earth" or "Captain, Agatha King".</summary>
    [JsonProperty] public string SpeakerTitle { get; internal set; } = "";
    /// <summary>0 when an office speaks.</summary>
    [JsonProperty] public int PortraitSeed { get; internal set; }
    [JsonProperty] public string PortraitRole { get; internal set; } = PortraitRoles.Civilian;
    [JsonProperty] public string PortraitSpecies { get; internal set; } = Pulsar4X.People.Portraits.DefaultPack;

    /// <summary>The entity the player can jump to, or -1.</summary>
    [JsonProperty] public int FocusEntityId { get; internal set; } = -1;
    [JsonProperty] public string? TutorialStepId { get; internal set; }
    [JsonProperty] public string? ActionHint { get; internal set; }

    /// <summary>A message posted with a key already on the faction is not posted again.</summary>
    [JsonProperty] public string? DedupeKey { get; internal set; }

    /// <summary>
    /// The client lists the message under NEEDS YOU until it is acknowledged (a colony administrator's storage warning).
    /// </summary>
    [JsonProperty] public bool NeedsYou { get; internal set; }

    [JsonProperty] public bool Read { get; internal set; }
    [JsonProperty] public bool Dismissed { get; internal set; }

    public CommsMessage() { }

    public CommsMessage(CommsMessage other)
    {
        Id = other.Id;
        PostedOn = other.PostedOn;
        Category = other.Category;
        Title = other.Title;
        Body = other.Body;
        SpeakerRole = other.SpeakerRole;
        SpeakerEntityId = other.SpeakerEntityId;
        SpeakerName = other.SpeakerName;
        SpeakerTitle = other.SpeakerTitle;
        PortraitSeed = other.PortraitSeed;
        PortraitRole = other.PortraitRole;
        PortraitSpecies = other.PortraitSpecies;
        FocusEntityId = other.FocusEntityId;
        TutorialStepId = other.TutorialStepId;
        ActionHint = other.ActionHint;
        DedupeKey = other.DedupeKey;
        NeedsYou = other.NeedsYou;
        Read = other.Read;
        Dismissed = other.Dismissed;
    }
}

/// <summary>
/// A faction's officer comms: the messages its administrators and captains have sent the player, and where the
/// first-steps tutorial is. Added to the faction entity on first use (<see cref="FactionComms.Of"/>).
/// Post through <see cref="FactionComms"/>; the tutorial moves through <see cref="TutorialDirector"/>.
/// </summary>
public class FactionCommsDB : BaseDataBlob
{
    /// <summary>The most messages kept. Past it the oldest acknowledged messages go first.</summary>
    public const int MaxKept = 100;

    [JsonProperty] public List<CommsMessage> Messages { get; internal set; } = new();
    [JsonProperty] public int NextId { get; internal set; } = 1;

    [JsonProperty] public TutorialState TutorialState { get; internal set; } = TutorialState.NotStarted;
    /// <summary>Index into <see cref="TutorialDirector.Steps"/> of the running step.</summary>
    [JsonProperty] public int TutorialStepIndex { get; internal set; }
    /// <summary>When the running step was posted; a <see cref="TutorialTrigger.TimeAdvanced"/> step finishes once the clock passes it.</summary>
    [JsonProperty] public DateTime TutorialStepPostedOn { get; internal set; }
    /// <summary>
    /// The running step's engine trigger was already met when it was posted (the design step, when the faction already has
    /// a cargo design but no ship that carries). Such a step waits for Next, so its message does not flash past.
    /// </summary>
    [JsonProperty] public bool TutorialStepMetWhenPosted { get; internal set; }

    /// <summary>
    /// The one-off tutorial lessons something in play has asked for, by lesson id (<see cref="TutorialLessons"/>). A lesson
    /// with an entry is not asked for again, whatever became of it.
    /// </summary>
    [JsonProperty] public Dictionary<string, TutorialLessonRecord> Lessons { get; internal set; } = new(StringComparer.Ordinal);

    public FactionCommsDB() { }

    public FactionCommsDB(FactionCommsDB other)
    {
        Messages = other.Messages.Select(m => new CommsMessage(m)).ToList();
        NextId = other.NextId;
        TutorialState = other.TutorialState;
        TutorialStepIndex = other.TutorialStepIndex;
        TutorialStepPostedOn = other.TutorialStepPostedOn;
        TutorialStepMetWhenPosted = other.TutorialStepMetWhenPosted;
        Lessons = other.Lessons.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
    }

    public override object Clone() => new FactionCommsDB(this);

    public CommsMessage? Find(int id) => Messages.FirstOrDefault(m => m.Id == id);
}
