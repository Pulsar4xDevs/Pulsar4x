using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;

namespace GameEngine.Engine.Orders;

/// <summary>
/// Holds goals for an entity (ship, commander, fleet, etc.)
/// </summary>
public class GoalsDB : BaseDataBlob
{
    // Immutable base weights
    public static readonly IReadOnlyDictionary<GoalType, float> BaseWeights = new Dictionary<GoalType, float>
    {
        [GoalType.StayAlive]        = 1.0f,
        [GoalType.DontRunOutOfFuel] = 0.9f,
        [GoalType.MakeProfit]       = 0.7f,
        [GoalType.HelpOwn]          = 0.8f,
        [GoalType.HelpAllied]       = 0.75f,
        [GoalType.HelpFrendly]      = 0.74f,
        [GoalType.HelpNeutral]      = 0.73f,
        [GoalType.ExploreJP]        = 0.5f,
        [GoalType.SurveySystem]     = 0.5f,
        [GoalType.ServeyBodies]     = 0.5f,
        [GoalType.ScanAnomalies]    = 0.5f,
        [GoalType.Mine]             = 0.5f,
        [GoalType.Colonise]         = 0.5f,
        [GoalType.ListeningPost]    = 0.5f,
        [GoalType.Freighter]        = 0.5f,
        [GoalType.Trade]            = 0.5f,
        [GoalType.Passengers]       = 0.5f,
        [GoalType.RunMarket]        = 0.5f,
        [GoalType.Scout]            = 0.5f,
        [GoalType.Patrol]           = 0.5f,
        [GoalType.Attack]           = 0.5f,
        [GoalType.Defend]           = 0.5f,
        [GoalType.Intercept]        = 0.5f,
        [GoalType.Blockade]         = 0.5f,
        [GoalType.Stealth]           = 0.0f,
    };

    // The order itself. The modifier dictionaries below are worked out by the agent and are not saved.
    public Goal? ActiveGoal { get; set; }
    public Goal? GivenGoal { get; set; }

    /// <summary>Most entries one ship or fleet keeps.</summary>
    public const int MaxMemories = 12;

    /// <summary>What went wrong or well lately. Null until something is remembered.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public MemoryBook? Memory { get; set; }

    public MemoryEntry Remember(MemoryKind kind, DateTime now, int subjectId, int otherId = -1, string text = "")
        => (Memory ??= new MemoryBook()).Remember(kind, now, MaxMemories, subjectId, otherId, text);

    /// <summary>
    /// The "Captain's initiative" switch: an idle ship under a captain picks its own work. Off for player ships until they
    /// turn it on; a faction brain turns it on for its own.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool CaptainsInitiative { get; set; }

    /// <summary>How many decisions in a row each type had an offer and lost. Cleared when it is chosen.</summary>
    [JsonProperty]
    public Dictionary<GoalType, int> PassedOver { get; private set; } = new();

    [JsonIgnore]
    public Dictionary<GoalType, float> PersonalityModifiers { get; } = new();
    [JsonIgnore]
    public Dictionary<GoalType, float> CapabilityModifiers { get; } = new();   // -1 = impossible
    [JsonIgnore]
    public Dictionary<GoalType, float> OrdersModifiers { get; } = new();       // from superior

    [JsonIgnore]
    public Dictionary<GoalType, Goal> EffectiveGoals { get; } = new();

    /// <summary>Agent passes over this unit since it was made or loaded. A measure of polling: nothing reads it to decide.</summary>
    [JsonIgnore]
    internal int AgentPasses;

    /// <summary>What the last OrdersChanged from the agent showed. Null: somebody else published since, or nobody has.</summary>
    [JsonIgnore]
    internal OrdersMark? Published;

    /// <summary>Counts goals handed to subordinates, so a pass that hands one down shows as a change.</summary>
    [JsonIgnore]
    internal int HandedDown;

    /// <summary>What <see cref="EffectiveGoals"/> was last worked out from (<see cref="GoalWeighting.Recalculate"/>).</summary>
    [JsonIgnore]
    internal WeightInputs? WeighedFrom;

    public override object Clone()
    {
        // Shallow copy of the concrete goals is enough for now; the modifier
        // dictionaries are worked out again on the copy's first pass.
        return new GoalsDB
        {
            ActiveGoal = ActiveGoal,
            GivenGoal = GivenGoal,
            Memory = Memory?.Clone(),
            CaptainsInitiative = CaptainsInitiative,
            PassedOver = new Dictionary<GoalType, int>(PassedOver),
        };
    }
}

public enum GoalType
{
    StayAlive,
    DontRunOutOfFuel,
    MakeProfit,
    HelpOwn,
    HelpAllied,
    HelpFrendly,
    HelpNeutral,

    // Explorative
    ExploreJP,
    SurveySystem,
    ServeyBodies,
    ScanAnomalies,

    // Exploitative
    Mine,
    Colonise,
    ListeningPost,
    Freighter,
    Trade,

