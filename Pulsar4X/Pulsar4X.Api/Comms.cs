namespace Pulsar4X.Api;

/// <summary>What kind of officer comms message this is. Tutorial and Alert messages open the comms window on arrival.</summary>
public enum CommsCategory
{
    Tutorial,
    Alert,
    Discovery,
    Event,
}

/// <summary>
/// Who is meant to say a message. The engine resolves the role to a real person of the faction when it posts
/// (the home colony's administrator, a ship's captain, a scientist), and falls back to an office name when the post is empty.
/// </summary>
public enum CommsSpeakerRole
{
    Administrator,
    Captain,
    ChiefScientist,
    System,
}

/// <summary>Where the faction is in the first-steps tutorial.</summary>
public enum TutorialState
{
    NotStarted,
    Running,
    Completed,
    Skipped,
}

/// <summary>
/// The ids of the one-off tutorial lessons: short lessons that something in play starts (the first fluid tanks warning),
/// apart from the first-steps tutorial. A lesson's message carries its id as <see cref="CommsMessageSnapshot.TutorialStepId"/>.
/// </summary>
public static class TutorialLessonIds
{
    public const string Prefix = "lesson:";

    /// <summary>The first fluid tanks storage warning: each tank holds one fluid. Opening the "Fluid tanks" list finishes it.</summary>
    public const string FluidTanks = Prefix + "fluid-tanks";

    public static bool IsLesson(string? id) => id != null && id.StartsWith(Prefix, StringComparison.Ordinal);
}

/// <summary>
/// What finishes a tutorial step besides its Next button. <see cref="TimeAdvanced"/> and the triggers marked so are checked
/// by the engine; <see cref="ColonyWindowOpened"/>, <see cref="FocusSelected"/> and <see cref="CameraPinned"/> are seen by the
/// client, which then sends <see cref="AdvanceTutorialCommand"/> for that step. A step whose engine-checked trigger is already
/// met when its turn comes is passed over without a message.
/// </summary>
public enum TutorialTrigger
{
    Acknowledge,
    ColonyWindowOpened,
    /// <summary>The step's focus entity is the selected one (its card is open).</summary>
    FocusSelected,
    TimeAdvanced,
    /// <summary>The map camera is pinned to the step's focus entity (Zoom to this or Pin).</summary>
    CameraPinned,
    /// <summary>The player clicked one of the step's final highlighted targets (<see cref="CommsSnapshot.TutorialTargets"/>).</summary>
    TargetClicked,
    /// <summary>
    /// The tutorial ship (or its fleet) has a geo-survey order on the home planet's moon: a captain's survey goal, or a plotted
    /// survey on an empty-chair ship. Checked by the engine.
    /// </summary>
    SurveyOrdered,
    /// <summary>The home colony has a job for the tutorial facility (a passive sensor). Checked by the engine.</summary>
    JobQueued,
    /// <summary>The home colony's industry seat is filled. Checked by the engine.</summary>
    IndustryHeadSeated,
    /// <summary>The home colony's warehouse Make target for the tutorial item (Plastic) is the level the step asks for. Checked by the engine.</summary>
    MakeTargetSet,
    /// <summary>The home colony's market seat is filled. Checked by the engine.</summary>
    MarketHeadSeated,
    /// <summary>The faction has the first survey level of the home planet's moon (enough to found a colony). Checked by the engine.</summary>
    SurveyFinished,
    /// <summary>The tutorial ship has a captain. Checked by the engine.</summary>
    CaptainSeated,
    /// <summary>The faction has a colony on the home planet's moon. Checked by the engine.</summary>
    ColonyFounded,
    /// <summary>One of the faction's ships has a Refuel order at the home colony. Checked by the engine.</summary>
    RefuelOrdered,
    /// <summary>The faction has a ship design with a cargo hold. Checked by the engine.</summary>
    CargoDesignSaved,
    /// <summary>One of the faction's ships has a cargo hold: a new one built, or a refit finished. Checked by the engine.</summary>
    CargoShipReady,
    /// <summary>The home colony has a job for a Prefab Warehouse, the stock design or one the player made. Checked by the engine.</summary>
    PrefabQueued,
    /// <summary>The faction has a Prefab Warehouse design of its own, besides the stock one. Checked by the engine.</summary>
    ColonyDesignSaved,
}

