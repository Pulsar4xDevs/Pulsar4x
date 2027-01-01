namespace Pulsar4X.Api;

/// <summary>
/// A serializable intent issued by a client to act on an entity. The server translates each
/// command into the engine's internal order (<c>EntityCommand</c>) and validates faction
/// ownership before executing. New command types are added as the write surface is ported.
/// </summary>
public abstract record GameCommand(int TargetEntityId);

/// <summary>The server's acknowledgement of a submitted command (not its eventual game effect).</summary>
public sealed record CommandResult(bool Accepted, string? CommandId = null, string? RejectionReason = null)
{
    public static CommandResult Ok(string commandId) => new(true, commandId);
    public static CommandResult Reject(string reason) => new(false, null, reason);
}

// --------------------------------------------------------------------------------------------
// Commands carry only the intent — the server supplies faction/timestamps. TargetEntityId is the
// commanded (ownership-checked) entity; secondary targets travel as extra fields the server
// resolves. The full ~45-command write surface is ported incrementally.
// --------------------------------------------------------------------------------------------

public sealed record RenameCommand(int TargetEntityId, string NewName) : GameCommand(TargetEntityId);

/// <summary>
/// Set how the commanded faction treats <see cref="OtherFactionId"/>. Targets the faction entity.
/// Writes only that faction's stance table.
/// </summary>
public sealed record SetFactionStanceCommand(int TargetEntityId, int OtherFactionId, FactionStance Stance)
    : GameCommand(TargetEntityId);

/// <summary>
/// Turn one grant on or off toward <see cref="OtherFactionId"/>. Targets the faction entity.
/// Writes only that faction's grant table. <see cref="Grant"/> is a single flag.
/// </summary>
public sealed record SetFactionGrantCommand(int TargetEntityId, int OtherFactionId, FactionGrants Grant, bool Enabled)
    : GameCommand(TargetEntityId);

/// <summary>
/// Set whether the commanded faction's game log pauses the clock when an event of
/// <see cref="EventType"/> is recorded. Targets the faction entity. <see cref="EventType"/> is
/// the engine event-type name (for example <c>ResearchCompleted</c>).
/// </summary>
public sealed record SetEventHaltCommand(int TargetEntityId, string EventType, bool Halt)
    : GameCommand(TargetEntityId);

/// <summary>
/// Set whether a new contact with <see cref="Trait"/> (one flag) also pauses the clock, when <c>ContactGained</c> does.
/// A contact with both traits pauses only when both are on. Targets the faction entity.
/// </summary>
public sealed record SetContactPauseCommand(int TargetEntityId, ContactTraits Trait, bool Pause)
    : GameCommand(TargetEntityId);

/// <summary>
/// The commanded faction's own name for a system it knows (others keep theirs). Targets the faction entity. A null or
/// blank <see cref="Name"/> keeps the current name. Either way it answers that system's naming prompt
/// (<see cref="FactionSnapshot.SystemsToName"/>). Used for the prompt and for renaming from the galaxy view.
/// </summary>
public sealed record NameSystemCommand(int TargetEntityId, string SystemId, string? Name)
    : GameCommand(TargetEntityId)
{
    /// <summary>The longest system name the server accepts (as the rename box).</summary>
    public const int MaxNameLength = 64;
}

/// <summary>
/// Track a ship contact (or its ghost), or stop: a tracked one logs <c>TrackedContactAlert</c> when it changes course, warps,
/// is found off its predicted track or is lost. Targets the faction entity.
/// </summary>
public sealed record SetContactTrackCommand(int TargetEntityId, int ContactEntityId, bool Tracked)
    : GameCommand(TargetEntityId);

/// <summary>
/// Alert when a tracked contact comes within <see cref="Range_m"/> of <see cref="RangeTargetId"/> (a colony, body or ship in its
/// system). One trigger each contact; a range of 0 clears it. Targets the faction entity.
/// </summary>
public sealed record SetContactRangeAlertCommand(int TargetEntityId, int ContactEntityId, int RangeTargetId, double Range_m)
    : GameCommand(TargetEntityId);

/// <summary>Mark one officer comms message read. Targets the faction entity.</summary>
public sealed record MarkCommsReadCommand(int TargetEntityId, int MessageId) : GameCommand(TargetEntityId);

/// <summary>Acknowledge one officer comms message: it is read and leaves the pending list (it stays in the inbox). Targets the faction entity.</summary>
public sealed record DismissCommsCommand(int TargetEntityId, int MessageId) : GameCommand(TargetEntityId);

/// <summary>Start the first-steps tutorial. Rejected when it has already started, finished or been skipped. Targets the faction entity.</summary>
public sealed record StartTutorialCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>
/// Finish the running tutorial step and post the next. <see cref="StepId"/> must be the running step, so a second
/// click or a late client check does not skip a step. Targets the faction entity.
/// </summary>
public sealed record AdvanceTutorialCommand(int TargetEntityId, string StepId) : GameCommand(TargetEntityId);

/// <summary>Stop the tutorial for good and put away its messages. Targets the faction entity.</summary>
public sealed record SkipTutorialCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>
/// The player did what the running tutorial lesson (<see cref="CommsSnapshot.LessonId"/>) asks: it is done for good.
/// Refused when that lesson is not the running one. Targets the faction entity.
/// </summary>
public sealed record FinishTutorialLessonCommand(int TargetEntityId, string LessonId) : GameCommand(TargetEntityId);

/// <summary>Stop one tutorial lesson for good and put away its message. The first-steps tutorial is left as it is. Targets the faction entity.</summary>
public sealed record SkipTutorialLessonCommand(int TargetEntityId, string LessonId) : GameCommand(TargetEntityId);

/// <summary>Dev tools: post a sample officer message so its look can be checked in game. Targets the faction entity.</summary>
public sealed record PostCommsPreviewCommand(int TargetEntityId, CommsPreviewKind Kind) : GameCommand(TargetEntityId);

/// <summary>
/// Set one cargo row of a colony's market policy. Targets the colony.
/// The book is posted later by <see cref="RunMarketCommand"/>.
/// </summary>
public sealed record SetMarketPolicyCommand(
    int TargetEntityId,
    string CargoId,
    long Min,
    long Max,
    bool AutoProduce,
    decimal Ask,
    decimal Bid) : GameCommand(TargetEntityId);