    // Military
    Scout,
    Patrol,
    Attack,
    Defend,
    Intercept,
    Blockade,
    Stealth,

    // Generic
    MoveTo,
    RefuelAt,
    RearmAt,
    RepairAt,

    // Colony logistics office. Appended so existing saved enum values stay put.
    RunMarket,

    // Fleet parcel of the one-ship trade and freight goals. Appended so saved values stay put.
    FleetTrade,
    FleetFreighter,

    // One colony handing RunMarket to offices its bridge can see. Appended so saved values stay put.
    SupplyLocal,

    // Standing colony job: list warehouse stock. Appended so saved values stay put.
    OfferStock,

    // One refining batch, called by Offer stock. Appended so saved values stay put.
    RunIndustry,

    // Ship mines surveyed asteroids and hauls the ore home. Appended so saved values stay put.
    MineAsteroids,

    // Fleet jobs that stay active and hand the next child. Appended so saved values stay put.
    SurveyStanding,
    MineStanding,

    // Ship buys methalox at a listed ask. Appended so saved values stay put.
    BuyFuel,

    // One trip of this faction's own warehouse goods. Appended so saved values stay put.
    MoveGoods,
    FleetMoveGoods,

    // One ship carries finished crates to another colony and mounts them there. Appended so saved values stay put.
    BootstrapColony,

    // The fleet order behind BootstrapColony: hands crates to its ships, sub-fleets included, over as many trips as it takes.
    FleetBootstrap,

    // One ship carries a sealed shipment from its source colony to its destination. Appended so saved values stay put.
    DeliverShipment,

    // The fleet order behind DeliverShipment: hands whole lines of the package to free cargo ships. Appended so saved values stay put.
    FleetDeliverShipment,

    // Colony administrator keeps its admin-set warehouse rules up to date (warehouse phase 2, E5). Run by Offer
    // stock, like RunIndustry. Appended so saved values stay put.
    ManageWarehouse,

    // Hub-and-spoke logistics (docs/plans/bridge-levels-review.md): a Flag Bridge fleet freights between a hub colony
    // (SourceEntityId) and every own colony in its trade reach. Appended so saved values stay put.
    FleetHubAndSpoke,

    // Passengers and migration goal (20 Dec 2026): one ship carries waiting colonists, free-roaming inside its reach or on a
    // fixed SourceEntityId -> DestEntityId route (Goal.FixedPassengerRoute), and is paid a fare a head. Appended so saved values stay put.
    Passengers,

    // The fleet order behind Passengers: hands passenger runs to its ships with berths. Appended so saved values stay put.
    FleetPassengers,
}

public enum MoveGoodsLeg
{
    Load,
    Unload,
}

public class MoveGoodsLine
{
    public int ItemId;
    public long Requested;
    public long Loaded;
    /// <summary>Units handed to the destination. The rest of <see cref="Loaded"/> stays aboard.</summary>
    public long Delivered;
    /// <summary>
    /// Cargo drop pods 1219: the goods went aboard packed in drop pods (<see cref="Pulsar4X.Storage.PackedCargo"/>). The counts stay in
    /// the goods' units; the ship holds them as packs.
    /// </summary>
    public bool Packed;
}

/// <summary>What the player asked a bootstrap ship to carry: this many crates of one component design.</summary>
public class BootstrapCrateLine
{
    public string DesignId = "";
    public int Count;
}