/// <summary>Which sample message <see cref="PostCommsPreviewCommand"/> posts (dev tools).</summary>
public enum CommsPreviewKind
{
    AdministratorBriefing,
    CaptainTransmission,
    AsteroidAlert,
}

/// <summary>
/// One officer comms message, display-ready. The speaker's name, title and portrait are taken when the message is posted,
/// so the message still reads the same if that person later changes post or leaves.
/// </summary>
public sealed record CommsMessageSnapshot(
    int Id,
    DateTime PostedOn,
    CommsCategory Category,
    string Title,
    string Body,
    CommsSpeakerRole SpeakerRole,
    string SpeakerName,
    string SpeakerTitle)
{
    /// <summary>The person who speaks, or -1 when no one holds the post (an office speaks instead).</summary>
    public int SpeakerEntityId { get; init; } = -1;

    /// <summary>The speaker's portrait seed; 0 when an office speaks (the client draws an empty frame).</summary>
    public int PortraitSeed { get; init; }

    /// <summary>One of <see cref="PortraitRoles"/>.</summary>
    public string PortraitRole { get; init; } = PortraitRoles.Civilian;

    public string PortraitSpecies { get; init; } = "human";

    /// <summary>The entity the Focus button jumps to, or null.</summary>
    public int? FocusEntityId { get; init; }

    /// <summary>The star system of <see cref="FocusEntityId"/>, or null when it is not in a system.</summary>
    public string? FocusSystemId { get; init; }

    /// <summary>The focus entity's name as this faction knows it.</summary>
    public string? FocusName { get; init; }

    /// <summary>The tutorial step this message belongs to, or null.</summary>
    public string? TutorialStepId { get; init; }

    /// <summary>A short "what to do" line, shown under the body. Null when there is none.</summary>
    public string? ActionHint { get; init; }

    /// <summary>Listed under NEEDS YOU until acknowledged; clicking it there opens this message.</summary>
    public bool NeedsYou { get; init; }

    public bool Read { get; init; }

    public bool Dismissed { get; init; }
}

/// <summary>The faction's comms: every kept message, oldest first, and the tutorial state.</summary>
public sealed record CommsSnapshot(
    IReadOnlyList<CommsMessageSnapshot> Messages,
    TutorialState TutorialState)
{
    public static readonly CommsSnapshot Empty = new(Array.Empty<CommsMessageSnapshot>(), TutorialState.NotStarted);

    /// <summary>The running step's id, or null when the tutorial is not running.</summary>
    public string? TutorialStepId { get; init; }

    /// <summary>What finishes the running step besides its Next button.</summary>
    public TutorialTrigger TutorialStepTrigger { get; init; }

    /// <summary>
    /// The UI the client outlines for the running step, or null: levels split by <c>&gt;</c> (each opens the next),
    /// alternatives split by <c>|</c>. The client outlines the deepest level it has drawn.
    /// </summary>
    public string? TutorialTargets { get; init; }

    /// <summary>1-based number of the running step, 0 when not running.</summary>
    public int TutorialStepNumber { get; init; }

    public int TutorialStepCount { get; init; }

    /// <summary>
    /// True when the tutorial has not started and the game is still in its first days, so the client may start it
    /// (a save loaded late in a game does not offer it).
    /// </summary>
    public bool TutorialOffered { get; init; }

    public int UnreadCount { get; init; }

    /// <summary>
    /// The running one-off lesson (<see cref="TutorialLessonIds"/>), or null. A lesson waits while the first-steps tutorial
    /// runs, so the two are not shown at once.
    /// </summary>
    public string? LessonId { get; init; }

    /// <summary>The UI the client outlines for the running lesson, as in <see cref="TutorialTargets"/>; reaching its last level finishes it.</summary>
    public string? LessonTargets { get; init; }
}