/// <summary>Remove one cargo row from a colony's market policy. Targets the colony.</summary>
public sealed record ClearMarketPolicyCommand(int TargetEntityId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>Tell a colony to keep its market book posted. Targets the colony.</summary>
public sealed record RunMarketCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>How a colony supply order treats the offices its command bridge can see.</summary>
public enum SupplyMode
{
    Run,
    Balance,
    Stockpile,
}

/// <summary>Hand market work to owned colonies around this one. Targets the colony.</summary>
public sealed record SupplyLocalCommand(int TargetEntityId, SupplyMode Mode) : GameCommand(TargetEntityId);

/// <summary>Tell one cargo ship to buy in this system and sell where the bid covers the trip. Targets the ship.</summary>
public sealed record TradeCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>Tell one cargo ship to haul a posted good between this faction's colonies. Targets the ship.</summary>
public sealed record FreighterCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>
/// Captain's initiative: with it on, a captained ship that is idle picks its own work (haul, trade, passengers, survey nearby,
/// refuel), one job at a time, until an order replaces it. Targets the ship. Off for a new ship.
/// </summary>
public sealed record SetCaptainsInitiativeCommand(int TargetEntityId, bool Enabled) : GameCommand(TargetEntityId);

/// <summary>
/// Tell one ship with Passenger Quarters to carry waiting colonists for fares. Targets the ship. With <see cref="SourceId"/> and
/// <see cref="DestId"/> both set it is a standing shuttle between those two colonies; with both -1 the ship picks the best
/// waiting route inside its reach each trip. Both ends must sit inside its logistics reach.
/// </summary>
public sealed record PassengersCommand(int TargetEntityId, int SourceId = -1, int DestId = -1) : GameCommand(TargetEntityId);

/// <summary>
/// Hand passenger runs to a fleet's ships with Passenger Quarters. Targets the fleet. Route as <see cref="PassengersCommand"/>:
/// both -1 is free-roaming inside the fleet's reach.
/// </summary>
public sealed record FleetPassengersCommand(int TargetEntityId, int SourceId = -1, int DestId = -1) : GameCommand(TargetEntityId);

/// <summary>
/// Raise an army at full strength at a colony, which pays for it (<see cref="GroundRaisingView"/>); it is ready when it has mustered. Targets
/// the colony.
/// </summary>
/// <param name="Groups">How many of each group design, by its id (<see cref="GroundGroupDesignView.Id"/>).</param>
public sealed record RaiseArmyCommand(int TargetEntityId, string Name, System.Collections.Generic.IReadOnlyDictionary<string, int> Groups, GroundPosture Posture) : GameCommand(TargetEntityId)
{
    /// <summary>And how many of each formation, by its id (<see cref="GroundFormationView.Id"/>), with all that is in it.</summary>
    public System.Collections.Generic.IReadOnlyDictionary<string, int> Formations { get; init; } = new System.Collections.Generic.Dictionary<string, int>();

    /// <summary>
    /// An army of the faction that stands at the colony and gets the groups (<see cref="GroundArmyView.TakesGroupsAtId"/>), or -1 for a new army. They cost the same and muster as long, and join it when they are
    /// ready; name and posture do not count then.
    /// </summary>
    public int ForArmyId { get; init; } = -1;
}

/// <summary>
/// Raise a group of aircraft at a colony with an airfield, which pays for it as for an army. Targets the colony. The command id of the result
/// is its number there (<see cref="GroundAirGroupView.Number"/>).
/// </summary>
/// <param name="GroupDesignId">A group of nothing but aircraft (<see cref="GroundGroupDesignView.Flies"/>).</param>
public sealed record RaiseAirGroupCommand(int TargetEntityId, string Name, string GroupDesignId) : GameCommand(TargetEntityId);

/// <summary>Send an air group to stay at the airfield of another colony on the same body. Targets the colony it is at.</summary>
public sealed record MoveAirGroupCommand(int TargetEntityId, int Number, int ToColonyId) : GameCommand(TargetEntityId);

/// <summary>Whether an air group flies to the battles in its reach, or stays at its base. Targets the colony it is at.</summary>
public sealed record SetAirGroupStandbyCommand(int TargetEntityId, int Number, bool StandsBy) : GameCommand(TargetEntityId);

/// <summary>
/// Save a design of a soldier or vehicle, and, when it names a number of members, a group of so many of it. Targets the faction. The command
/// id of the result is that of the design (<see cref="GroundDesignView.Id"/>), and of the group (<see cref="GroundGroupDesignView.Id"/>).
/// </summary>
public sealed record SaveGroundDesignCommand(int TargetEntityId, GroundDesignSpec Design) : GameCommand(TargetEntityId);

/// <summary>
/// Save a weapon that was made from a template, with its rounds and their ammunition. It is never changed again. Targets the faction. The
/// command id of the result is the weapon's (<see cref="GroundComponentView.Id"/>).
/// </summary>
public sealed record SaveGroundKitCommand(int TargetEntityId, GroundKitSpec Kit) : GameCommand(TargetEntityId);

/// <summary>
/// Delete a unit design of the faction's own, with the group that was saved with it: no list offers them any more. Armies, groups and battles
/// that have it keep it. Targets the faction.
/// </summary>
public sealed record DeleteGroundDesignCommand(int TargetEntityId, string DesignId) : GameCommand(TargetEntityId);

/// <summary>
/// Delete a weapon, with its ammunition, or an engine that the faction designed: no list offers it any more. Unit designs that have it keep
/// it. Targets the faction.
/// </summary>
public sealed record DeleteGroundKitDesignCommand(int TargetEntityId, string KitId) : GameCommand(TargetEntityId);

/// <summary>
/// Mark a unit design of the faction's own obsolete, with the group that was saved with it, or take it back into use: no more of the group is raised, and lists can
/// hide it. Unlike a deleted one it stays in the profile library. Targets the faction.
/// </summary>
public sealed record SetGroundDesignObsoleteCommand(int TargetEntityId, string DesignId, bool Obsolete) : GameCommand(TargetEntityId);

/// <summary>The same for a weapon or an engine that the faction designed. Unit designs that have it are raised as before. Targets the faction.</summary>
public sealed record SetGroundKitDesignObsoleteCommand(int TargetEntityId, string KitId, bool Obsolete) : GameCommand(TargetEntityId);

/// <summary>The same for a group of the faction's own. Formations that have it are raised as before. Targets the faction.</summary>
public sealed record SetGroundGroupObsoleteCommand(int TargetEntityId, string GroupId, bool Obsolete) : GameCommand(TargetEntityId);

/// <summary>Save a group of unit designs, new or changed. Armies that were raised with it stay as they are. Targets the faction. The command id of the result is the group's.</summary>
public sealed record SaveGroundGroupCommand(int TargetEntityId, GroundGroupSpec Group) : GameCommand(TargetEntityId);

/// <summary>Save a formation of groups and other formations, new or changed; none may hold itself. Targets the faction. The command id of the result is the formation's.</summary>
public sealed record SaveGroundFormationCommand(int TargetEntityId, GroundFormationSpec Formation) : GameCommand(TargetEntityId);

/// <summary>Forget a group or a formation of the faction's own that nothing uses. Targets the faction.</summary>
/// <param name="Id">Of a <see cref="GroundGroupDesignView"/> or a <see cref="GroundFormationView"/>.</param>
public sealed record DeleteGroundFormationCommand(int TargetEntityId, string Id) : GameCommand(TargetEntityId);

/// <summary>
/// Send an army to a colony on its body, one's own or another's. Where only the sea leads there, a free flotilla of its faction with room for it
/// fetches it and takes it across. Targets the army.
/// </summary>
public sealed record MarchArmyCommand(int TargetEntityId, int ColonyId) : GameCommand(TargetEntityId);

/// <summary>Tell an army what to do. In a battle it counts from the next clash on. Targets the army.</summary>
public sealed record SetArmyPostureCommand(int TargetEntityId, GroundPosture Posture) : GameCommand(TargetEntityId);

/// <summary>
/// "Reinforce": an army marches over land to another one of its faction on the same body and becomes part of it, which keeps its name and posture. It goes after that when it moves, and stops when it is
/// gone. An order to march or a posture calls it off. Targets the army that marches.
/// </summary>
public sealed record ReinforceArmyCommand(int TargetEntityId, int ArmyId) : GameCommand(TargetEntityId);

/// <summary>Disband an army that is not in combat, returning surviving soldiers to its home colony. Targets the army.</summary>
public sealed record DisbandArmyCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>"Support Ground Battle": the guns and ground attack missiles of a ship or a fleet fire on the enemy in a battle whenever they pass over. With -1 they stop. Targets the ship or fleet.</summary>
public sealed record SupportGroundBattleCommand(int TargetEntityId, int BattleId) : GameCommand(TargetEntityId)
{
    /// <summary>What the missiles are aimed at. Guns always fire at the ground that the enemy stands on.</summary>
    public AttackProfile Profile { get; init; }
}

/// <summary>"Board Ship": the troops of a ship go across to a hostile one that is near and fight for it. Targets the ship they are on.</summary>
public sealed record BoardShipCommand(int TargetEntityId, int ShipId) : GameCommand(TargetEntityId);

/// <summary>"Embark": an army goes aboard a ship of its faction that orbits the body it stands on. Targets the ship.</summary>
public sealed record EmbarkArmyCommand(int TargetEntityId, int ArmyId) : GameCommand(TargetEntityId);

/// <summary>An army goes aboard a flotilla of its faction on the same body, at once or where the two meet at a shore, and stays there until it has orders. Targets the army.</summary>
/// <param name="FlotillaId">Of <see cref="GroundArmyView.Flotillas"/>.</param>
public sealed record BoardFlotillaCommand(int TargetEntityId, int FlotillaId) : GameCommand(TargetEntityId);

/// <summary>An army goes ashore from its flotilla, or waits for it no longer, which frees the flotilla. Targets the army.</summary>
public sealed record LeaveFlotillaCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>"Land": landers bring all troops of a ship down to a quiet place on the body it orbits. Targets the ship.</summary>
public sealed record LandTroopsCommand(int TargetEntityId, double LatitudeDeg, double LongitudeDeg) : GameCommand(TargetEntityId);

/// <summary>"Drop Pods": all troops of a ship drop on a place on the body it orbits, the enemy's or not, and attack. Targets the ship.</summary>
public sealed record DropPodAssaultCommand(int TargetEntityId, double LatitudeDeg, double LongitudeDeg) : GameCommand(TargetEntityId);

/// <summary>Parcel trade pairs across a fleet. Targets the fleet. <see cref="BodyId"/> is the anchor body.</summary>
public sealed record FleetTradeCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

/// <summary>Parcel owned hauls across a fleet. Targets the fleet. <see cref="BodyId"/> is the anchor body.</summary>
public sealed record FleetFreighterCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

/// <summary>Split one owned haul across a fleet. Targets the fleet. The two colonies do not grow with command span.</summary>
public sealed record FleetHaulContractCommand(int TargetEntityId, int SourceId, int DestId, string CargoId)
    : GameCommand(TargetEntityId);

/// <summary>One trip. A captained ship carries these warehouse piles between two owned colonies.</summary>
public sealed record MoveGoodsCommand(
    int TargetEntityId,
    int SourceId,
    int DestId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// Cargo drop pods 1219: the load at the source colony packs the goods into expendable drop pods (<see cref="DropPodPacking"/>), so
    /// they can be dropped onto a colony with no Spaceport and unpack there. Items that cannot be packed (<see cref="CargoItemView.CanPack"/>)
    /// go as they are. Whole packs only, rounded up within what is there.
    /// </summary>
    public bool PackInDropPods { get; init; }
}

/// <summary>
/// Multi-faction phase 2: move warehouse piles from the targeted colony to another of the faction's colonies on the
/// same body, at once and for free (no ship). Rejected when the two colonies are on different bodies.
/// </summary>
public sealed record MoveGoodsSameBodyCommand(
    int TargetEntityId,
    int DestId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId);
/// <summary>
/// Multi-faction phase 5: contract staff (commuters) from the bloc that owns <paramref name="BlocColonyId"/>, on the
/// same body. A positive count hires (no fee; within the bloc's labour pool and the colony's open posts), a negative
/// count ends that many. Needs Friendly relations both ways.
/// </summary>
public sealed record ContractStaffCommand(int TargetEntityId, int BlocColonyId, long Count) : GameCommand(TargetEntityId);

/// <summary>Multi-faction phase 5: turn this many commuters from that bloc into residents ("Relocate to company"), 100 cr each, paid to the bloc.</summary>
public sealed record RelocateCommutersCommand(int TargetEntityId, int BlocColonyId, long Count) : GameCommand(TargetEntityId);

/// <summary>
/// Multi-faction phase 8: list (or delist) this colony's spare trained crew on its crew market. The colony keeps
/// <paramref name="Reserve"/> crew back; <paramref name="Ask"/> is the fee per crew (null or below the default fee uses the default).
/// </summary>
public sealed record ListCrewCommand(int TargetEntityId, bool Listed, long Reserve, decimal? Ask) : GameCommand(TargetEntityId);

/// <summary>
/// Multi-faction phase 8: buy <paramref name="Count"/> trained crew of a species from the listed colony
/// <paramref name="SellerColonyId"/> on the same body. The fee is charged now; the crew join this colony's pool at once.
/// </summary>
public sealed record BuyCrewCommand(int TargetEntityId, int SellerColonyId, int SpeciesId, long Count) : GameCommand(TargetEntityId);

/// <summary>
/// Discharges <paramref name="Count"/> idle trained crew from this colony's crew pool back into its civilian
/// population (each to their own species). -1 discharges the whole pool; a count above the pool discharges
/// the whole pool. Discharged crew leave the faction's payroll.
/// </summary>
public sealed record DischargeCrewCommand(int TargetEntityId, long Count) : GameCommand(TargetEntityId);

/// <summary>Dismisses one named leader (administrator, captain, scientist or lab technician, ground officer). Targets the
/// leader. Every seat and assignment they hold is vacated and they leave the faction's roster at once, with no severance.
/// They wait in the free-agent pool for two game years, where the player and friendly factions can hire them.</summary>
public sealed record DismissCommanderCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>Hires one free agent (a dismissed named leader) into the faction's service, unassigned. Targets the faction.</summary>
public sealed record HireFreeAgentCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>Multi-faction phase 5: the colony's wanted headcount; null resets it to Required. Lay-offs (contract staff first) apply at once, hiring ramps daily.</summary>
public sealed record SetStaffTargetCommand(int TargetEntityId, long? Target) : GameCommand(TargetEntityId);

/// <summary>
/// The colony's wage level: a multiple of the game's staff wage paid to its own staff and commuters. Clamped to 0..3 and
/// rounded to 0.1; 1 is the baseline. Higher costs more and raises satisfaction and migration pull; lower saves and lowers them.
/// </summary>
public sealed record SetColonyWageLevelCommand(int TargetEntityId, double WageLevel) : GameCommand(TargetEntityId);

/// <summary>
/// ADA-352: the launch fuel the colony's Spaceport burns to move cargo and ships between the ground and orbit (and every pad's).
/// One of rp-1, methalox, hydrolox.
/// </summary>
public sealed record SetSpaceportFuelCommand(int TargetEntityId, string FuelId) : GameCommand(TargetEntityId);

/// <summary>The launch fuel of one of the colony's launch pads (<see cref="LaunchPadStateView.Id"/>): rp-1, methalox or hydrolox. Cargo and the other pads keep theirs.</summary>
public sealed record SetLaunchPadFuelCommand(int TargetEntityId, string PadId, string FuelId) : GameCommand(TargetEntityId);

/// <summary>How the colony's Spaceport and its shuttles look on the map (<see cref="SpaceportStyle"/>): looks only, no effect on the game.</summary>
public sealed record SetSpaceportStyleCommand(int TargetEntityId, SpaceportStyle Style) : GameCommand(TargetEntityId);

/// <summary>This many finished crates of one component design.</summary>
public sealed record BootstrapCrateRequest(string DesignId, int Count);

/// <summary>
/// One captained ship with a Construction Bay. It loads the crates at the source colony, flies to the
/// destination colony and its bay mounts them there from its own hold.
/// </summary>
public sealed record BootstrapColonyCommand(
    int TargetEntityId,
    int SourceId,
    int DestId,
    IReadOnlyList<BootstrapCrateRequest> Crates) : GameCommand(TargetEntityId);

/// <summary>
/// The fleet Bootstrap order. Crates are listed in priority order: the fleet's ships, sub-fleets included,
/// take them first to last, over as many trips as it takes. The same design listed twice counts once, at its
/// first place. Targets the fleet. At order build the crates and resources are sealed into packages at the
/// source, so nothing else can use them (<c>fleet-bootstrap-stub.md</c> decision 15).
/// <para>
/// <c>SiteBuilds</c> are site-only facilities the player wants built at the destination. They are not shipped. The
/// resources they cost (cost x count) are derived by the server and sealed with the crates, to arrive once every crate has.
/// </para>
/// <para>
/// <c>InfrastructureDesignId</c> is the infrastructure design the player wants, the tweak on the default. Null lets the
/// server pick the best fit for the destination body from the source cargo. Every infrastructure line in <c>Crates</c>
/// is merged into the one design. A list with no infrastructure line skips the check. When no design in the source
/// cargo fits the destination, the order is rejected with "No suitable infrastructure for [destination planet]".
/// </para>
/// </summary>
public sealed record FleetBootstrapCommand(
    int TargetEntityId,
    int SourceId,
    int DestId,
    IReadOnlyList<BootstrapCrateRequest> Crates,
    IReadOnlyList<BootstrapCrateRequest>? SiteBuilds = null,
    string? InfrastructureDesignId = null) : GameCommand(TargetEntityId);

/// <summary>Empty chair. Plot the flight to the source and a load. The load plots the destination when it finishes.</summary>
public sealed record QueueMoveGoodsCommand(
    int TargetEntityId,
    int SourceId,
    int DestId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// Cargo drop pods 1219: the load at the source colony packs the goods into expendable drop pods (<see cref="DropPodPacking"/>), so
    /// they can be dropped onto a colony with no Spaceport and unpack there. Items that cannot be packed (<see cref="CargoItemView.CanPack"/>)
    /// go as they are. Whole packs only, rounded up within what is there.
    /// </summary>
    public bool PackInDropPods { get; init; }
}

/// <summary>Empty chair, in cargo range. Load these piles from the colony. Escrow waits until the action starts.</summary>
public sealed record LoadGoodsCommand(
    int TargetEntityId,
    int ColonyId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// Cargo drop pods 1219: the load at the source colony packs the goods into expendable drop pods (<see cref="DropPodPacking"/>), so
    /// they can be dropped onto a colony with no Spaceport and unpack there. Items that cannot be packed (<see cref="CargoItemView.CanPack"/>)
    /// go as they are. Whole packs only, rounded up within what is there.
    /// </summary>
    public bool PackInDropPods { get; init; }
}

/// <summary>
/// Empty chair, in cargo range. Unload these piles from the ship onto the colony. Cargo drop pods 1219: units of cargo packed in drop
/// pods (<see cref="CargoItemView.IsPacked"/>) are its goods' units; packed cargo alone can be dropped onto a colony with no Spaceport.
/// </summary>
public sealed record UnloadGoodsCommand(
    int TargetEntityId,
    int ColonyId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId);

/// <summary>Hold in the action queue until this instant. Empty-chair or a captain can enqueue it.</summary>
public sealed record WaitUntilCommand(int TargetEntityId, DateTime Until) : GameCommand(TargetEntityId);

/// <summary>Hold for this many seconds once the line becomes current, not when it is queued.</summary>
public sealed record WaitForDurationCommand(int TargetEntityId, double DurationSeconds) : GameCommand(TargetEntityId);

/// <summary>
/// Hold until the colony has at least this many units of the item. Waits only while
/// that item is in the colony's industry queue; otherwise the order fails.
/// </summary>
public sealed record WaitForStockCommand(
    int TargetEntityId,
    int ColonyId,
    int ItemId,
    long Units) : GameCommand(TargetEntityId);

/// <summary>One trip for one captained cargo ship in the fleet. The lines are not split.</summary>
public sealed record FleetMoveGoodsCommand(
    int TargetEntityId,
    int SourceId,
    int DestId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// Cargo drop pods 1219: the load at the source colony packs the goods into expendable drop pods (<see cref="DropPodPacking"/>), so
    /// they can be dropped onto a colony with no Spaceport and unpack there. Items that cannot be packed (<see cref="CargoItemView.CanPack"/>)
    /// go as they are. Whole packs only, rounded up within what is there.
    /// </summary>
    public bool PackInDropPods { get; init; }
}

/// <summary>
/// Post or replace one cargo row on a colony's market book, and keep the matching policy row
/// in step so a running market wake uses these prices and reserve. Targets the colony.
/// </summary>
public sealed record SetMarketListingCommand(
    int TargetEntityId,
    string CargoId,
    long SellQuantity,
    decimal Ask,
    long BuyQuantity,
    decimal Bid,
    long Reserve) : GameCommand(TargetEntityId);

/// <summary>Remove one cargo row from the book and from market policy. Targets the colony.</summary>
public sealed record ClearMarketListingCommand(int TargetEntityId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>A secret a logistics office can list. Geo, Pin, and Jump are the survey kinds.</summary>
public enum IntelKind
{
    Geo,
    Pin,
    Jump,
    /// <summary>A sealed shipment waiting for a carrier. <c>Subject</c> is the shipment id, <c>Ask</c> the freight fee.</summary>
    Haul,
}

/// <summary>
/// Post or replace one intel row on a colony's office. Targets the colony.
/// <see cref="Subject"/> is the secret's id. Survey kinds store an entity id in invariant decimal form.
/// </summary>
public sealed record SetIntelListingCommand(
    int TargetEntityId,
    string Subject,
    IntelKind Kind,
    decimal Ask,
    bool ForSale) : GameCommand(TargetEntityId);

/// <summary>Drop one intel row. A missing row succeeds. Targets the colony.</summary>
public sealed record ClearIntelListingCommand(
    int TargetEntityId,
    string Subject,
    IntelKind Kind) : GameCommand(TargetEntityId);

/// <summary>
/// Buy one intel row from a colony's office. Targets the colony. The commanding faction is the buyer.
/// </summary>
public sealed record BuyIntelCommand(
    int TargetEntityId,
    string Subject,
    IntelKind Kind) : GameCommand(TargetEntityId);

/// <summary>One line of a seal: a cargo unique id as the market lists it, and the units wanted.</summary>
public sealed record SealLine(string CargoId, long Units);

/// <summary>
/// Seal goods into one shipment per cargo type at <see cref="SellerId"/>'s warehouse and post the haul on the
/// target's office. Targets the buying office, which is the destination. The lines are cargo unique ids as the market lists them, taken from the seller's warehouse and priced by its book (the buyer's own
/// bids when <see cref="FillBid"/>). Each line is clamped to what the book offers and the buyer can pay.
/// <see cref="Fee"/> is the freight fee a carrier earns, shared over the shipments.
/// </summary>
public sealed record SealShipmentCommand(
    int TargetEntityId,
    int SellerId,
    IReadOnlyList<SealLine> Items,
    decimal Fee,
    bool FillBid = false) : GameCommand(TargetEntityId);

/// <summary>
/// A ship claims one posted haul and is given the delivery. Targets the office that holds the row.
/// <see cref="Subject"/> is the shipment id. A second claim on the same row is rejected.
/// </summary>
public sealed record ClaimHaulCommand(
    int TargetEntityId,
    string Subject,
    int ShipId) : GameCommand(TargetEntityId);

// ----- fleet organisation (commanded entity: the faction for create, otherwise the fleet/ship) -----
#region Fleet Organization Commands

/// <summary>Create a new (empty, server-named) fleet in the given system. Targets the faction itself.</summary>
public sealed record CreateFleetCommand(int TargetEntityId, string SystemId) : GameCommand(TargetEntityId);

/// <summary>Found a colony on a body (the faction's first species settles it). Targets the faction itself.</summary>
public sealed record CreateColonyCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

public sealed record DisbandFleetCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>Re-parent a fleet under another fleet, or under the faction root when
/// <see cref="NewParentId"/> is the faction's entity id.</summary>
public sealed record ChangeFleetParentCommand(int TargetEntityId, int NewParentId) : GameCommand(TargetEntityId);

/// <summary>Move a ship (the commanded entity) to <see cref="ToFleetId"/>; the server detaches it
/// from whichever fleet (or the faction root) currently holds it.</summary>
public sealed record ReassignShipCommand(int TargetEntityId, int ToFleetId) : GameCommand(TargetEntityId);

/// <summary>Take a ship out of its fleet. It stays owned, and shows with the unassigned ships.
/// Targets the ship.</summary>
public sealed record DetachShipCommand(int TargetEntityId) : GameCommand(TargetEntityId);

public sealed record SetFlagshipCommand(int TargetEntityId, int ShipId) : GameCommand(TargetEntityId);

/// <summary>
/// Seat a navy officer as this ship's captain, or clear the chair when <see cref="CommanderId"/>
/// is negative. Targets the ship. The fleet commander is the flagship's captain, so the fleet
/// UI sends this against the flagship. One officer, one ship: a person already captaining
/// another ship leaves that chair.
/// </summary>
public sealed record AssignCaptainCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>
/// Seat a navy officer as Flag Officer on this ship's or station's Flag Bridge, or clear the flag seat when
/// <see cref="CommanderId"/> is negative. Targets the ship or station that carries the Flag Bridge. An officer of any rank may sit;
/// a rank below the bridge's rating caps the fleet's reach (docs/plans/bridge-levels-review.md).
/// </summary>
public sealed record AssignFlagOfficerCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>
/// Seat a navy officer in one officer seat (<see cref="OfficerSeatView.SeatId"/>) of this ship, station or colony, or empty the seat
/// when <see cref="CommanderId"/> is negative. The officer leaves any other officer's chair they hold. The active Captain seat is the
/// captain's chair, the same as <see cref="AssignCaptainCommand"/>.
/// </summary>
public sealed record AssignOfficerSeatCommand(int TargetEntityId, int SeatId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>
/// The "Flag Officer fills captains" checkbox on the Flag Bridge of this ship or station (the target). When on, the Flag Officer
/// fills every empty captain chair under them (the flagship's own and the member ships') from free navy officers, highest rank first.
/// </summary>
public sealed record SetFlagAutofillCommand(int TargetEntityId, bool Autofill) : GameCommand(TargetEntityId);

/// <summary>Names an own ship or station with a Flag Bridge as the fleet's HQ (the target is the fleet); a negative id clears it.</summary>
public sealed record SetFleetHeadquartersCommand(int TargetEntityId, int HeadquartersId) : GameCommand(TargetEntityId);

/// <summary>
/// Hub-and-spoke logistics: the fleet (the target) runs its freighters between the hub colony and every own colony in its trade reach.
/// A fleet goal: it needs a working Flag Bridge with a Flag Officer.
/// </summary>
public sealed record FleetHubAndSpokeCommand(int TargetEntityId, int HubId) : GameCommand(TargetEntityId);

/// <summary>
/// Seat a civilian as this colony's administrator, or clear the chair when <see cref="CommanderId"/>
/// is negative. Targets the colony. The chair is the first post at colony level or wider.
/// A civilian already posted elsewhere leaves that post first. A navy officer or a scientist is rejected.
/// </summary>
public sealed record AssignAdministratorCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>
/// Seats a hired civilian (unassigned administrator) as the industry head of the colony <c>TargetEntityId</c>.
/// Rejected when the colony has no working Industry seat in a Colony Admin (<see cref="ColonyView.IndustrySeatRefusal"/>), or
/// when the person holds a city-hall chair, is not a civilian of this faction, or is unknown.
/// A person already heading another colony's industry moves; whoever sat this seat leaves it.
/// </summary>
public sealed record SeatIndustryHeadCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>Empties the industry seat of the colony <c>TargetEntityId</c>. Accepted when the seat is already empty.</summary>
public sealed record UnseatIndustryHeadCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>
/// Seats a hired civilian as the market head of the colony <c>TargetEntityId</c>. With a market head the colony's market
/// prices its own listings and sells stock above the warehouse Max. Rejected when the colony has no working Market seat in a
/// Colony Admin (<see cref="ColonyView.MarketSeatRefusal"/>), or when the person holds a city-hall chair or the industry seat,
/// is not a civilian of this faction, or is unknown. A head of another colony's market moves.
/// </summary>
public sealed record SeatMarketHeadCommand(int TargetEntityId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>Empties the market seat of the colony <c>TargetEntityId</c>. Accepted when the seat is already empty.</summary>
public sealed record UnseatMarketHeadCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>
/// Sets the warehouse IndustryMin and MarketMax for one item at the colony <c>TargetEntityId</c>, keeping its
/// MarketMin and IndustryMax. <see cref="Min"/> is the IndustryMin (Make): a production target, NOT a purchase: it
/// posts no bid and buys nothing (use <see cref="SetStockRangeCommand"/>'s MarketMin to buy), and it isn't held
/// back from sale. With the industry seat filled, production is queued toward it. <see cref="Max"/> is the
/// MarketMax (Sell above): with the market seat filled, stock above it is listed for sale, even if Make is higher.
/// It is a sale threshold, not a cap on stock: mines and factories keep producing past it.
/// These two bounds are independent of each other and of the kept pair, so Max may sit below Min; each pair only
/// needs its own min &lt;= max. Industry never recycles below MarketMin. Where the ranges overlap, the higher min
/// / lower max acts first, with a 30-day wait. Null leaves a bound unset; both null clears the whole rule.
/// Rejected for a negative bound or an item the faction does not know.
/// </summary>
public sealed record SetStockRuleCommand(int TargetEntityId, string CargoId, long? Min, long? Max) : GameCommand(TargetEntityId);

/// <summary>
/// Sets the whole warehouse range for one item at the colony <c>TargetEntityId</c>. The market range
/// (<see cref="MarketMin"/> buy up to, market seat: the bid opens at the best ask the colony can reach, else the full
/// seed ask; <see cref="MarketMax"/> sell above, market seat: a sale threshold, not a cap) and the
/// industry range (<see cref="IndustryMin"/> produce toward, industry seat; <see cref="IndustryMax"/> recycle
/// above, industry seat) are independent: each pair only needs its own min &lt;= max, and either range may sit
/// inside, overlap or lie outside the other. IndustryMin is a production target that isn't held back from sale:
/// the market sells above MarketMax even when IndustryMin is higher. Industry never recycles below MarketMin.
/// Where the ranges overlap, the higher min / lower max acts first; the other side waits 30 days
/// for an unfilled bid or unsold offer, then acts on what's left. Nulls are unset; all four null clears the rule.
/// Rejected for a negative bound, a pair out of order, an IndustryMax on a good that cannot be recycled, or an item
/// the faction does not know. <see cref="SetStockRuleCommand"/> sets IndustryMin/MarketMax only and keeps the other two.
/// </summary>
public sealed record SetStockRangeCommand(int TargetEntityId, string CargoId, long? MarketMin, long? IndustryMin, long? IndustryMax, long? MarketMax) : GameCommand(TargetEntityId);

/// <summary>
/// Turns the colony administrator's warehouse management on or off for the colony <c>ColonyEntityId</c>. While on, the
/// admin sets and adjusts admin-set rules every 10 days from the colony's needs; player-set rules are never touched
/// (a player SetStockRange / SetStockRule makes a rule player-set). On by default for NPC colonies, off for the player.
/// </summary>
public sealed record SetAdminManagesWarehouse(int ColonyEntityId, bool Enabled) : GameCommand(ColonyEntityId);

/// <summary>
/// Hands one item's stock rule at the colony <c>TargetEntityId</c> back to the administrator and applies its recommendation
/// (<see cref="StockRuleView.Recommended"/>) at once. With no recommendation the rule is removed.
/// </summary>
public sealed record ResetStockRuleToAdminCommand(int TargetEntityId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>
/// Sets the colony <c>TargetEntityId</c>'s power priority order, top first (see <see cref="ColonyPowerView.PriorityOrder"/>).
/// The list must hold every <see cref="PowerPriorityEntry"/> exactly once; an incomplete or duplicate list is rejected.
/// </summary>
public sealed record SetPowerPriorityCommand(int TargetEntityId, IReadOnlyList<PowerPriorityEntry> Order) : GameCommand(TargetEntityId);

/// <summary>
/// Sets the ship <c>TargetEntityId</c>'s power priority order, top first (see <see cref="ShipPowerView.PriorityOrder"/>).
/// The list must hold every <see cref="ShipPowerPriorityEntry"/> exactly once with MustRun first; anything else is rejected.
/// </summary>
public sealed record SetShipPowerPriorityCommand(int TargetEntityId, IReadOnlyList<ShipPowerPriorityEntry> Order) : GameCommand(TargetEntityId);

/// <summary>Turns the surface link (<see cref="SurfaceLinkView"/>) of the station <c>TargetEntityId</c> on or off.</summary>
public sealed record SetSurfaceLinkCommand(int TargetEntityId, bool Enabled) : GameCommand(TargetEntityId);

/// <summary>
/// Pauses or resumes the farms of the colony <c>TargetEntityId</c> (<see cref="PassiveFarmView.Paused"/>). Paused farms grow
/// no food and take no water or power. Rejected for a colony without farms.
/// </summary>
public sealed record SetFarmsPausedCommand(int TargetEntityId, bool Paused) : GameCommand(TargetEntityId);

/// <summary>Clears the warehouse stock rule (all four bounds) for one item at the colony <c>TargetEntityId</c>. Accepted when there is none.</summary>
public sealed record ClearStockRuleCommand(int TargetEntityId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>
/// Hire one candidate from this colony's pool. Targets the colony whose pool holds the candidate. One person
/// leaves the population. An administrator joins unassigned, or takes <see cref="PostColonyId"/>'s chair when
/// that is set. A lab technician is housed on the candidate's colony.
/// </summary>
public sealed record HireCandidateCommand(int TargetEntityId, int CandidateId, HireRole Role, int PostColonyId = -1)
    : GameCommand(TargetEntityId);

public enum HireRole
{
    Administrator,
    LabTechnician,
}

/// <summary>Start a recruit cohort at one mounted academy. Targets the colony. Count is how many ensigns this run enrolls.</summary>
public sealed record TrainAcademyClassCommand(int TargetEntityId, int ComponentId, int Count) : GameCommand(TargetEntityId);

/// <summary>Send one unassigned officer through one academy's command course. Targets the colony.</summary>
public sealed record AcademyCommandCourseCommand(int TargetEntityId, int ComponentId, int CommanderId) : GameCommand(TargetEntityId);

/// <summary>Stop one cohort and return the people that cohort took. Targets the colony. Works for crew cohorts too.</summary>
public sealed record CancelAcademyCourseCommand(int TargetEntityId, int ComponentId, int CohortId) : GameCommand(TargetEntityId);

/// <summary>
/// Start a crew (ratings) course at one mounted academy. Targets the colony. <see cref="Count"/> colonists
/// enrol, one per trainee, on the academy's crew seats (not its officer seats); at graduation they join the
/// colony's crew pool. <see cref="SpeciesId"/> picks whose people train; -1 takes the colony's largest species.
/// </summary>
public sealed record TrainAcademyCrewCommand(int TargetEntityId, int ComponentId, int Count, int SpeciesId = -1) : GameCommand(TargetEntityId);

/// <summary>
/// Take trained crew from a colony's pool aboard a ship in orbit of it. Targets the ship. <see cref="Count"/>
/// -1 fills up to min(required, berths). Crew plan phase 3: refused as "not yet" until crew aboard is tracked.
/// </summary>
public sealed record TopUpCrewCommand(int TargetEntityId, int ColonyId, int Count = -1) : GameCommand(TargetEntityId);

/// <summary>
/// Send crew from a ship down into the pool of a colony it orbits. Targets the ship. <see cref="Count"/> -1 sends
/// everyone aboard. Crew plan phase 3: refused as "not yet" until crew aboard is tracked.
/// </summary>
public sealed record CrewToPoolCommand(int TargetEntityId, int ColonyId, int Count = -1) : GameCommand(TargetEntityId);

/// <summary>One posted haul between two colonies. Targets the ship. Both ends must sit inside its freight reach.</summary>
public sealed record HaulPairCommand(int TargetEntityId, int SourceId, int DestId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>One buy and one sell. Targets the ship. Both ends must sit inside its freight reach.</summary>
public sealed record TradePairCommand(int TargetEntityId, int SourceId, int DestId, string CargoId) : GameCommand(TargetEntityId);

/// <summary>Replace a fleet's standing (conditional) orders with the given list. The editor runs
/// client-side; this is the single authoritative write — the server rebuilds engine conditions and
/// actions from the <see cref="StandingOrderTypes"/> ids, rejecting unknown ones.</summary>
public sealed record SetStandingOrdersCommand(
    int TargetEntityId,
    IReadOnlyList<StandingOrder> Orders) : GameCommand(TargetEntityId);

#endregion

// ----- fleet movement/activity orders (commanded entity: the fleet) -----
#region Fleet Movement Commands

public sealed record MoveToBodyCommand(
    int TargetEntityId,
    int BodyId,
    double ArrivalPeriapsis = 0,
    double ArrivalApoapsis = 0,
    MoveDriveChoice Mode = MoveDriveChoice.Auto,
    DepartureTiming Timing = DepartureTiming.BestWindow,
    WindowChoice? PickedWindow = null,
    ArrivalKind Arrival = ArrivalKind.Orbit) : GameCommand(TargetEntityId);

/// <summary>Warp to the body and geo-survey it.</summary>
public sealed record GeoSurveyCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

/// <summary>
/// Survey every planet, moon and anomaly of the fleet's system. The Flag Officer shares out the bodies, the escorts and who
/// holds at the jump point. A body named here narrows it to what the fleet's command reach takes in around it.
/// </summary>
public sealed record SurveySystemCommand(int TargetEntityId, int BodyId = -1) : GameCommand(TargetEntityId);

/// <summary>Mine surveyed asteroids in the current system and haul the ore home. No body is named.</summary>
public sealed record MineAsteroidsCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>Warp to the location and gravitationally survey it for jump points.</summary>
public sealed record GravSurveyCommand(int TargetEntityId, int LocationId) : GameCommand(TargetEntityId);

/// <summary>Warp to the jump point and transit through it.</summary>
public sealed record JumpCommand(int TargetEntityId, int JumpPointId) : GameCommand(TargetEntityId);

/// <summary>
/// Refuel from this colony. A fleet warps there and fills its ships. A captained ship is given
/// the Refuel goal, and the captain plots the flight. An empty chair uses a load instead.
/// </summary>
public sealed record RefuelAtCommand(int TargetEntityId, int ColonyId) : GameCommand(TargetEntityId);

#endregion

// ----- research (commanded entity: the lab) -----
#region Faction Research Commands

public sealed record AssignScientistCommand(int TargetEntityId, int ScientistId) : GameCommand(TargetEntityId);

public sealed record UnassignScientistCommand(int TargetEntityId, int ScientistId) : GameCommand(TargetEntityId);

/// <summary>Set a lab's funding level (0–5; scales both output and cost).</summary>
public sealed record SetResearchFundingCommand(int TargetEntityId, int FundingLevel) : GameCommand(TargetEntityId);

public sealed record AddTechToQueueCommand(int TargetEntityId, string TechId) : GameCommand(TargetEntityId);

public sealed record RemoveTechFromQueueCommand(int TargetEntityId, string TechId) : GameCommand(TargetEntityId);

/// <summary>Move a queued tech one slot up (towards active) or down.</summary>
public sealed record MoveTechInQueueCommand(int TargetEntityId, string TechId, bool MoveUp) : GameCommand(TargetEntityId);

#endregion

// ----- installations/components (commanded entity: the colony or ship holding them) -----
#region Faction Installation / Component Commands

/// <summary>
/// Scrap a ship at the colony <c>TargetEntityId</c>. The ship must be this faction's, in transfer range of the colony and
/// not in a refit; the colony needs a shipyard line (<see cref="ProductionLineId"/>, or its first shipyard when null).
/// The job spends the yard's ship-assembly points; when done everything aboard is unloaded to the colony, the crew go to
/// its pool, the captain is left unassigned and part of the build resources come back to the warehouse.
/// </summary>
public sealed record RecycleShipCommand(int TargetEntityId, int ShipEntityId, string? ProductionLineId = null) : GameCommand(TargetEntityId);

/// <summary>
/// Recycle <see cref="Quantity"/> units of a component or (uninstalled) installation design held in the warehouse of the
/// colony <c>TargetEntityId</c>, on a factory line that builds that design (<see cref="ProductionLineId"/>, or the fastest
/// one when null). Each unit returns part of its build resources.
/// </summary>
public sealed record RecycleComponentCommand(int TargetEntityId, string DesignId, int Quantity, string? ProductionLineId = null) : GameCommand(TargetEntityId);

/// <summary>
/// Sets what one built fluid tank on the colony or ship <c>TargetEntityId</c> stores: <paramref name="GoodId"/> null or empty
/// for Any (any fluid-storage good), else the UniqueID of one fluid-storage good (Water, Waste Water, Oxygen, ...).
/// <paramref name="InstanceId"/> is <see cref="FluidTankView.InstanceId"/>. Refused when a stored fluid would no longer fit.
/// </summary>
public sealed record SetFluidTankGoodCommand(int TargetEntityId, int InstanceId, string? GoodId) : GameCommand(TargetEntityId);

/// <summary>Uninstall one installed component of the given design and move it into cargo storage.</summary>
public sealed record UninstallComponentCommand(int TargetEntityId, string DesignId) : GameCommand(TargetEntityId);

/// <summary>Queue a mount of a crate in the commanded entity's cargo (<see cref="CargoItemView.Id"/>).
/// A colony mounts it on itself. A ship passes <paramref name="ColonyId"/> and mounts it on that colony.
/// Does not mount the part and does not remove it from cargo until the mount finishes.</summary>
public sealed record InstallComponentCommand(int TargetEntityId, int ComponentId, int? ColonyId = null) : GameCommand(TargetEntityId);

// ----- cargo transfer (commanded entity: the source, which must hold the items) -----

/// <summary>One line of a transfer: a cargo item (<see cref="CargoItemView.Id"/>) and how many
/// units to move from the commanded entity to the partner.</summary>
public sealed record CargoTransferItem(int CargoItemId, long Units);

/// <summary>Order a cargo transfer from the commanded entity to a partner. Both need cargo storage
/// and both must belong to the faction (the engine validates each side's order). The transfer
/// itself runs over time, rate- and range-limited by the engine.
/// Cargo drop pods 1219: units of cargo packed in drop pods (<see cref="CargoItemView.IsPacked"/>) are its goods' units.</summary>
public sealed record TransferCargoCommand(
    int TargetEntityId,
    int PartnerEntityId,
    IReadOnlyList<CargoTransferItem> Items) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// Cargo drop pods 1219: pack the goods into expendable drop pods as they go aboard the partner (not a colony), so they can later
    /// be dropped one way down onto a colony with no Spaceport (<see cref="DropPodPacking"/>). Items that cannot be packed
    /// (<see cref="CargoItemView.CanPack"/>: colonists, prefab facilities) go as they are. Whole packs only, rounded up within what is there.
    /// </summary>
    public bool PackInDropPods { get; init; }
}

/// <summary>Order the ship <c>TargetEntityId</c> to collect with its shuttlebays everything in a cargo crate, or the cargo and
/// fuel in a wreck (<paramref name="SourceEntityId"/>). Both are neutral: any faction's ship may collect them.</summary>
public sealed record CollectCargoCommand(int TargetEntityId, int SourceEntityId) : GameCommand(TargetEntityId);

/// <summary>What a <see cref="SalvageCommand"/> does (docs/plans/wrecks-salvage-spec.md).</summary>
public enum SalvageAction : byte
{
    /// <summary>Strip the wreck with the ship's salvage modules, daily, until it is bare.</summary>
    Salvage,
    /// <summary>Stop the ship's salvage job.</summary>
    StopSalvage,
    /// <summary>Claim the wreck's hull (60 % whole or more) with a prize crew from the ship.</summary>
    Claim,
    /// <summary>Pick up lifeboats with the ship's shuttlebays: own crew are rescued, others taken prisoner.</summary>
    Rescue,
    /// <summary>Study a foreign part in the hold or warehouse (<c>ObjectId</c> is its component id): the part is destroyed.</summary>
    Study,
    /// <summary>ADA-354: dig out precursor ruins a crust survey found on the body <c>ObjectId</c> the ship orbits, daily, with its salvage modules.</summary>
    RecoverArtefact,
}

/// <summary>A salvage order for the ship (or, to study a part, the colony) <c>TargetEntityId</c>. <paramref name="ObjectId"/> is
/// the wreck or lifeboats, or the part to study; unused for <see cref="SalvageAction.StopSalvage"/>. A refused order says why.</summary>
public sealed record SalvageCommand(int TargetEntityId, SalvageAction Action, int ObjectId) : GameCommand(TargetEntityId);

/// <summary>
/// The ship <c>TargetEntityId</c> goes alongside <paramref name="ObjectId"/> (one of our ships or stations, or a wreck) and takes
/// it in tow (docs/design/towing.md). Queued with the ship's other moves. Needs a towing rig rated for the hull's mass.
/// </summary>
public sealed record TowShipCommand(int TargetEntityId, int ObjectId) : GameCommand(TargetEntityId);

/// <summary>
/// Let the tow go: the towed hull stays on the tug's path. <c>TargetEntityId</c> is either end of it. At once, or with
/// <see cref="AfterOrders"/> as the last of the tug's queued moves (tow it there, then let go).
/// </summary>
public sealed record ReleaseTowCommand(int TargetEntityId) : GameCommand(TargetEntityId)
{
    public bool AfterOrders { get; init; }
}

#endregion

// ----- order queue (commanded entity: the entity holding the order) -----
#region Entity Order Queue Commands

/// <summary>Set whether the simulation pauses when the given queued order actions
/// (<see cref="OrderSnapshot.OrderId"/>).</summary>
public sealed record SetOrderPauseCommand(int TargetEntityId, string OrderId, bool Pause) : GameCommand(TargetEntityId);

/// <summary>Remove one order (<see cref="OrderSnapshot.OrderId"/>). A running line is stopped.
/// A warp line also drops the circularise that was waiting behind it.</summary>
public sealed record CancelOrderCommand(int TargetEntityId, string OrderId) : GameCommand(TargetEntityId);

/// <summary>Stop now, or let the step that has already started finish and do not start the next.</summary>
public enum CancelTiming
{
    Now,
    WhenConvenient,
}

/// <summary>Cancel the commanded ship or fleet's current goal.</summary>
public sealed record CancelGoalCommand(int TargetEntityId, CancelTiming Timing) : GameCommand(TargetEntityId);

#endregion

#region Ship Commands

// ----- ship movement orders (commanded entity: the ship) -----

/// <summary>Queue a newtonian burn of <see cref="DeltaVMps"/> (orbit-relative: X = radial,
/// Y = prograde, Z = normal) centred on <see cref="NodeTime"/>. The server computes the burn
/// duration from the ship's thrust and fuel state.</summary>
public sealed record NewtonThrustCommand(int TargetEntityId, DateTime NodeTime, Vec3 DeltaVMps) : GameCommand(TargetEntityId);

/// <summary>Warp the ship to <see cref="DestinationId"/>. With an
/// <see cref="InsertionPointRelative"/> (metres, relative to the destination) the ship exits warp
/// there; otherwise the server picks a low circular orbit. Either way the server computes the
/// intercept and the post-warp orbit — the interactive orbit shaping in the warp window is
/// client-side preview only.</summary>
public sealed record WarpMoveCommand(
    int TargetEntityId,
    int DestinationId,
    Vec3? InsertionPointRelative = null) : GameCommand(TargetEntityId);

/// <summary>
/// Empty chair: fly one porkchop cell to <see cref="BodyId"/>. Depart and arrive v-infinity
/// are a hint. The planner re-solves the patched conic from the ship's real parking orbit.
/// </summary>
public sealed record TransferFromWindowCommand(
    int TargetEntityId,
    int BodyId,
    DateTime Depart,
    DateTime Arrive,
    Vec3 DepartDeltaVMps,
    Vec3 ArriveDeltaVMps) : GameCommand(TargetEntityId);

/// <summary>Empty chair: queue the same plot <c>MovePlanner</c> would build for this body.
/// No goal, no replan. A seated captain uses <see cref="MoveToBodyCommand"/> instead.</summary>
public sealed record GoToBodyCommand(
    int TargetEntityId,
    int BodyId,
    double ArrivalPeriapsis = 0,
    double ArrivalApoapsis = 0,
    MoveDriveChoice Mode = MoveDriveChoice.Auto,
    DepartureTiming Timing = DepartureTiming.BestWindow,
    WindowChoice? PickedWindow = null,
    ArrivalKind Arrival = ArrivalKind.Orbit) : GameCommand(TargetEntityId);

/// <summary>Empty chair: warp to the body with the planner drop-in and circularise.
/// Forces warp even when a newtonian transfer would also work.</summary>
public sealed record WarpToBodyCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

/// <summary>Empty chair: circularise around the current SOI parent at current radius.</summary>
public sealed record CirculariseCommand(int TargetEntityId) : GameCommand(TargetEntityId);

/// <summary>Empty chair: Hohmann to a circular orbit of <see cref="RadiusMetres"/>
/// around the current SOI parent. Circularise first if leftover is eccentric.</summary>
public sealed record ChangeAltitudeCommand(int TargetEntityId, double RadiusMetres) : GameCommand(TargetEntityId);

/// <summary>Empty chair: rendezvous onto <see cref="BodyId"/>'s orbit around the shared parent.</summary>
public sealed record MatchOrbitCommand(int TargetEntityId, int BodyId) : GameCommand(TargetEntityId);

// ----- fire control (commanded entity: the ship) -----

/// <summary>Replace a fire control's assigned weapon set (ids from <see cref="WeaponSnapshot.Id"/>).</summary>
public sealed record SetFireControlWeaponsCommand(
    int TargetEntityId,
    string FireControlId,
    IReadOnlyList<string> WeaponIds) : GameCommand(TargetEntityId);

/// <summary>
/// Point a fire control at a target entity. With a colony target (<see cref="GroundTargetSnapshot"/>),
/// <paramref name="InstallationSlotId"/> aims at one of its installations; null strikes the whole colony.
/// </summary>
public sealed record SetFireControlTargetCommand(
    int TargetEntityId,
    string FireControlId,
    int TargetId,
    string? InstallationSlotId = null) : GameCommand(TargetEntityId)
{
    /// <summary>
    /// With a colony target: strike this many seconds from now (ground attack missiles launch at once and coast, then burn so they come
    /// into the air then or at the first chance after); null: as soon as they can.
    /// </summary>
    public double? StrikeInS { get; init; }
}

/// <summary>Load an ordnance design (<see cref="OrdnanceStoreItem.Id"/>) into a weapon.</summary>
public sealed record AssignOrdnanceCommand(
    int TargetEntityId,
    string WeaponId,
    string OrdnanceDesignId) : GameCommand(TargetEntityId);

/// <summary>Open or cease fire on a fire control's current target.</summary>
public sealed record SetFireModeCommand(
    int TargetEntityId,
    string FireControlId,
    bool OpenFire) : GameCommand(TargetEntityId);

/// <summary>Set the ship's point defence: mount mode, targeting priority, interceptor doctrine and interceptors per
/// incoming missile (clamped to 1-8). A ship with weapons but no point defence state gets one.</summary>
public sealed record SetPointDefenceSettingsCommand(
    int TargetEntityId,
    PointDefenceModeChoice Mode,
    TargetingPriorityChoice Priority,
    InterceptorDoctrineChoice Doctrine,
    int ShotsPerIncoming) : GameCommand(TargetEntityId);

#endregion

#region Faction Design Commands

// ----- component design (commanded entity: the faction itself) -----

/// <summary>Create (save) a component design. The interactive designer runs client-side; this is
/// the single authoritative write: the server replays <see cref="Inputs"/> onto a fresh designer
/// (validating template, bounds and formulas) and registers the result, then re-pushes the
/// faction's designs (and research — a new design adds a researchable tech).</summary>
public sealed record CreateComponentDesignCommand(
    int TargetEntityId,
    string TemplateId,
    string Name,
    IReadOnlyList<DesignerInput> Inputs) : GameCommand(TargetEntityId);

// ----- ship design (commanded entity: the faction itself) -----

/// <summary>One component stack in a ship design, in hull order (front to back).</summary>
public sealed record ShipComponentCount(string ComponentDesignId, int Count);

/// <summary>Create or update a ship design. The interactive designer (component layout, armor,
/// live stats) runs client-side; this is the single authoritative write: the server resolves the
/// referenced component/armor ids against the faction's own designs, recalculates the derived
/// values, computes validity, and registers the design. <see cref="DesignId"/> null/empty creates a
/// new design (server-generated id). With an id, a prototype design (never built: DesignVersion 0,
/// shown "P" in the designer) is updated in place; a design that has been built is kept unchanged and
/// a design change (name, components, armor, tanker) is saved as a new design (DesignVersion 0) with a
/// unique name. An obsolete-only change, or no change, is applied in place.
/// <para>Layout: <see cref="LayoutStyleId"/> null keeps the design's style, else sets it (an unknown id is the default style).
/// <see cref="LayoutPins"/> null keeps the design's pinned slots, else replaces them (empty unpins every slot); the server then
/// lays the design out again around the pins. <see cref="LayoutOverrides"/> null keeps the design's own layout rules, else
/// replaces them (rules with nothing set clear them). A layout-only change is applied in place.</para>
/// <para><see cref="SupportMaterialId"/>: the armour material of the structural supports (an armour id); null keeps the design's.</para>
/// <para><see cref="SideMountSlots"/> (job solar-mounts-layout-1219): the layout slot ids of the solar panels mounted on the plan's
/// sides; every other solar panel stands upright on the hull's spine, dorsal or ventral (the default). Null keeps the design's
/// mounts, else replaces them (empty puts every panel on the spine). A slot that is not a solar panel is refused.</para>
/// <para><see cref="SpineMountSlots"/> (job dorsal-ventral-sensors-1219): the sensors and scanners mounted on the hull's spine,
/// each on top of the hull (dorsal) or under it (ventral); every other one keeps its usual mount (the default). Null keeps the
/// design's mounts, else replaces them (empty puts every one back at its usual mount). A slot that is not a sensor or scanner
/// outside the armour, or is named twice, is refused.</para>
/// <para><see cref="Livery"/>: the class's own livery; null keeps it, one with nothing chosen clears it (the class wears the faction's).
/// A livery-only change is applied in place, so ships already built wear it.</para>
/// <para><see cref="Station"/>: a station has no thrust and cannot move, and may carry orbital facilities (Zero-G Module, Orbital
/// Drydock) and the sectors' workshops (Electronics Fab, Smelter and Foundry and so on), which a ship may not.</para>
/// <para><see cref="Hull"/>: how a ship built from hull sections goes together; its parts are the ones <see cref="Components"/> counts. Null keeps the
/// design's while it still fits the parts list, else replaces it; one with no parts takes the design off hull sections, back to a layout worked
/// out from its list. One that does not hold together (an unknown end, an end used twice) is refused.</para>
/// <para><see cref="ArmorThickness"/> is the sides' (belt's) armour, mm, bow and stern too; <see cref="ArmorTopBottom"/> the top and bottom's, of the
/// same material. Null: as thick as the sides.</para></summary>
public sealed record SaveShipDesignCommand(
    int TargetEntityId,
    string? DesignId,
    string Name,
    IReadOnlyList<ShipComponentCount> Components,
    string ArmorId,
    float ArmorThickness,
    bool IsObsolete,
    bool Tanker = false,
    string? LayoutStyleId = null,
    IReadOnlyList<ShipLayoutPin>? LayoutPins = null,
    ShipLayoutRules? LayoutOverrides = null,
    string? SupportMaterialId = null,
    IReadOnlyList<string>? SideMountSlots = null,
    IReadOnlyList<ShipSpineMount>? SpineMountSlots = null,
    ShipLiverySpec? Livery = null,
    bool Station = false,
    ShipHullSpec? Hull = null,
    float? ArmorTopBottom = null) : GameCommand(TargetEntityId);

/// <summary>Job dorsal-ventral-sensors-1219: a sensor or scanner mounted on the hull's spine, under the hull when <see cref="Ventral"/>, else on top of it.</summary>
public sealed record ShipSpineMount(string SlotId, bool Ventral);

/// <summary>
/// Ship layout rules (the fields of a layout style), each null to inherit: from the house style for a design's overrides, from
/// the default style for a house style. Enum values travel as their names: <see cref="CoreOrderForeToAft"/> core categories
/// (Bridge, Sensors, Crew, Reactor, Cargo, Fuel, Engines); <see cref="SolarFace"/> and <see cref="SensorFace"/> faces, comma
/// separated (Fore, Aft, Port, Starboard, Both, All); <see cref="NoseShape"/> and <see cref="SternShape"/> Cut45, Rounded, Blunt
/// or Taper. Fineness is the cap's length over the hull width (0.05 to 3; a taper's half-angle is atan(1 / (2 × fineness))). The
/// next four are the solver's spacing knobs in metres (StraddleInsideFraction is the share of a gun or engine inside the armour,
/// 0 to 1; the plume half-angle is in degrees). <see cref="SideSlopeDeg"/> is the angle to the axis at which the hull's side falls
/// from a taller part to a lower one (10 to 80; 45 by default). <see cref="EnginesSideBySide"/>: a cluster of one engine design
/// stands side by side across the stern instead of in a ring round it (the default). <see cref="CrossSection"/> is the 3D hull's
/// section, Oval (the default), Chamfered or Blocky; <see cref="CornerRounding"/> how much of each corner of a Chamfered or Blocky
/// section is taken off (0 a crisp box corner to 1 the whole corner: the oval, or a lozenge; 0.3 by default);
/// <see cref="HullMoulding"/> how tightly the armour moulds to each part along the ship (1 hugs every part, less bridges the
/// shorter gaps between parts, 0 every gap; 0.8 by default; across the ship 1 hugs each part's own section and 0 keeps the plain
/// section). <see cref="ArmorStandoffM"/> is the clearance between the internal parts and the inside of the armour on top of the
/// bulkhead gap, metres (0 to 3; 0 by default).
/// </summary>
public sealed record ShipLayoutRules(
    double? TargetAspect = null,
    IReadOnlyList<string>? CoreOrderForeToAft = null,
    IReadOnlyList<string>? ProtectFirst = null,
    string? SolarFace = null,
    string? SensorFace = null,
    double? BulkheadGapM = null,
    bool? SpacedArmor = null,
    double? SpacedArmorGapM = null,
    bool? Symmetric = null,
    string? NoseShape = null,
    double? NoseFineness = null,
    string? SternShape = null,
    double? SternFineness = null,
    double? StraddleInsideFraction = null,
    double? MountSpacingM = null,
    double? ExternalStandoffM = null,
    double? PlumeHalfAngleDeg = null,
    double? SideSlopeDeg = null,
    bool? EnginesSideBySide = null,
    string? CrossSection = null,
    double? CornerRounding = null,
    double? HullMoulding = null,
    double? ArmorStandoffM = null);

/// <summary>Create or replace one of the faction's house layout styles (commanded entity: the faction itself). The id may not
/// be a preset's or the default style's. Designs that name it keep their saved layouts until they are laid out again.</summary>
public sealed record SaveLayoutStyleCommand(int TargetEntityId, string StyleId, string Name, ShipLayoutRules Rules) : GameCommand(TargetEntityId);

/// <summary>Delete one of the faction's house layout styles. Designs that name it fall back to the default style the next time
/// they are laid out.</summary>
public sealed record DeleteLayoutStyleCommand(int TargetEntityId, string StyleId) : GameCommand(TargetEntityId);

/// <summary>Which of a faction's auto-naming rules <see cref="SaveNamingRuleCommand"/> sets.</summary>
public enum NamingRuleScope
{
    /// <summary>The rule every component template uses unless it has its own.</summary>
    ComponentDefault,
    /// <summary>One component template's own rule (<see cref="SaveNamingRuleCommand.TemplateId"/>).</summary>
    ComponentTemplate,
    /// <summary>The ship design rule.</summary>
    Ship,
}

/// <summary>Set one of the faction's auto-naming rules (commanded entity: the faction itself): a token pattern such as
/// "{Template} {Attr1} {Attr2} {Roman}". A null or blank <see cref="Pattern"/> resets it: the default and ship rules go back
/// to the built-in rule, a template's own rule is removed so the template uses the faction default again.</summary>
public sealed record SaveNamingRuleCommand(int TargetEntityId, NamingRuleScope Scope, string? TemplateId, string? Pattern) : GameCommand(TargetEntityId);

/// <summary>A slot the designer pinned in a ship design's top-down layout: its centre in metres (+X nose, +Y port) and its
/// rotation (0, 90, 180 or 270). <see cref="SlotId"/> is the layout slot id, <c>r&lt;row&gt;.&lt;n&gt;:&lt;component design id&gt;</c>.
/// <see cref="TiltDeg"/>: an outer part's free angle on top of the quarter turn (-45..45). <see cref="Held"/>: not pinned by the
/// player but held where it was when another part moved (designer overhaul Q4); it is restored held, not pinned.
/// <see cref="ZM"/>: the height of its centre (ADA-340: an engine of a ring the player widened); null keeps the height the layout gives it.
/// <see cref="SideBySide"/>: a copy of an inside part arranged side by side with its other copies instead of in decks (ship designer 1224).</summary>
public sealed record ShipLayoutPin(string SlotId, double CentreX, double CentreY, int RotationDeg, double TiltDeg = 0, bool Held = false, double? ZM = null,
    bool SideBySide = false);

public sealed record DeleteShipDesignCommand(int TargetEntityId, string DesignId) : GameCommand(TargetEntityId);

/// <summary>Mark a ship design obsolete (<paramref name="Obsolete"/> true) or current again (false).
/// An obsolete design can no longer be started as new production, but ships already built from it
/// and jobs already queued are unaffected.</summary>
public sealed record SetShipDesignObsoleteCommand(int TargetEntityId, string DesignId, bool Obsolete = true) : GameCommand(TargetEntityId);

/// <summary>Mark a component design obsolete (<paramref name="Obsolete"/> true) or current again (false).
/// An obsolete design can no longer be started as new production; parts already built, stored or
/// mounted, and jobs already queued, are unaffected. Commanded entity: the faction itself.</summary>
public sealed record SetComponentDesignObsoleteCommand(int TargetEntityId, string DesignId, bool Obsolete = true) : GameCommand(TargetEntityId);

/// <summary>Delete a component design: no list offers it any more, and no new one is started. Parts already built, stored or
/// mounted, ship designs that have it, and jobs already queued, are unaffected. Commanded entity: the faction itself.</summary>
public sealed record DeleteComponentDesignCommand(int TargetEntityId, string DesignId) : GameCommand(TargetEntityId);

#endregion

#region Sensors

/// <summary>Emission control (docs/plans/sensor-rework.md): what a ship, colony or fleet may emit.</summary>
public enum EmconSetting
{
    /// <summary>Active sensors' torches and fire controls' torches may be on.</summary>
    Active = 0,
    /// <summary>Active sensors' torches off; fire controls may still light a target.</summary>
    PassiveOnly = 1,
    /// <summary>No torch at all, fire controls included.</summary>
    Silent = 2,
}

/// <summary>Where an active sensor's torch points.</summary>
public enum SensorPointingSetting
{
    /// <summary>Sweep the whole sky each scan: lights everyone, heard by everyone.</summary>
    Sweep = 0,
    /// <summary>Hold a cone round an axis: longer dwell (more echo gain), heard at full strength only inside it.</summary>
    Sector = 1,
    /// <summary>Hold the beam on one target: the most echo gain, heard at full strength only along the beam.</summary>
    Lock = 2,
}

/// <summary>Sets emission control on a ship, a colony, or every ship of a fleet. Commanded entity: that ship, colony or fleet.</summary>
public sealed record SetEmconCommand(int TargetEntityId, EmconSetting Level) : GameCommand(TargetEntityId);

/// <summary>
/// Points an active sensor (<paramref name="ComponentInstanceId"/>, or every active sensor on the entity when empty): a
/// sweep, a sector round (<paramref name="AxisX"/>, <paramref name="AxisY"/>, <paramref name="AxisZ"/>) of
/// <paramref name="HalfAngleDeg"/>, or a lock on <paramref name="LockTargetId"/> (a contact the faction holds).
/// </summary>
public sealed record SetSensorPointingCommand(int TargetEntityId, string ComponentInstanceId, SensorPointingSetting Pointing,
    int LockTargetId = -1, double AxisX = 1, double AxisY = 0, double AxisZ = 0, double HalfAngleDeg = 30) : GameCommand(TargetEntityId);

#endregion

// ----- industry / local construction (commanded entity: the colony) -----
#region Colony Development Commands

/// <summary>Queue a batch job on one of the entity's production lines. When <see cref="AutoInstall"/>
/// is set, the design is a colony installation, and the colony has installation points, completion
/// queues a construction mount of that instance. It does not mount the part.</summary>
public sealed record QueueIndustryJobCommand(
    int TargetEntityId,
    string ProductionLineId,
    string DesignId,
    int Quantity,
    bool Repeat,
    bool AutoInstall) : GameCommand(TargetEntityId);

/// <summary>Change a queued job's quantity and repeat flag in one step.</summary>
public sealed record EditIndustryJobCommand(
    int TargetEntityId,
    string ProductionLineId,
    string JobId,
    int Quantity,
    bool Repeat) : GameCommand(TargetEntityId);

/// <summary>Move a queued industry job up (negative delta) or down within its production line.</summary>
public sealed record ChangeIndustryJobPriorityCommand(
    int TargetEntityId,
    string ProductionLineId,
    string JobId,
    int Delta) : GameCommand(TargetEntityId);

public sealed record CancelIndustryJobCommand(
    int TargetEntityId,
    string ProductionLineId,
    string JobId) : GameCommand(TargetEntityId);

/// <summary>Queue a site-only assemble, or a mount when <paramref name="ComponentId"/> names a stored crate.
/// A colony mounts on itself. A ship passes <paramref name="ColonyId"/> and mounts on that colony.</summary>
public sealed record AddToConstructionQueueCommand(int TargetEntityId, string DesignId, int? ComponentId = null, int? ColonyId = null) : GameCommand(TargetEntityId);

/// <summary>Queue a shipyard refit. The yard spends ship-refit points. The ship is one in transfer range.
/// Removed instances return to the warehouse when the job finishes. Mounted instances leave it.</summary>
public sealed record QueueShipRefitCommand(
    int TargetEntityId,
    string ProductionLineId,
    int ShipEntityId,
    IReadOnlyList<int> RemoveInstanceIds,
    IReadOnlyList<int> MountInstanceIds,
    /// <summary>When set, a finished refit whose parts match this design adopts it. Null keeps the old design.</summary>
    string? TargetDesignId = null,
    /// <summary>Parts the refit needs that are not in the warehouse yet: component design ids, one per part
    /// (<see cref="RefitDesignDiffResult.Missing"/> gives them). The job waits ("Waiting for X"), spends no
    /// points, and claims a stored part of each design when one appears. Storage type never blocks it.</summary>
    IReadOnlyList<string>? MountDesignIds = null) : GameCommand(TargetEntityId);

/// <summary>Replace the facility behind a production line with another design of the same template.
/// The colony queues the new design as a normal mount (a stored crate) or assemble (site-only). When it finishes
/// the old facility comes off and the line's jobs move to the new line. <paramref name="ComponentId"/> picks the
/// crate. Null takes any free crate of the design.</summary>
public sealed record UpgradeFacilityCommand(
    int TargetEntityId,
    string ProductionLineId,
    string DesignId,
    int? ComponentId = null) : GameCommand(TargetEntityId);

/// <summary>Move a job in the local-construction queue one step, by its current position. Jobs carry no id, so
/// <paramref name="DesignId"/> and <paramref name="ComponentId"/> (the crate a mount names, null for an assemble) must
/// match the job at <paramref name="QueueIndex"/>; if the queue changed since the client read it, the command is refused.</summary>
public sealed record MoveConstructionJobCommand(
    int TargetEntityId,
    int QueueIndex,
    bool MoveUp,
    string DesignId,
    int? ComponentId = null) : GameCommand(TargetEntityId);

/// <summary>Move a job in the local-construction queue from <paramref name="QueueIndex"/> to <paramref name="TargetIndex"/>,
/// in one step. The target is clamped to the queue. Jobs carry no id, so <paramref name="DesignId"/> and
/// <paramref name="ComponentId"/> (the crate a mount names, null for an assemble) must match the job at
/// <paramref name="QueueIndex"/>; if the queue changed since the client read it, the command is refused.</summary>
public sealed record MoveConstructionJobToIndexCommand(
    int TargetEntityId,
    int QueueIndex,
    int TargetIndex,
    string DesignId,
    int? ComponentId = null) : GameCommand(TargetEntityId);

/// <summary>Remove the job at <paramref name="QueueIndex"/> from the local-construction queue. As with the moves,
/// <paramref name="DesignId"/> and <paramref name="ComponentId"/> must match that job, or the command is refused.</summary>
public sealed record RemoveConstructionJobCommand(
    int TargetEntityId,
    int QueueIndex,
    string DesignId,
    int? ComponentId = null) : GameCommand(TargetEntityId);

#endregion