public class Goal
{
    /// <summary>Stable id so spawned actions / child goals can reference this one.</summary>
    public string Id = Guid.NewGuid().ToString();
    /// <summary>Id of the goal (one level up) that produced this one ("" if top-level).</summary>
    public string ParentGoalId = "";
    public GoalType Type;
    public int TargetEntityID = -1;
    /// <summary>Move to. Arrival periapsis in metres. 0 is the low circular orbit.</summary>
    public double ArrivalPeriapsis;
    /// <summary>Move to. Arrival apoapsis in metres. 0 with a periapsis is circular.</summary>
    public double ArrivalApoapsis;
    /// <summary>Trade and freight cargo id. Empty until a planner commits a route.</summary>
    public string CargoId = "";
    /// <summary>Move goods. Empty for every other goal.</summary>
    public List<MoveGoodsLine> MoveGoodsLines = new();
    /// <summary>Move goods. Load, then Unload. Other goals leave this at Load.</summary>
    public MoveGoodsLeg MoveGoodsLeg = MoveGoodsLeg.Load;
    /// <summary>The unload transfer was handed off. The next wake completes the trip.</summary>
    public bool MoveGoodsUnloaded;
    /// <summary>Move goods. Cargo drop pods 1219: the load packs the goods in drop pods, so they can be dropped onto a colony with no Spaceport.</summary>
    public bool PackInDropPods;
    /// <summary>Bootstrap colony. The crates the player asked for. Empty for every other goal.</summary>
    public List<BootstrapCrateLine> BootstrapCrates = new();
    /// <summary>Bootstrap colony. Instance ids picked on the first plan, so later plans count only these.</summary>
    public List<int> BootstrapCrateIds = new();
    /// <summary>
    /// Fleet bootstrap. The sealed packages (shipment unique ids) the order built at its source, crates
    /// first and then the resources. A bootstrap trip goal names its one package in <see cref="CargoId"/>.
    /// </summary>
    public List<string> BootstrapPackageIds = new();
    /// <summary>
    /// Fleet bootstrap. The infrastructure design the order uses, set at order build: the player's pick, or the best fit
    /// for the destination. Empty when the list has no infrastructure.
    /// </summary>
    public string BootstrapInfrastructureId = "";
    /// <summary>
    /// Fleet bootstrap. Site-only facilities the player wants built at the destination, by design. The fleet
    /// seals the resources these cost (design cost x count) into the packages at order build. Never shipped as crates.
    /// </summary>
    public List<BootstrapCrateLine> BootstrapSiteBuilds = new();
    /// <summary>Where to buy, or the freight source. -1 until a route is committed.</summary>
    public int SourceEntityId = -1;
    /// <summary>Where to sell, or the freight destination. -1 until a route is committed.</summary>
    public int DestEntityId = -1;
    /// <summary>
    /// Passengers. The player fixed <see cref="SourceEntityId"/> and <see cref="DestEntityId"/>: a standing shuttle that carries whoever
    /// is waiting there and waits when nobody is. False is free-roaming: the ship picks the best waiting route each trip.
    /// </summary>
    public bool FixedPassengerRoute;
    /// <summary>Fleet load cap for one child trip. 0 means the ship decides the size.</summary>
    public long UnitShare = 0;
    /// <summary>Colony supply. Run hands out markets. Balance and Stockpile also edit policy.</summary>
    public SupplyMode SupplyMode = SupplyMode.Run;
    public float Weight = 0.5f;
    public string Name = "";
    public GoalStatus Status = GoalStatus.Planning;
    public string Message = "";
    /// <summary>Why the goal failed, for the memory. Set by the agent beside <see cref="Message"/>.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public FailCause FailCause;
    /// <summary>
    /// Fleet survey. Body id to the ships that failed there under this order, so the fleet tries another ship, or skips
    /// the body and says so. Null until a ship fails.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public Dictionary<int, List<int>>? FailedAt;
    /// <summary>
    /// System survey. The hostile contacts that were in the system when the order was given. Only others are unexpected, so
    /// giving the order again accepts the ones that are there. Null until the order starts.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public List<int>? KnownContacts;
    /// <summary>System survey. The bodies a warship has looked over and found clear, so an exposed surveyor may go there.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public List<int>? Swept;
    /// <summary>Scout. The bodies to pass after <see cref="TargetEntityID"/>, in order. Shrinks as they become the target.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public List<int>? SweepRoute;
    /// <summary>
    /// The ship's captain chose this job (<see cref="GoalsDB.CaptainsInitiative"/>). It is one trip, and any order replaces it.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool SelfChosen;
    /// <summary>Why the unit chose this job itself. Null for a goal it was given.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public GoalChoice? Choice;
    /// <summary>
    /// A fleet's hand-down that replaces the share of the same order the ship holds now (an escort sent to another ship, a
    /// surveyor called back). The old share stops at once, except a warp that is already up.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Recall;
    /// <summary>The player cancelled this order. The agent does not plan it again.</summary>
    public bool PlayerCancelled;
    /// <summary>The entity that handed this goal down. -1 when the player gave it.</summary>
    public int IssuerEntityId = -1;
    /// <summary>Warp-brake bubbles for this goal. Set once when the sequence starts. An old save stays 0.</summary>
    public int BrakeSteps;

    /// <summary>Move to. Auto is <c>MovePlanner.Select</c>. An old save stays Auto.</summary>
    public MoveDriveChoice Mode = MoveDriveChoice.Auto;
    /// <summary>Move to. Newtonian departure. Warp leaves now and ignores this. An old save stays Best window.</summary>
    public DepartureTiming Timing = DepartureTiming.BestWindow;
    /// <summary>Move to. Only orbit is built. An old save stays Orbit.</summary>
    public ArrivalKind Arrival = ArrivalKind.Orbit;
    /// <summary>Move to. A porkchop cell the player picked. Dates stay at default when this is false.</summary>
    public bool HasPickedWindow;
    public DateTime PickedDepart;
    public DateTime PickedArrive;
    public double PickedDepartDx;
    public double PickedDepartDy;
    public double PickedDepartDz;
    public double PickedArriveDx;
    public double PickedArriveDy;
    public double PickedArriveDz;
    
    public Goal(GoalType type)
    {
        Type = type;
        Name = Enum.GetName(typeof(GoalType), type);
    }
    
}

public enum GoalStatus
{
    Planning,
    Active,
    Completed,
    Holding,
    Failing,
    Failed,
}