namespace Pulsar4X.Api;

/// <summary>
/// A lightweight 3D vector for the API boundary, so the contracts assembly stays free of engine
/// math types. Values are in the same units the engine uses for the field in question.
/// </summary>
public readonly record struct Vec3(double X, double Y, double Z);

/// <summary>How a snapshot entity relates to the requesting faction (drives colouring/visibility on the client).</summary>
public enum OwnerRelation
{
    Owned,
    Friendly,
    Neutral,
    Hostile,
    Unknown,
}

/// <summary>
/// How one faction treats another. Stored per viewer; a missing entry means Hostile.
/// Allied and Friendly both project as <see cref="OwnerRelation.Friendly"/>.
/// </summary>
public enum FactionStance
{
    Hostile,
    Neutral,
    Friendly,
    Allied,
}

/// <summary>
/// What a faction already knew about a new sensor contact when it was logged. A contact with none of these (a new ship of a
/// hostile, neutral or unmet faction, or of nobody) pauses the clock whenever new contacts do. Each trait is a reason not to,
/// unless the player asks for it (<see cref="SetContactPauseCommand"/>).
/// </summary>
[Flags]
public enum ContactTraits
{
    None = 0,
    /// <summary>The faction has detected this same entity before, in any system.</summary>
    Known = 1,
    /// <summary>The faction's stance toward the owner is Friendly or Allied.</summary>
    Friendly = 2,
}

/// <summary>
/// What one faction has granted another. Stored on the granter, keyed by the receiver.
/// A missing entry means nothing is granted. The two directions may differ.
/// </summary>
[Flags]
public enum FactionGrants
{
    None = 0,
    Trade = 1,
    Positions = 2,
    Geo = 4,
    Grav = 8,
    Research = 16,
    /// <summary>The granter's sensor contacts and ghosts show on the receiver's map. A lock still needs a contact of its own.</summary>
    Sensors = 32,
}

/// <summary>Broad classification of an entity for list grouping and icons. The client maps this to its
/// own display enum/short-names.</summary>
public enum BodyKind
{
    Unknown,
    Star,
    Planet,
    DwarfPlanet,
    Moon,
    Asteroid,
    Comet,
    Colony,
    Ship,
}

/// <summary>
/// Marker for a bespoke, serializable, faction-scoped projection of one aspect of an entity — the
/// read-model counterpart of an engine DataBlob. The server only populates the views a faction is
/// allowed to observe. Concrete views are added incrementally as the read surface is ported.
/// </summary>
public interface IComponentView { }

/// <summary>
/// A faction-scoped snapshot of a single entity: identity plus whichever aspect views the
/// requesting faction may see. Deliberately mirrors the ergonomics of the engine's
/// <c>Entity.GetDataBlob&lt;T&gt;()</c> so porting client read-sites stays mechanical:
/// <c>entity.GetDataBlob&lt;PositionDB&gt;()</c> becomes <c>snapshot.GetView&lt;PositionView&gt;()</c>.
/// </summary>
public sealed class EntitySnapshot
{
    public int Id { get; init; }
    public int FactionId { get; init; }
    public OwnerRelation Relation { get; init; }
    public BodyKind Kind { get; init; }
    public IReadOnlyList<IComponentView> Views { get; init; } = Array.Empty<IComponentView>();

    // Indexed loops rather than LINQ: the client calls these for many entities every frame,
    // and OfType/Any allocated an iterator and an enumerator per call.
    public T? GetView<T>() where T : class, IComponentView
    {
        var views = Views;
        for (int i = 0; i < views.Count; i++)
            if (views[i] is T view)
                return view;
        return null;
    }

    public bool HasView<T>() where T : class, IComponentView => GetView<T>() != null;

    /// <summary>The same with this in the place of the view of its type.</summary>
    public EntitySnapshot With(IComponentView view) => new()
    {
        Id = Id, FactionId = FactionId, Relation = Relation, Kind = Kind,
        Views = Views.Select(v => v.GetType() == view.GetType() ? view : v).ToArray(),
    };
}

/// <summary>Minimal identity of a star system for lists/maps (cheap to enumerate).</summary>
public sealed record SystemSummary(string SystemId, string Name)
{
    /// <summary>The system's cosmetic place on the galaxy map (<see cref="SystemSnapshot.GalaxyX"/>); null when it has none.</summary>
    public double? GalaxyX { get; init; }
    public double? GalaxyY { get; init; }
}

/// <summary>
/// One ledger row. <see cref="Amount"/> is negative for an expense. <see cref="Count"/> is how many trades a Trade
/// row sums (the ledger combines a day's fills per item, counterparty and direction); 1 for every other row.
/// </summary>
public sealed record LedgerEntrySnapshot(DateTime Date, string Category, string Description, decimal Amount, int Count = 1);

/// <summary>
/// One assets valuation figure, credits, two ways: <see cref="Build"/> is build cost (embodied energy x credits per
/// kWh, no markup); <see cref="Market"/> is what the market asks for it. Where nothing has a market price (bank,
/// tech, part-built jobs) the two are equal.
/// </summary>
public sealed record AssetsValue(decimal Build, decimal Market)
{
    public static readonly AssetsValue Zero = new(0m, 0m);

    public static AssetsValue operator +(AssetsValue a, AssetsValue b) => new(a.Build + b.Build, a.Market + b.Market);
}

/// <summary>
/// Backlog 23, assets valuation: what a faction owns, each category at build cost and at market price
/// (docs/plans/assets-valuation.md). <see cref="Total"/> is the sum of the six categories, separately for build and
/// market. <see cref="Bank"/> is accrual: <see cref="LedgerBalance"/> less <see cref="AccruedWages"/> and
/// <see cref="AccruedLabCosts"/> (accrued this month, not billed yet). <see cref="PopulationHeadCount"/> is shown
/// beside it and is not valued yet, so it is not in the total.
/// </summary>
public sealed record AssetsValuationView(
    AssetsValue Bank,
    AssetsValue Ships,
    AssetsValue InstallationsAndComponents,
    AssetsValue Stockpiles,
    AssetsValue InProduction,
    AssetsValue Tech,
    AssetsValue Total,
    long PopulationHeadCount)
{
    /// <summary>The ledger balance (the Funds line), before the accrued liabilities.</summary>
    public decimal LedgerBalance { get; init; }

    /// <summary>Liability: crew and staff wages accrued this month and not billed yet.</summary>
    public decimal AccruedWages { get; init; }

    /// <summary>Liability: research lab costs accrued this month and not billed yet.</summary>
    public decimal AccruedLabCosts { get; init; }
}

/// <summary>
/// The player's faction/corporation: identity, current funds, and ledger rows newest first.
/// </summary>
public sealed record FactionSnapshot(
    string Name,
    string Abbreviation,
    decimal Funds,
    IReadOnlyList<LedgerEntrySnapshot> Transactions,
    IReadOnlyDictionary<string, bool> EventHaltSettings = null!,
    PauseReasonSnapshot? PauseReason = null)
{
    /// <summary>The contacts that pause the clock besides new unknown and hostile ones, when new contacts pause it at all.</summary>
    public ContactTraits ContactPauses { get; init; }

    /// <summary>
    /// Generated systems our ships entered for the first time, waiting for the player to name them, oldest first, each
    /// with the name it has now (the generated one). The client offers the first; <see cref="NameSystemCommand"/> answers it.
    /// </summary>
    public IReadOnlyList<SystemSummary> SystemsToName { get; init; } = Array.Empty<SystemSummary>();

    // ---- Crew pay (crew plan phase 5). Money in credits (cr). ----

    /// <summary>
    /// The ledger category name of a crew pay line, as in <see cref="LedgerEntrySnapshot.Category"/>. The pay
    /// processor accrues wages daily and books one such line for the player on the 1st of each game month (amount
    /// negative); NPC factions pay no wages yet.
    /// </summary>
    public const string WagesCategory = "Wages";

    /// <summary>People the faction pays: crew aboard its ships plus trained crew in its colony pools (academy students are not paid).</summary>
    public long CrewOnPayroll { get; init; }

    /// <summary>Wage per crew per day, cr (GameSettings.CrewWagePerDay, default 100). 0 for factions that do not pay (NPCs, and every faction in a game with no local human player).</summary>
    public decimal CrewWagePerDay { get; init; }

    /// <summary>Daily crew payroll, cr/day: <see cref="CrewOnPayroll"/> × <see cref="CrewWagePerDay"/>. 0 when the faction pays no wages.</summary>
    public decimal PayrollPerDay { get; init; }

    /// <summary>Research labs' running cost, cr/day: the labs that research today (a queued tech and points to spend).</summary>
    public decimal LabCostsPerDay { get; init; }

    /// <summary>All daily running costs, cr/day: <see cref="PayrollPerDay"/> + <see cref="LabCostsPerDay"/> + <see cref="StaffWagesPerDay"/> (multi-faction phase 6). Income is not forecast.</summary>
    public decimal RunningCostsPerDay { get; init; }

    /// <summary>
    /// Days until the spendable funds (funds less <see cref="AccruedThisMonth"/>) run out at <see cref="RunningCostsPerDay"/>,
    /// income not counted. Null when nothing costs anything (show "∞"); 0 when nothing is left to spend.
    /// </summary>
    public double? DaysUntilBroke { get; init; }

    // ---- Monthly billing: wages and research accrue daily and are billed once, on the 1st of each game month. ----

    /// <summary>Days in the current game month; the per-month rates below are the daily rates times this.</summary>
    public int DaysInMonth { get; init; } = 30;

    /// <summary>Crew payroll for the current game month, cr: <see cref="PayrollPerDay"/> × <see cref="DaysInMonth"/>.</summary>
    public decimal PayrollPerMonth { get; init; }

    /// <summary>Research labs' running cost for the current game month, cr: <see cref="LabCostsPerDay"/> × <see cref="DaysInMonth"/>.</summary>
    public decimal LabCostsPerMonth { get; init; }

    /// <summary>All running costs for the current game month, cr: <see cref="PayrollPerMonth"/> + <see cref="LabCostsPerMonth"/> + <see cref="StaffWagesPerMonth"/>.</summary>
    public decimal RunningCostsPerMonth { get; init; }

    /// <summary>
    /// Months until the spendable funds (funds less <see cref="AccruedThisMonth"/>) run out at <see cref="RunningCostsPerMonth"/>,
    /// income not counted. Null when nothing costs anything; 0 when nothing is left to spend.
    /// </summary>
    public double? MonthsUntilBroke { get; init; }

    /// <summary>When the month's wages and research are billed: the 1st of the next game month.</summary>
    public DateTime? NextPayday { get; init; }

    /// <summary>Wages plus research accrued this month and not yet billed, cr (positive, owed). Labs can only spend funds less this.</summary>
    public decimal AccruedThisMonth { get; init; }

    /// <summary>The wage part of <see cref="AccruedThisMonth"/>, cr.</summary>
    public decimal AccruedWagesThisMonth { get; init; }

    /// <summary>The research part of <see cref="AccruedThisMonth"/>, cr.</summary>
    public decimal AccruedResearchThisMonth { get; init; }

    // ---- Staff wages and tax (multi-faction phase 6). Money in credits (cr). ----

    /// <summary>The ledger category name of a staff wage line (and of a bloc's contract staff income).</summary>
    public const string StaffWagesCategory = "StaffWages";

    /// <summary>The ledger category name of standing army wages, billed on the 1st of each game month.</summary>
    public const string ArmyWagesCategory = "ArmyWages";

    /// <summary>The ledger category name of a bloc's monthly tax income.</summary>
    public const string TaxCategory = "Tax";

    /// <summary>Own staff at work across the faction's colonies (Employed).</summary>
    public long StaffOnPayroll { get; init; }

    /// <summary>Contract staff (commuters) the faction employs; their wage is paid into their bloc's funds.</summary>
    public long CommutersOnPayroll { get; init; }

    /// <summary>Average wage per employee per day, cr: GameSettings.StaffWagePerDay (default 2) × each colony's wage level,
    /// averaged over the staff (the game's wage when there are none). 0 when the faction pays no wages.</summary>
    public decimal StaffWagePerDay { get; init; }

    /// <summary>Staff and commuters × the game's staff wage × their colony's wage level, summed over colonies, cr/day.</summary>
    public decimal StaffWagesPerDay { get; init; }

    /// <summary><see cref="StaffWagesPerDay"/> × <see cref="DaysInMonth"/>, cr.</summary>
    public decimal StaffWagesPerMonth { get; init; }

    /// <summary>The staff wage part of <see cref="AccruedThisMonth"/>, cr.</summary>
    public decimal AccruedStaffWagesThisMonth { get; init; }

    /// <summary>Active soldiers on payroll across the faction's armies and troop transports.</summary>
    public long SoldiersOnPayroll { get; init; }

    /// <summary>Average daily wage per active soldier, cr (includes +25% billeting surcharge for soldiers over base housing capacity).</summary>
    public decimal ArmyWagePerDay { get; init; }

    /// <summary>Total standing army wages per day, cr.</summary>
    public decimal ArmyWagesPerDay { get; init; }

    /// <summary><see cref="ArmyWagesPerDay"/> × <see cref="DaysInMonth"/>, cr.</summary>
    public decimal ArmyWagesPerMonth { get; init; }

    /// <summary>The standing army wage part of <see cref="AccruedThisMonth"/>, cr.</summary>
    public decimal AccruedArmyWagesThisMonth { get; init; }

    /// <summary>Tax income per month (blocs only: residents × GameSettings.BlocTaxPerPersonPerMonth), cr; 0 for others.</summary>
    public decimal TaxIncomePerMonth { get; init; }

    /// <summary>Funds a bloc keeps back before it bids: three months of running costs, cr (0 for factions that don't bid).</summary>
    public decimal BidReserve { get; init; }

    /// <summary>Total of the last day's Wages lines, cr (negative, an expense). 0 when none was booked.</summary>
    public decimal LastWages { get; init; }

    /// <summary>Date of the last Wages line; null when none was booked.</summary>
    public DateTime? LastWagesDate { get; init; }

    /// <summary>True when <see cref="Funds"/> is below 0.</summary>
    public bool FundsNegative { get; init; }

    /// <summary>
    /// True while spending is blocked because funds are negative: research, market, fuel, intel and shipment
    /// buys, lot offers, building, launches and new academy courses. The player only; income is never blocked.
    /// </summary>
    public bool SpendingBlocked { get; init; }

    /// <summary>
    /// What the block stops, for the negative-balance banner: "Research", "Market buys", "Fuel buys", "Intel buys",
    /// "Shipment buys", "Lot offers", "Construction", "Launches", "Academy courses". Empty when not blocked.
    /// </summary>
    public IReadOnlyList<string> BlockedSpending { get; init; } = Array.Empty<string>();

    /// <summary>Backlog 23: the faction's assets valuation for the ledger window. Null when it could not be appraised.</summary>
    public AssetsValuationView? AssetsValuation { get; init; }
}

/// <summary>Shared text for things held because the faction's funds are negative (crew plan phase 5).</summary>
public static class FundsText
{
    public const string PausedFundsNegative = "Paused: funds negative";
}

/// <summary>
/// Why the clock stopped for this faction: the first event or one-shot order pause since time last
/// resumed. <see cref="OthersCount"/> is how many more pauses came after it. Null for a plain
/// player pause or while time runs. <see cref="EventType"/> is the engine name, as in <see cref="LogEvent"/>.
/// </summary>
public sealed record PauseReasonSnapshot(
    string EventType,
    string Message,
    DateTime StarDate,
    int? EntityId = null,
    string? EntityName = null,
    string? SystemId = null,
    string? OrderName = null,
    int OthersCount = 0);

/// <summary>
/// One other faction. <see cref="Stance"/> and <see cref="GrantedByViewer"/> are this viewer's.
/// <see cref="TheirStance"/> and <see cref="GrantedToViewer"/> are theirs, shown and not editable.
/// </summary>
public sealed record FactionStanceRow(
    int FactionId,
    string Name,
    FactionStance Stance,
    FactionGrants GrantedByViewer = FactionGrants.None,
    FactionGrants GrantedToViewer = FactionGrants.None,
    FactionStance TheirStance = FactionStance.Hostile);

/// <summary>A bulk, faction-scoped snapshot of one star system at a point in time.</summary>
public sealed record SystemSnapshot
{
    public string SystemId { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime DateTime { get; init; }
    public IReadOnlyList<EntitySnapshot> Entities { get; init; } = Array.Empty<EntitySnapshot>();

    /// <summary>
    /// The system's cosmetic galaxy-map position (from GalaxyGraph.CosmeticPosition, in graph units). Display only.
    /// Null when the system is not part of a galaxy graph.
    /// </summary>
    public double? GalaxyX { get; init; }
    public double? GalaxyY { get; init; }
}

// --------------------------------------------------------------------------------------------
// Example views. These establish the pattern; the full ~55-view read surface is ported area by
// area in a later phase. Each view is a small serializable record carrying only display-ready data.
// --------------------------------------------------------------------------------------------

public sealed record NameView(string Name) : IComponentView;

public sealed record PositionView(Vec3 AbsolutePosition, Vec3 RelativePosition, int? ParentId) : IComponentView;

/// <summary>
/// A ghost contact predicted to move in a straight line (it was last seen in warp, or coasting): it was at
/// <paramref name="RelativePosition"/> from its parent at <paramref name="Epoch"/>, moving at <paramref name="Velocity"/>, m/s.
/// One on an orbit has an <see cref="OrbitView"/> instead.
/// </summary>
public sealed record LinearMotionView(Vec3 RelativePosition, Vec3 Velocity, int? ParentId, DateTime Epoch) : IComponentView;

public sealed record OrbitView(
    double SemiMajorAxisKm,
    double Eccentricity,
    double OrbitalPeriodSeconds,
    int? ParentId) : IComponentView
{
    // The full Keplerian element set (engine units: metres, radians), so the client can propagate
    // positions itself between pushes rather than the server streaming them every tick.
    public double SemiMajorAxisM { get; init; }
    public double InclinationRad { get; init; }
    public double LongitudeOfAscendingNodeRad { get; init; }
    public double ArgumentOfPeriapsisRad { get; init; }
    public double MeanAnomalyAtEpochRad { get; init; }
    public double MeanMotionRadPerSec { get; init; }
    public DateTime Epoch { get; init; }
    /// <summary>μ = G(M+m) in m³/s².</summary>
    public double StandardGravParameter { get; init; }

    /// <summary>The orbit parent's sphere-of-influence radius (metres), for clipping hyperbolic
    /// trajectories; 0 when the orbit has no parent.</summary>
    public double ParentSoiRadiusM { get; init; }

    /// <summary>The orbiting entity's own sphere-of-influence radius (metres), for maneuver
    /// targeting and encounter prediction; 0 when not computable.</summary>
    public double SoiRadiusM { get; init; }
}

/// <summary>
/// Shuttle job: a ship with a shuttlebay that is moving cargo now (it has a running cargo transfer), for the map to draw its
/// shuttles flying to <paramref name="PartnerId"/> and back. Owner only. View data only: nothing here changes the transfer.
/// </summary>
/// <param name="PartnerId">The other end of the transfer (a ship, colony or crate).</param>
/// <param name="PartnerPositionId">Where the shuttles fly to: the partner, or a colony's planet.</param>
/// <param name="PartnerRadiusM">How far from <paramref name="PartnerPositionId"/>'s centre the shuttles stop: a planet's radius,
/// half a ship's length, 0 for anything else.</param>
/// <param name="Progress">Share of the transfer's mass moved, 0..1; null when it cannot be measured (a top-up past its order).</param>
/// <param name="TotalKg">Mass the transfer moves, kg.</param>
/// <param name="RateKgPerSec">Both ends' transfer rate together now (each end's bays, crew and range), kg/s.</param>
/// <param name="OwnRateKgPerSec">This ship's own share of <paramref name="RateKgPerSec"/>, kg/s.</param>
/// <param name="BayVolumeM3">The ship's shuttlebays together, m³.</param>
public sealed record CargoShuttleView(
    int PartnerId,
    int PartnerPositionId,
    double PartnerRadiusM,
    double? Progress,
    double TotalKg,
    double RateKgPerSec,
    double OwnRateKgPerSec,
    double BayVolumeM3) : IComponentView
{
    /// <summary>Shuttlebay rework 1219: true when the transfer moves only fuel (visiting shuttles hover at a fuel tank, not a cargo hatch).</summary>
    public bool Fuel { get; init; }

    /// <summary>
    /// Refuel animation 1222: true when a fuel-only transfer runs beside other cargo with the same partner (a fuel top-off while
    /// loading or unloading): some shuttles refuel at the fuel tanks' nodes, the rest go to the cargo hatches. The two together are
    /// one view (their masses summed); <see cref="Fuel"/> is then false.
    /// </summary>
    public bool FuelAlongside { get; init; }

    /// <summary>Every good the transfer moves, as ordered (the cargo manifest beside the camera follow).</summary>
    public IReadOnlyList<CargoManifestLine> Manifest { get; init; } = Array.Empty<CargoManifestLine>();
}

/// <summary>One good of a transfer: <paramref name="Units"/> of it weighing <paramref name="Kg"/>, going aboard the ship
/// (<paramref name="ToShip"/>) or off it to the other end.</summary>
public sealed record CargoManifestLine(string Name, long Units, double Kg, bool ToShip);

/// <summary>
/// Prefab drop pods exit 1219: a ship's drop pods leaving it and falling to the colony below, for the system map (view data only;
/// owner only). One stream per drop still in the air.
/// </summary>
public sealed record DropPodExitView(IReadOnlyList<DropPodStreamView> Streams) : IComponentView;

/// <summary>
/// One drop's pods as the map draws them: <paramref name="Drawn"/> of its <paramref name="Pods"/> pods leave the ship one every
/// <paramref name="GapS"/> game seconds from <paramref name="StartedAt"/>, each falling for <paramref name="FlightS"/> toward
/// <paramref name="PlanetId"/> (the colony's planet; <paramref name="PlanetRadiusM"/> its radius), through the air when
/// <paramref name="Atmosphere"/> (reentry glow), else on retro-rockets. <paramref name="Running"/> while the transfer is still on.
/// One way: a pod never comes back up.
/// </summary>
public sealed record DropPodStreamView(int ColonyId, int PlanetId, double PlanetRadiusM, bool Atmosphere, int Pods, int Drawn,
    DateTime StartedAt, double GapS, double FlightS, bool Running)
{
    /// <summary>What the drop's pods carry, all of them together.</summary>
    public IReadOnlyList<CargoManifestLine> Manifest { get; init; } = Array.Empty<CargoManifestLine>();
}

/// <summary>
/// Cargo planes 1222: goods this colony sent to another colony on its body, shown as cargo planes flying between them (view data
/// only; the goods arrived when the move was made). One flight per move whose planes are not all home yet.
/// </summary>
public sealed record CargoPlaneFlightsView(IReadOnlyList<CargoPlaneFlightView> Flights) : IComponentView;

/// <summary>
/// One move's planes, as <see cref="CargoPlaneSchedule"/> flies them: <paramref name="Planes"/> planes, each flying
/// <paramref name="RoundTrips"/> round trips of <paramref name="LegS"/> a leg from <paramref name="StartedAt"/>, between this colony and
/// <paramref name="ToColonyId"/> on <paramref name="PlanetId"/>.
/// </summary>
public sealed record CargoPlaneFlightView(int FromColonyId, int ToColonyId, int PlanetId, double PlanetRadiusM, DateTime StartedAt,
    double LegS, int Planes, int RoundTrips, double Kg);

/// <summary>Newtonian-thrust movement: the current trajectory (as orbital elements around the
/// SOI parent) plus the maneuver state, for drawing the trajectory and thrust vector.</summary>
public sealed record NewtonMoveView(
    int? SoiParentId,
    double SoiRadiusM,
    Vec3 CurrentVectorMps,
    Vec3 ManeuverDeltaVMps,
    double ThrustNewtons,
    OrbitView Trajectory) : IComponentView
{
    /// <summary>The engine is firing now (a manoeuvre is set and its time has come): the map draws the plume only then.
    /// View data only.</summary>
    public bool Burning { get; init; }

    /// <summary>How hard the engines are firing now, as a share of the ship's full thrust: 0 when they are idle (not
    /// <see cref="Burning"/>), 1 at full thrust, between for a throttled burn (a low-thrust spiral short of power). The map
    /// scales the engine plumes by it. View data only.</summary>
    public double ThrottleFraction { get; init; }

    /// <summary>The engines' fuel (cargo id, e.g. "methalox"); null when unknown. The map tints the plume by it. View data only.</summary>
    public string? Propellant { get; init; }

    /// <summary>When the manoeuvre's engines light (game time); default (<see cref="DateTime.MinValue"/>) when unknown, read as
    /// already lit. The map turns the ship's nose to <see cref="ManeuverDeltaVMps"/> a little before this. View data only.</summary>
    public DateTime BurnStartsAt { get; init; }
}

/// <summary>Simplified newtonian movement: the current trajectory around the SOI parent.</summary>
public sealed record NewtonSimpleMoveView(
    int? SoiParentId,
    double SoiRadiusM,
    OrbitView CurrentTrajectory) : IComponentView
{
    /// <summary>The burn's thrust direction and size now (m/s, SOI-parent frame, world axes): the change in velocity from the
    /// start trajectory to the target one, turned with the ship as it moves round the parent since the burn's node. Zero once
    /// the burn has finished or failed. The map points the ship's nose along it. View data only.</summary>
    public Vec3 BurnDeltaVMps { get; init; }

    /// <summary>When the burn's engines light (game time). View data only.</summary>
    public DateTime BurnStartsAt { get; init; }

    /// <summary>The manoeuvre's burn is running now (its time has come, not complete or failed): the map draws the plume only
    /// then. View data only.</summary>
    public bool Burning { get; init; }

    /// <summary>How hard the engines are firing now, as a share of full thrust: 1 while <see cref="Burning"/> (the burn takes
    /// the engines' full fuel rate), else 0. The map scales the engine plumes by it. View data only.</summary>
    public double ThrottleFraction { get; init; }

    /// <summary>The engines' fuel (cargo id, e.g. "methalox"); null when unknown. The map tints the plume by it. View data only.</summary>
    public string? Propellant { get; init; }
}

/// <summary>
/// The path ahead of a ship across sphere-of-influence crossings, for the map's predicted trajectory (drawn for the
/// selected ship only). Owner only. View data only.
/// <paramref name="Legs"/> are in time order: the first is the conic the ship flies now (or the planned departure conic
/// while a transfer waits for its window) up to the first crossing; each later leg is the conic in the next sphere.
/// <paramref name="Crossings"/>[i] ends <paramref name="Legs"/>[i]. <paramref name="TargetId"/> is the transfer's target,
/// null for an unscripted escape.
/// </summary>
public sealed record PredictedTrajectoryView(
    IReadOnlyList<PredictedLegView> Legs,
    IReadOnlyList<SoiCrossingView> Crossings,
    int? TargetId) : IComponentView
{
    /// <summary>The burns along the path, in time order (departure, mid-course correction, capture, or one running now).</summary>
    public IReadOnlyList<PredictedBurnView> Burns { get; init; } = Array.Empty<PredictedBurnView>();
}

/// <summary>
/// A burn on a <see cref="PredictedTrajectoryView"/>: <paramref name="Label"/> ("Departure", "Mid-course correction",
/// "Capture", "Burning"), lit at <paramref name="At"/> and expected out at <paramref name="Until"/> (the same when its length
/// is not known), <paramref name="DeltaVMps"/> (0 when not known ahead), the unit thrust <paramref name="Direction"/> in the
/// leg parent's frame (zero when not known), on <see cref="PredictedTrajectoryView.Legs"/>[<paramref name="LegIndex"/>].
/// </summary>
public sealed record PredictedBurnView(string Label, DateTime At, DateTime Until, double DeltaVMps, Vec3 Direction, int LegIndex);

/// <summary>
/// One conic of a <see cref="PredictedTrajectoryView"/>, flown from <paramref name="From"/> to <paramref name="Until"/>.
/// <paramref name="Conic"/> is relative to its <see cref="OrbitView.ParentId"/>. It is drawn around
/// <paramref name="AnchorId"/>'s position now plus <paramref name="AnchorOffsetM"/>: a leg entered by falling into a body's
/// sphere is drawn around where that body will be at the crossing.
/// </summary>
public sealed record PredictedLegView(OrbitView Conic, DateTime From, DateTime Until, int AnchorId, Vec3 AnchorOffsetM);

/// <summary>
/// A sphere-of-influence crossing on a <see cref="PredictedTrajectoryView"/> at <paramref name="At"/>: the ship leaves
/// <paramref name="FromBodyId"/>'s sphere (<paramref name="Exit"/>) or falls into <paramref name="ToBodyId"/>'s. The point
/// is <paramref name="AnchorId"/>'s position now plus <paramref name="AnchorOffsetM"/>, on the line of the leg it ends.
/// </summary>
public sealed record SoiCrossingView(DateTime At, int FromBodyId, int ToBodyId, bool Exit, int AnchorId, Vec3 AnchorOffsetM);

/// <summary>Marks an in-flight projectile (missile).</summary>
public sealed record ProjectileView : IComponentView
{
    /// <summary>The entity this missile is guided at, or -1 when it has no guidance target.</summary>
    public int TargetId { get; init; } = -1;

    /// <summary>Length of the missile's body cylinder in metres (the size it is hit as); 0 when unknown.</summary>
    public double BodyLengthM { get; init; }

    /// <summary>Radius of the missile's body cylinder in metres; 0 when unknown.</summary>
    public double BodyRadiusM { get; init; }

    /// <summary>
    /// The design's plan-view casing outline (body cylinder and rounded nose, see <see cref="MissileNoseProfile"/>), missile
    /// frame (+X nose, +Y port), metres, centred on the missile, as flat x,y pairs, not closed, like
    /// <see cref="ShipView.HullOutlineM"/>. Null when the design is unknown (the map then draws a generic body from the size).
    /// The same array instance is shared by every missile of a design.
    /// </summary>
    public IReadOnlyList<double>? BodyOutlineM { get; init; }

    /// <summary>Lines across the casing where the design's sections meet (x,y0,x,y1 quads, missile frame); null with no outline. Shared per design.</summary>
    public IReadOnlyList<double>? SectionSeamsM { get; init; }

    /// <summary>The parts that show on the outside (the engine nozzle, fins), missile frame. Null with no outline. Shared per design.</summary>
    public IReadOnlyList<ExternalPartShape>? ExternalParts { get; init; }
}

/// <summary>
/// A burst of kinetic rounds (railgun, mass driver, autocannon) in flight, re-pushed each tick: its velocity (world
/// frame, m/s, for the tracer's direction), how many rounds it holds, what it is aimed at and the gun's name.
/// </summary>
public sealed record KineticSalvoView(Vec3 VelocityMs, int Rounds, int TargetId, string WeaponName) : IComponentView;

/// <summary>An in-flight beam: its current endpoints (metres), re-pushed each tick.</summary>
public sealed record BeamView(Vec3 StartPosition, Vec3 EndPosition) : IComponentView;

public sealed record MassVolumeView(double MassKg, double RadiusMetres, double DensityGramsPerCm3) : IComponentView
{
    /// <summary>Mass without fuel/cargo (kg).</summary>
    public double DryMassKg { get; init; }

    /// <summary>Mass of the hull this ship has in tow (kg), counted in <see cref="MassKg"/>: its engines push both. 0 with none.</summary>
    public double TowedMassKg { get; init; }
}

public sealed record BodyView(
    string BodyType,
    double GravityMetresPerSec2,
    double SurfaceTemperatureC,
    TimeSpan DayLength,
    double AxialTiltDegrees,
    string Tectonics,
    double MagneticFieldMicroTesla,
    bool SupportsPopulations,
    double RadiationLevel = 0,
    double AtmosphericDust = 0) : IComponentView
{
    /// <summary>Bond albedo, 0 to 1 (the share of starlight the body reflects); drives how bright the map draws it.</summary>
    public double Albedo { get; init; }

    /// <summary>The direction the north pole leans toward, degrees in the map plane from +X (<see cref="Surfaces.BodySpin"/>),
    /// worked out from the body's orbit; with the axial tilt and day length it sets how the map's globe turns.</summary>
    public double PoleAzimuthDeg { get; init; }
}

/// <summary>
/// The inputs of a body's generated surface (<see cref="Surfaces.BodySurface"/>), so the client draws the same surface the
/// engine's impact scenes read. Pure data: the client builds the surface itself.
/// </summary>
public sealed record BodySurfaceView(Surfaces.BodySurfaceParams Params) : IComponentView
{
    /// <summary>A premade colour map for the body (absolute path), drawn in place of the generated look while the "photo textures"
    /// setting is on; null when the body has none.</summary>
    public string? TexturePath { get; init; }
    /// <summary>A land/sea mask the generated surface follows (absolute path); null when the body has none.</summary>
    public string? MaskPath { get; init; }

    /// <summary>The body's rings (map-zoom item 6), or null; visual only.</summary>
    public Surfaces.BodyRings? Rings { get; init; }
}

/// <summary>A body's atmosphere; gas names are pre-resolved from game static data.</summary>
public sealed record AtmosphereView(
    double SurfaceTemperatureC,
    double PressureAtm,
    bool Hydrosphere,
    double HydrosphereExtentPercent)
    : IComponentView
{
    public IReadOnlyList<GasAmount> Composition { get; init; } = Array.Empty<GasAmount>();
}

public sealed record GasAmount(string Name, double Percent, string Id = "", double PartialPressureAtm = 0);

public sealed record StarView(
    string SpectralType,
    int SpectralSubDivision,
    string SpectralClass,
    string LuminosityClass,
    double SurfaceTemperatureC,
    double Luminosity,
    double AgeYears,
    double MinHabitableRadiusAu,
    double MaxHabitableRadiusAu,
    string LuminosityClassDescription = "") : IComponentView
{
    /// <summary>Ordinal of the spectral type (O,B,A,F,G,K,M,…), for icon styling.</summary>
    public int SpectralTypeIndex { get; init; }

    /// <summary>What kind of star it is in words ("White dwarf", "Red giant", "Pulsar"); empty for a main-sequence star.</summary>
    public string TypeDescription { get; init; } = "";

    /// <summary>False for a neutron star or black hole: the habitable radii mean nothing.</summary>
    public bool HasHabitableZone { get; init; } = true;

    /// <summary>True for a black hole: it is drawn as a dark disc.</summary>
    public bool IsBlackHole { get; init; }

    /// <summary>True for a black hole with glowing gas falling into it.</summary>
    public bool HasAccretionDisk { get; init; }

    /// <summary>True for a neutron star with sweeping beams.</summary>
    public bool IsPulsar { get; init; }

    /// <summary>A neutron star's time of one turn, seconds; 0 for any other star.</summary>
    public double SpinPeriodS { get; init; }

    /// <summary>Half the opening angle of a pulsar's beams, degrees.</summary>
    public double BeamHalfAngleDeg { get; init; }

    /// <summary>What a pulsar's beams or an accretion disk give off in X-rays and radio, Sun = 1. Not in <see cref="Luminosity"/>.</summary>
    public double HighEnergyLuminosity { get; init; }

    /// <summary>Peak emission wavelength from Wien's law, nanometers.</summary>
    public double PeakWavelengthNm { get; init; }

    /// <summary>A premade surface picture for the map's close-up (absolute path; null: generated from the star's type).</summary>
    public string? TexturePath { get; init; }

    /// <summary>The seed of the star's generated surface (granulation, spots).</summary>
    public int SurfaceSeed { get; init; }
}

/// <summary>
/// The values of every <c>PortraitRole</c> field. A role picks the uniform the Client draws on a person's portrait and follows the
/// person's current post: a navy or ground officer or a ship's seated captain is <see cref="Captain"/>; a civilian in a city-hall
/// chair is <see cref="Administrator"/>; the seated industry head is <see cref="IndustryHead"/>; the seated market head is
/// <see cref="MarketHead"/>; a scientist commander is <see cref="Scientist"/>; a lab technician is <see cref="LabTechnician"/>;
/// a hiring candidate is <see cref="Candidate"/>; any other civilian (a hired administrator nobody has seated, an unseated head)
/// is <see cref="Civilian"/>.
/// </summary>
public static class PortraitRoles
{
    public const string Captain = "captain";
    public const string Administrator = "administrator";
    public const string IndustryHead = "industry-head";
    public const string MarketHead = "market-head";
    public const string Scientist = "scientist";
    public const string LabTechnician = "lab-technician";
    public const string Civilian = "civilian";
    public const string Candidate = "candidate";

    /// <summary>All eight, in the spec's order.</summary>
    public static readonly IReadOnlyList<string> All =
        new[] { Captain, Administrator, IndustryHead, MarketHead, Scientist, LabTechnician, Civilian, Candidate };
}

public sealed record ColonyView(long Population, int? PlanetEntityId) : IComponentView
{
    /// <summary>How the colony's Spaceport and its shuttles are drawn.</summary>
    public SpaceportStyle SpaceportStyle { get; init; }

    /// <summary>
    /// Where the colony stands on its body, degrees: latitude, and longitude from the body's longitude 0 (the surface's own
    /// coordinates, which the map's globe turns with the body's spin and tilt). Null when the colony has no site.
    /// </summary>
    public double? SiteLatitudeDeg { get; init; }

    /// <inheritdoc cref="SiteLatitudeDeg"/>
    public double? SiteLongitudeDeg { get; init; }

    /// <summary>Per-species population breakdown (names resolved for the requesting faction).</summary>
    public IReadOnlyList<SpeciesPopulation> SpeciesPopulations { get; init; } = Array.Empty<SpeciesPopulation>();

    /// <summary>Owning faction only. How far a supply order reaches. One of <see cref="CommandSpanLabels"/>.</summary>
    public string CommandSpan { get; init; } = "";

    /// <summary>Owning faction only. The first chair at colony level or wider. -1 when that chair is empty or missing.</summary>
    public int AdministratorId { get; init; } = -1;

    /// <summary>Owning faction only. Null when the chair is empty or the colony has no chair.</summary>
    public string? AdministratorName { get; init; }

    /// <summary>The chair holder's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int AdministratorPortraitSeed { get; init; }

    /// <summary>The chair holder's <see cref="PortraitRoles"/> value (<c>administrator</c> while seated). Empty when there is no one in the post.</summary>
    public string AdministratorPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string AdministratorPortraitSpecies { get; init; } = "";

    /// <summary>Owning faction only. True when a colony-level chair exists, even if nobody sits it.</summary>
    public bool HasAdministrativePost { get; init; }

    /// <summary>Owning faction only. The seated industry head's entity id (a seat apart from the city-hall chair). -1 when the seat is empty.</summary>
    public int IndustryHeadId { get; init; } = -1;

    /// <summary>Owning faction only. The industry head's name. Null when the seat is empty.</summary>
    public string? IndustryHeadName { get; init; }

    /// <summary>Owning faction only. The seated market head's entity id (a seat apart from the chair and the industry seat). -1 when empty.</summary>
    public int MarketHeadId { get; init; } = -1;

    /// <summary>Owning faction only. The market head's name. Null when the seat is empty.</summary>
    public string? MarketHeadName { get; init; }

    /// <summary>
    /// Owning faction only. Why nobody can be seated as industry head: the colony has no working Industry seat in a Colony Admin.
    /// Null when it has one.
    /// </summary>
    public string? IndustrySeatRefusal { get; init; }

    /// <summary>Owning faction only. As <see cref="IndustrySeatRefusal"/>, for the market head and a Market seat.</summary>
    public string? MarketSeatRefusal { get; init; }

    /// <summary>The industry head's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int IndustryHeadPortraitSeed { get; init; }

    /// <summary>The industry head's <see cref="PortraitRoles"/> value (<c>industry-head</c> while seated). Empty when there is no one in the post.</summary>
    public string IndustryHeadPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string IndustryHeadPortraitSpecies { get; init; } = "";

    /// <summary>The market head's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int MarketHeadPortraitSeed { get; init; }

    /// <summary>The market head's <see cref="PortraitRoles"/> value (<c>market-head</c> while seated). Empty when there is no one in the post.</summary>
    public string MarketHeadPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string MarketHeadPortraitSpecies { get; init; } = "";

    /// <summary>
    /// Owning faction only. Trained crew waiting in this colony's pool, people. Academy crew courses graduate
    /// into it; launches draw from it; scrapped ships return to it.
    /// </summary>
    public long CrewPool { get; init; }

    /// <summary>Owning faction only. <see cref="CrewPool"/> by species. </summary>
    public IReadOnlyList<CrewPoolRow> CrewPoolBySpecies { get; init; } = Array.Empty<CrewPoolRow>();
}

/// <summary>Trained crew of one species in a colony pool, people.</summary>
public sealed record CrewPoolRow(string SpeciesName, long Trained);

/// <summary>Flagship or colony bridge span, as shown to the owning faction.</summary>
public static class CommandSpanLabels
{
    public const string Body = "Covers this body";
    public const string Well = "Covers this well";
    public const string System = "Covers this system";
    public const string Neighbor = "Covers this system and one jump";
    public const string Sector = "Covers this system and two jumps";
}

/// <summary>
/// A ship's or fleet's command state from the engine's one gate (docs/plans/bridge-levels-review.md): its level, both reaches,
/// who runs it, what limits it, and the gate's answer for each kind of order ("" when allowed, else the cause and the fix).
/// The UI greys and explains from this and keeps no rules of its own.
/// </summary>
public sealed record CommandView
{
    /// <summary>Automated, Helm, Ship, Well, System or Sector.</summary>
    public string Level { get; init; } = "";
    /// <summary>Who runs the unit: "Ship. The captain runs this ship."</summary>
    public string Line { get; init; } = "";
    /// <summary>What limits the reach and what would widen it. "Fleet reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."</summary>
    public string Limit { get; init; } = "";
    /// <summary>Survey and patrol reach, e.g. "this well".</summary>
    public string SurveyReach { get; init; } = "";
    /// <summary>Trade and haul reach, one step wider: e.g. "this system".</summary>
    public string TradeReach { get; init; } = "";
    public string PlottedRefusal { get; init; } = "";
    public string ShipGoalRefusal { get; init; } = "";
    public string FleetGoalRefusal { get; init; } = "";
    /// <summary>The Flag Bridge this unit carries (a ship) or that runs it (a fleet: flagship, else HQ). None when there is none.</summary>
    public string FlagRated { get; init; } = "None";
    public bool FlagWorking { get; init; }
    /// <summary>The ship or station that carries that Flag Bridge, where the Flag Officer and the autofill checkbox live.</summary>
    public int? FlagHolderId { get; init; }
    public string? FlagHolderName { get; init; }
    public int? FlagOfficerId { get; init; }
    public string? FlagOfficerName { get; init; }
    public int FlagOfficerRank { get; init; }
    public bool AutofillCaptains { get; init; }
    public int? HeadquartersId { get; init; }
    public string? HeadquartersName { get; init; }
}

/// <summary>
/// One officer seat. <paramref name="Role"/> is Captain, Sensors, Weapons or Engineering, or on a colony Market or Industry (its
/// civilian heads: seat them with <see cref="SeatMarketHeadCommand"/> and <see cref="SeatIndustryHeadCommand"/>). A role is run
/// from its one <paramref name="Active"/> seat; the others of that role are backups and give nothing until the active seat's room
/// is lost. Seats with the same <paramref name="RoomId"/> are in the same component.
/// </summary>
public sealed record OfficerSeatView(int SeatId, string RoomId, string RoomName, bool RoomWorking, string Role, bool Active)
{
    /// <summary>Null for an empty seat.</summary>
    public int? OfficerId { get; init; }
    public string? OfficerName { get; init; }
    /// <summary>The officer's points in the skill domain <see cref="Role"/> uses. 0 for an empty seat.</summary>
    public int SkillPoints { get; init; }
}

/// <summary>Owner only: the officer seats of a ship, station or colony, room by room. Absent when it has none.</summary>
public sealed record OfficerSeatsView(IReadOnlyList<OfficerSeatView> Seats) : IComponentView;

public sealed record SpeciesPopulation(string SpeciesName, long Population);

/// <summary>
/// One listed good at a logistics office. Stock is the office's cargo hold.
/// </summary>
public sealed record MarketGoodView(
    string CargoId, string Name,
    long Stock, long Reserve,
    long BuyQuantity, decimal Bid,
    long SellQuantity, decimal Ask,
    bool BuyerCantPay = false) : IComponentView;

/// <summary>The book a faction is allowed to see. The owner, or a viewer granted Trade.</summary>
public sealed record MarketView(
    int Capacity, IReadOnlyList<MarketGoodView> Goods) : IComponentView
{
    /// <summary>True when this faction owns the office and may post listings.</summary>
    public bool CanEdit { get; init; }

    /// <summary>False when the book is visible from one grant and the other side has not granted Trade.</summary>
    public bool ExchangeOpen { get; init; }

    /// <summary>Unlocked cargo the owner can add. Empty for a friendly viewer.</summary>
    public IReadOnlyList<MarketGoodChoice> Addable { get; init; } = Array.Empty<MarketGoodChoice>();

    /// <summary>The viewer's own colonies on the same body as this office (multi-faction phase 2). A buy into one
    /// of them settles at once with fee 0 and no haul ("Buy, delivered here"). Empty when none.</summary>
    public IReadOnlyList<int> SameBodyColonyIds { get; init; } = Array.Empty<int>();
}

/// <summary>One day's bucket at an office for one cargo id.</summary>
public sealed record PricePointView(
    DateTime Day, decimal Open, decimal High, decimal Low, decimal Close, long Volume,
    decimal Bid, decimal Ask, long Stock);

/// <summary>Daily buckets for one cargo id at an office, oldest first.</summary>
public sealed record MarketGoodHistoryView(string CargoId, IReadOnlyList<PricePointView> Days);

/// <summary>
/// Daily buckets only for days with events, oldest first. The client carries values forward across gaps.
/// Before the daily buckets (90 by default) come the office's rolled-up yearly, monthly and weekly buckets, each dated
/// its first day (GameSettings.Retention.MarketPriceHistory). At most MaxGoodsInView goods (the goods with the most recent activity).
/// </summary>
public sealed record MarketHistoryView(IReadOnlyList<MarketGoodHistoryView> Goods) : IComponentView;

/// <summary>A cargo id the owner may add to their book.</summary>
public sealed record MarketGoodChoice(string CargoId, string Name)
{
    /// <summary>True for a component or installation (it can be recycled, so it can take an IndustryMax); false for minerals and processed materials.</summary>
    public bool IsRecyclable { get; init; }
}

/// <summary>
/// One intel row a faction is allowed to see on an office.
/// A haul row (<see cref="IntelKind.Haul"/>) is a sealed shipment: <c>Ask</c> is the freight fee, <c>ClaimantId</c> is
/// the carrying ship or -1, and <c>SourceName</c> / <c>DestName</c> name the two colonies.
/// </summary>
public sealed record IntelRowView(
    IntelKind Kind,
    string Subject,
    string Name,
    string ResultTag,
    decimal Ask,
    bool ForSale,
    bool OwnedByViewer,
    string? SystemId,
    int ClaimantId = -1,
    string? SourceName = null,
    string? DestName = null) : IComponentView;

/// <summary>A finished secret the office owner may list. Empty for a friendly viewer.</summary>
public sealed record IntelCandidateView(
    IntelKind Kind,
    string Subject,
    string Name,
    string? SystemId);

/// <summary>The intel list on a logistics office. Owned and Friendly only. Separate from <see cref="MarketView"/>.</summary>
public sealed record IntelBookView(
    bool CanEdit,
    IReadOnlyList<IntelRowView> Rows,
    IReadOnlyList<IntelCandidateView> Candidates) : IComponentView;

/// <summary>A colony's infrastructure capacity (the limiter on its industrial output).</summary>
public sealed record InfrastructureView(
    long CapacityProvided,
    long CapacityRequired,
    long CapacityAvailable,
    double Efficiency,
    /// <summary>True once at least one infrastructure installation is physically present (even if
    /// disabled by environment tolerances) — the colony counts as established.</summary>
    bool HasInstalledInfrastructure = false,
    /// <summary>Survey-tree polish 1219: ground survey station layers ("crust", "mantle", "seabed")
    /// with at least one station physically installed on this colony.</summary>
    IReadOnlyList<string>? GroundSurveyStationLayers = null) : IComponentView;

/// <summary>
/// A colony's power grid. Power in kW, storage in kJ, the same units as ship energy.
/// Delivered = generation × grid efficiency. Each tier's Satisfaction scales the output of
/// what draws from it (industry, mining, research); Dispatched_kW is what the plants ran at
/// in the last daily pass.
/// </summary>
public sealed record ColonyPowerView(
    string EnergyTypeId,
    double Demand_kW,
    double Generation_kW,
    double Delivered_kW,
    double GridEfficiency,
    double StoreMax_kJ,
    double LifeSupport_kW,
    long LifeSupportColonists,
    IReadOnlyList<ColonyPowerConsumerRow> Consumers,
    IReadOnlyList<ColonyPowerPlantRow> Plants,
    IReadOnlyList<ColonyPowerTierRow> Tiers,
    IReadOnlyList<ColonyPowerFuelRow> Fuel,
    double Dispatched_kW = 0) : IComponentView
{
    public double Balance_kW => Delivered_kW - Demand_kW;

    /// <summary>One sample per daily pass, oldest first, up to 90 days.</summary>
    public IReadOnlyList<ColonyPowerSampleView> History { get; init; } = Array.Empty<ColonyPowerSampleView>();

    /// <summary>Life support per person, kW: <see cref="LifeSupport_kW"/> / <see cref="LifeSupportColonists"/>. 0 with no colonists.</summary>
    public double LifeSupportPerPerson_kW { get; init; }

    /// <summary>True when the world is sealed (colony cost above 0 for its people), so life support pays the hostility term.</summary>
    public bool LifeSupportSealed { get; init; }

    /// <summary>The life-support rate for the Power tab, e.g. "Garden world: 0.01 kW per person" or "Sealed world: 1.85 kW per person". Empty with no colonists.</summary>
    public string LifeSupportRateLabel { get; init; } = "";

    /// <summary>
    /// The batteries' rate, kJ/s (kW): + charging (energy going into the store, after the charge
    /// loss), - discharging. Average over the last daily pass.
    /// </summary>
    public double Battery_kW { get; init; }

    /// <summary>Stored over capacity, 0..1; 0 when there is no storage.</summary>
    public double StoredFraction { get; init; }

    /// <summary>Highest power the batteries take in, kW (before the charge loss). 0 with no storage.</summary>
    public double MaxCharge_kW { get; init; }

    /// <summary>Average power the batteries took in over the last daily pass, kW (before the charge loss). With solar farms
    /// a pass can both charge (by day) and discharge (by night); <see cref="Battery_kW"/> is the net of the two.</summary>
    public double BatteryCharge_kW { get; init; }

    /// <summary>Average power the batteries gave out over the last daily pass, kW.</summary>
    public double BatteryDischarge_kW { get; init; }

    /// <summary>Highest power the batteries give out, kW. 0 with no storage.</summary>
    public double MaxDischarge_kW { get; init; }

    /// <summary>
    /// Seconds until the store is full (Battery_kW &gt; 0) or empty (Battery_kW &lt; 0) at the
    /// current Battery_kW; null when idle or with no storage.
    /// </summary>
    public double? TimeToFullOrEmpty_s { get; init; }

    /// <summary>
    /// False until the colony's first daily power pass: until then the battery figures (and
    /// satisfaction) are estimates, so the UI can show "awaiting daily pass".
    /// </summary>
    public bool HasDispatched { get; init; }

    /// <summary>When the battery figures were last set by a daily pass; null before the first (and always on ships).</summary>
    public DateTime? LastDispatch { get; init; }

    /// <summary>
    /// Who gets delivered power first, top first. Consumer entries take grid power in this order;
    /// <see cref="PowerPriorityEntry.BatteryDischarge"/> lets the batteries cover the shortfall of every
    /// entry below it; <see cref="PowerPriorityEntry.BatteryCharge"/> charges from what is left at its place.
    /// Change it with <see cref="SetPowerPriorityCommand"/>. Empty only on a view built without it.
    /// </summary>
    public IReadOnlyList<PowerPriorityEntry> PriorityOrder { get; init; } = Array.Empty<PowerPriorityEntry>();
}

/// <summary>
/// One entry in a colony's power priority order (<see cref="ColonyPowerView.PriorityOrder"/>). The consumer
/// entries are the power tiers of the same name; the two battery entries are not tiers. Default order:
/// BatteryDischarge, LifeSupport, Control, Storage, Industry, Mining, Research, BatteryCharge.
/// </summary>
public enum PowerPriorityEntry
{
    LifeSupport = 1,
    Control = 2,
    Storage = 3,
    Industry = 4,
    Mining = 5,
    Research = 7,
    BatteryDischarge = 10,
    BatteryCharge = 11,
}

/// <summary>
/// One entry in a ship's power priority order (<see cref="ShipPowerView.PriorityOrder"/>). MustRun (life support,
/// warp and electric drives) is always first and always backed by the batteries; Loads are sensors and other
/// consumers. BatteryDischarge lets the batteries cover the shortfall of entries below it and above BatteryCharge;
/// BatteryCharge charges from what is left at its place. Default order: MustRun, BatteryDischarge, BatteryCharge, Loads.
/// </summary>
public enum ShipPowerPriorityEntry
{
    MustRun = 1,
    Loads = 2,
    BatteryDischarge = 10,
    BatteryCharge = 11,
}

/// <summary>One day of the grid. Generation is before grid loss; Delivered is what reached the facilities.</summary>
/// <remarks>Charge_kW is the day's average power into the batteries (from the grid, before loss); Discharge_kW what they gave.</remarks>
public sealed record ColonyPowerSampleView(DateTime Date, double Demand_kW, double Generation_kW, double Delivered_kW, double Stored_kJ,
    double Charge_kW = 0, double Discharge_kW = 0,
    IReadOnlyDictionary<string, double>? Made_kW = null, IReadOnlyDictionary<int, double>? Used_kW = null);

/// <summary>A stretch of a ship's time with what each kind of source made, the batteries gave and each kind of load got, kW.</summary>
public readonly record struct ShipPowerSampleView(DateTime From, DateTime To, double Solar, double Isotopes, double Reactor, double Cells, double Batteries,
    double LifeSupport, double Engines, double Sensors, double OtherLoads);

/// <summary>
/// One consumer line. Tier is the display name; TierRank 1 is served first. A production facility
/// draws what its jobs' build energy needs, up to Nameplate_kW; other lines draw their nameplate.
/// </summary>
public sealed record ColonyPowerConsumerRow(string DesignId, string Name, string Tier, int TierRank, int Count, double Draw_kW,
    double Nameplate_kW = 0);

/// <summary>One generation or storage line. Kind is "Fuel", "Solar" or "Battery".</summary>
/// <summary>One generation or storage line of a colony grid. Output_kW is what it gives now (a solar farm: its average over
/// the coming day), Nameplate_kW its full output (a solar farm: with the sun up). Status, solar farms only: day or night at
/// the colony and when that changes, e.g. "Day, sets in 5.2 h" or "Night (occluded), dawn in 9.4 d".</summary>
public sealed record ColonyPowerPlantRow(
    string DesignId, string Name, string Kind, int Count, double Output_kW, double Nameplate_kW,
    string? FuelName, double FuelAtFull_kgPerDay, double Store_kJ, string? Note, string? Status = null,
    double? ActualOutput_kW = null);

/// <summary>Demand in one priority tier, and the share of it the grid supplies (0..1).</summary>
/// <summary>
/// A colony's workforce (multi-faction phase 5, plan §7.1 / §7.6): residents at work vs civilians, contract staff
/// from same-body blocs, and staffing by priority tier. Staff counts are people.
/// </summary>
public sealed record WorkforceView : IComponentView
{
    /// <summary>Σ CrewReq × count over enabled installations.</summary>
    public long Required { get; init; }
    /// <summary>Own residents at work.</summary>
    public long Employed { get; init; }
    /// <summary>Contract staff from blocs on the same body (they stay bloc residents).</summary>
    public long Commuters { get; init; }
    /// <summary>Residents not at work: the academy, recruitment and NPC crews draw only from these.</summary>
    public long Civilians { get; init; }
    /// <summary>Wanted headcount (own + contract); equals Required unless the player set one.</summary>
    public long Target { get; init; }
    /// <summary>True when the player set a target below or above Required.</summary>
    public bool TargetSet { get; init; }
    /// <summary>The colony's wage level, a multiple of <see cref="BaseStaffWagePerDay"/> (0 to 3 in steps of 0.1; 1 is the baseline).</summary>
    public double WageLevel { get; init; } = 1;
    /// <summary>The faction's staff wage per employee per day at wage level 1, cr (0 when it pays no wages).</summary>
    public decimal BaseStaffWagePerDay { get; init; }
    /// <summary>This colony's staff wage per employee per day, cr: <see cref="BaseStaffWagePerDay"/> × <see cref="WageLevel"/> (own staff and commuters alike).</summary>
    public decimal StaffWagePerDay { get; init; }
    /// <summary>(Employed + Commuters) × wage × days in the month, cr.</summary>
    public decimal StaffWagesPerMonth { get; init; }
    public IReadOnlyList<WorkforceTierRow> Tiers { get; init; } = Array.Empty<WorkforceTierRow>();
    public IReadOnlyList<WorkforceFacilityRow> Facilities { get; init; } = Array.Empty<WorkforceFacilityRow>();
    /// <summary>One row per other faction with a colony on this body: its labour pool and this colony's contract.</summary>
    public IReadOnlyList<WorkforceContractRow> Contracts { get; init; } = Array.Empty<WorkforceContractRow>();
}

/// <summary>
/// A colony's food, water and satisfaction (multi-faction phase 7a, plan §7.4). Habitable worlds draw nothing
/// (days are null). Shortage day counts from the first short day; deaths start on day 90.
/// </summary>
public sealed record ColonyNeedsView : IComponentView
{
    public double FoodPerDay { get; init; }
    public double WaterPerDay { get; init; }
    public long FoodStock { get; init; }
    public long WaterStock { get; init; }
    /// <summary>Days of food at today's use; null when the colony eats nothing from stock.</summary>
    public double? FoodDaysOfStock { get; init; }
    public double? WaterDaysOfStock { get; init; }
    /// <summary>"Supplied", "Short" (days 0-29), "Declining" (30-89) or "Dying" (90 on).</summary>
    public string ShortageState { get; init; } = "Supplied";
    /// <summary>Whole days into the shortage; null when supplied.</summary>
    public int? ShortageDay { get; init; }
    public bool FoodShort { get; init; }
    public bool WaterShort { get; init; }
    /// <summary>Fully supplied days since the last short day (10 resets the clock).</summary>
    public int SuppliedDays { get; init; }
    public long DeathsTotal { get; init; }
    public long LeftTotal { get; init; }
    /// <summary>0..100; moves 20 % toward the target every 30 days.</summary>
    public double Satisfaction { get; init; } = 60;
    public double SatisfactionTarget { get; init; } = 60;
    /// <summary>Growth multiplier 0.5 + S/100 (0 growth while short).</summary>
    public double GrowthFactor { get; init; } = 1;
    /// <summary>Industry, mining and research multiplier (0.9 below 20, 1.05 above 80).</summary>
    public double OutputFactor { get; init; } = 1;

    // ---- Per-person rates (from the ColonyNeeds constants and the spice setting), for the Workforce tab. ----
    /// <summary>Water each person had yesterday and on average last month, kg a day (1 dying, 4 short, 10 comfort, up to 200).</summary>
    public double WaterPerPersonToday { get; init; }
    public double WaterPerPersonMonth { get; init; }
    /// <summary>Food a person eats and water a person draws at comfort a day, kg.</summary>
    public double FoodPerPersonPerDay { get; init; }
    public double WaterPerPersonPerDay { get; init; }
    /// <summary>Monthly wants per 1,000 people, kg.</summary>
    public double ConsumerGoodsPer1000PerMonth { get; init; }
    public double MedicalPer1000PerMonth { get; init; }
    public double LuxuryPer1000PerMonth { get; init; }
    /// <summary>The spice setting, kg per 1,000 people a month; filled whether or not the owner has spice yet.</summary>
    public double SpicePer1000PerMonth { get; init; }

    // ---- Phase 7b: consumer goods, medical supplies and luxuries (kg; monthly wants per 1,000 people). ----
    /// <summary>Average kg a day wanted (monthly want / 30): 2, 1 and 0.5 kg per 1,000 people a month.</summary>
    public double ConsumerGoodsPerDay { get; init; }
    public double MedicalPerDay { get; init; }
    public double LuxuryPerDay { get; init; }
    public long ConsumerGoodsStock { get; init; }
    public long MedicalStock { get; init; }
    public long LuxuryStock { get; init; }
    /// <summary>Days of stock at the average want; null when the colony wants none (empty colony).</summary>
    public double? ConsumerGoodsDaysOfStock { get; init; }
    public double? MedicalDaysOfStock { get; init; }
    public double? LuxuryDaysOfStock { get; init; }
    /// <summary>Last month's want met in full: true met, false short, null before the first monthly draw.</summary>
    public bool? ConsumerGoodsMet { get; init; }
    public bool? MedicalMet { get; init; }
    public bool? LuxuryMet { get; init; }
    /// <summary>Convenience flags: <c>Met == false</c>.</summary>
    public bool ConsumerGoodsShort { get; init; }
    public bool MedicalShort { get; init; }
    public bool LuxuryShort { get; init; }
    /// <summary>Shortage-death multiplier: 0.5 while medical supplies are met, else 1.</summary>
    public double MedicalFactor { get; init; } = 1;
    /// <summary>Population growth multiplier from goods alone (consumer met ×1.10; medical met ×1.10, missing ×0.75); already part of <see cref="GrowthFactor"/>.</summary>
    public double GoodsGrowthFactor { get; init; } = 1;
    /// <summary>Migration destination rank multiplier: 1.2 while luxuries are met, × the wage level pull (0.5 + level / 2) when the owner pays wages.</summary>
    public double LuxuryMigrationPull { get; init; } = 1;
    /// <summary>The satisfaction target itemised for a tooltip: Base 50, then each term (food/water short, goods, wages, overcrowding).</summary>
    public IReadOnlyList<SatisfactionPartView> SatisfactionParts { get; init; } = Array.Empty<SatisfactionPartView>();

    // ---- Spice (backlog item 17, docs/plans/canopus-spice.md): a bonus when met, no penalty when short. ----
    /// <summary>The owner has spice as cargo (Spice Harvesting researched). The spice want fields stay 0/null until then.</summary>
    public bool SpiceKnown { get; init; }
    /// <summary>Average kg a day wanted (monthly want / 30).</summary>
    public double SpicePerDay { get; init; }
    public long SpiceStock { get; init; }
    public double? SpiceDaysOfStock { get; init; }
    /// <summary>Last month's spice want met; null before the first draw or while the owner has no spice.</summary>
    public bool? SpiceMet { get; init; }
    /// <summary>Satisfaction target bonus while spice is met (the setting, clamped to 0..the luxury goods bonus).</summary>
    public double SpiceBonus { get; init; }
    /// <summary>The owner knows a spice deposit on this colony's planet, so worms are a hazard here.</summary>
    public bool WormsHere { get; init; }
    /// <summary>Chance a day that worms strike this planet, 0..1.</summary>
    public double WormChancePerDay { get; init; }
    /// <summary>Share of a struck day's spice harvest that is lost, 0..1.</summary>
    public double WormOutputLoss { get; init; }
    /// <summary>Share of today's spice harvest kept: 1 on a calm day, 1 - <see cref="WormOutputLoss"/> when the worms strike.</summary>
    public double WormHarvestFactorToday { get; init; } = 1;
}

/// <summary>One line of the satisfaction target breakdown.</summary>
public sealed record SatisfactionPartView(string Label, double Delta);

/// <summary>
/// Multi-faction phase 8: a colony's crew market. Its own pool and listing, and the crew on offer from other
/// factions' colonies on the same body. The fee is per crew; the buyer pays it at once and the crew join the pool.
/// </summary>
public sealed record CrewMarketView : IComponentView
{
    /// <summary>Trained crew in this colony's pool.</summary>
    public long PoolTotal { get; init; }
    public bool Listed { get; init; }
    /// <summary>Crew this colony keeps back from the market.</summary>
    public long Reserve { get; init; }
    /// <summary>Crew this colony would sell now (listed pool above the reserve).</summary>
    public long SpareToSell { get; init; }
    /// <summary>This colony's fee per crew when it sells (the default, or its higher ask).</summary>
    public decimal Fee { get; init; }
    /// <summary>The lowest fee anyone may ask: 1.5 x <see cref="TuitionEquivalent"/>.</summary>
    public decimal DefaultFee { get; init; }
    /// <summary>The course months at the crew wage: what an academy graduate costs to make.</summary>
    public decimal TuitionEquivalent { get; init; }
    /// <summary>Share of the fee the seller banks (the rest is the transfer levy).</summary>
    public decimal SellerShare { get; init; }
    /// <summary>Crew on offer from other colonies on this body, with why each can or cannot be bought.</summary>
    public IReadOnlyList<CrewOfferView> Offers { get; init; } = Array.Empty<CrewOfferView>();
}

/// <summary>One crew listing: a seller colony's spare crew of one species. <see cref="Reason"/> is empty when it can be bought.</summary>
public sealed record CrewOfferView(
    int SellerColonyId, string SellerColonyName, int SellerFactionId, string SellerFactionName,
    int SpeciesId, string SpeciesName, long Available, decimal Fee, string Reason);

/// <summary>One staffing tier: what it needs and the staffed share (0..1). Tier rank 1 is staffed first.</summary>
public sealed record WorkforceTierRow
{
    public string Tier { get; init; } = "";
    public int TierRank { get; init; }
    public long Required { get; init; }
    public double Staffed { get; init; } = 1;
}

/// <summary>One installation design at the colony: enabled count, staff it needs, its tier and that tier's staffed share.</summary>
public sealed record WorkforceFacilityRow
{
    public string DesignId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Tier { get; init; } = "";
    public int TierRank { get; init; }
    public int Count { get; init; }
    public long Required { get; init; }
    public double Staffed { get; init; } = 1;
}

/// <summary>A bloc on the same body: its labour pool (5% of its people there, less contracted staff) and this colony's contract.</summary>
public sealed record WorkforceContractRow
{
    public int FactionId { get; init; }
    public string FactionName { get; init; } = "";
    /// <summary>A colony of that faction on this body, the counterparty for hire / relocate commands.</summary>
    public int ColonyId { get; init; }
    public long Contracted { get; init; }
    public long LabourPool { get; init; }
    /// <summary>False when relations are below Friendly (no contracts possible).</summary>
    public bool CanContract { get; init; }
}

public sealed record ColonyPowerTierRow(string Tier, int TierRank, double Demand_kW, double Satisfaction);

/// <summary>
/// One plant fuel: kg/day at the plants' current full output, kg burnt in the last daily pass,
/// kg in the stockpile, and the runway in days at the last day's burn (null when nothing burnt).
/// </summary>
public sealed record ColonyPowerFuelRow(string FuelId, string FuelName, double kgPerDay,
    double BurntLastDay_kg = 0, double Stock_kg = 0, double? RunwayDays = null);

/// <summary>The installations on a colony (or components on a ship), grouped by design.</summary>
public sealed record InstallationsView(IReadOnlyList<InstallationGroup> Installations) : IComponentView
{
    /// <summary>How heavy a ship the place can build and launch. Null on a ship that is not a station.</summary>
    public LaunchLimitView? LaunchLimit { get; init; }
}

public sealed record InstallationGroup(
    string DesignId,
    string Name,
    string TemplateName,
    string Description,
    int Count,
    int OperationalCount,
    /// <summary>Whether one of these can be uninstalled into the entity's cargo storage.</summary>
    bool CanStore)
{
    /// <summary>The heaviest ship its launch pads lift from this colony, kg. 0 when it has no ship pads.</summary>
    public double PadLimit_kg { get; init; }

    /// <summary>False when its launch pads are rated too low for low orbit here, so they launch no ships.</summary>
    public bool PadReachesOrbit { get; init; } = true;

    /// <summary>The heaviest hull its slip holds at this place, kg (infinite with no limit). 0 when it is no shipyard.</summary>
    public double SlipLimit_kg { get; init; }

    /// <summary>It hangs in orbit, so the body's climb does not limit it.</summary>
    public bool Orbital { get; init; }
}

/// <summary>
/// How heavy a ship a colony or a station can build and launch, by the engine's surface limits. With <see cref="OnSurface"/> false
/// (a station) there is no surface cap, and only <see cref="OrbitalSlip_kg"/> has a meaning.
/// </summary>
public sealed record LaunchLimitView(bool OnSurface)
{
    /// <summary>The body the colony stands on. Empty off a surface.</summary>
    public string BodyName { get; init; } = "";

    /// <summary>The climb from the ground to orbit, m/s: what sets <see cref="Factor"/>.</summary>
    public double ClimbDv_mps { get; init; }

    /// <summary>The delta-v a Spaceport must be rated for to reach low orbit, m/s.</summary>
    public double LowOrbitDv_mps { get; init; }

    /// <summary>What a rating for Earth is multiplied by here.</summary>
    public double Factor { get; init; } = 1;

    /// <summary>The most any ground slip or pad takes on Earth, kg.</summary>
    public double EarthCap_kg { get; init; }

    /// <summary>The most any ground slip or pad takes here, kg.</summary>
    public double BodyCap_kg { get; init; }

    public bool HasGroundYard { get; init; }

    /// <summary>The heaviest hull the largest ground slip holds, kg; <see cref="BodyCap_kg"/> with no ground shipyard.</summary>
    public double Slip_kg { get; init; }

    /// <summary>The largest slip of a shipyard in orbit, kg. 0 with none.</summary>
    public double OrbitalSlip_kg { get; init; }

    /// <summary>The heaviest ship the best launch pad that reaches orbit lifts, kg (the best rating when none does, see <see cref="ReachesOrbit"/>). 0 with no pad.</summary>
    public double Pad_kg { get; init; }

    /// <summary>False when the Spaceports here are all rated too low for low orbit, so nothing launches.</summary>
    public bool ReachesOrbit { get; init; } = true;

    /// <summary>The heaviest ship built and launched from the ground here, kg: the smaller of slip and pad. 0 when a yard, a pad or the reach is missing.</summary>
    public double Largest_kg => OnSurface && HasGroundYard && ReachesOrbit ? Math.Min(Slip_kg, Pad_kg) : 0;
}

/// <summary>
/// A colony's installations laid out on a surface strip (the engine's ColonyLayout), for the colony window's Layout tab.
/// Metres, top-down: +X east along the strip, +Y north, the strip centred on the origin.
/// </summary>
public sealed record ColonyLayoutView(double LengthM, double WidthM, IReadOnlyList<ColonyLotView> Lots, ColonySideView? Side = null,
    IReadOnlyList<ColonyRoadView>? Roads = null, ColonyRoadView? River = null) : IComponentView
{
    /// <summary>The colony's saved layout (engine ColonyLayoutDB), when it has one: what slice 5 draws in place of the strip above.</summary>
    public ColonySavedLayoutView? Saved { get; init; }
}

/// <summary>A point of the saved layout, colony frame metres: origin at the colony's site, +X east, +Y north.</summary>
public sealed record ColonyPointView(double X, double Y);

/// <summary>
/// A colony's saved layout, colony frame. <paramref name="Revision"/> changes with every change to it, for caches. Plots carry their turned
/// rectangles; roads are polylines (curved by many points) with straight bridge decks; rivers are middle lines with half widths; outlines are
/// the reserved ground of complexes, their growth corridors and clearance zones (owner only).
/// </summary>
public sealed record ColonySavedLayoutView(int Revision, IReadOnlyList<ColonyPlotView> Plots, IReadOnlyList<ColonyWayView> Roads,
    IReadOnlyList<ColonyWaterLineView> Rivers, IReadOnlyList<ColonyOutlineView> Outlines)
{
    /// <summary>The complexes' launch pads, each with its stored downrange heading, radians counter-clockwise from east (away from the runway).</summary>
    public IReadOnlyList<ColonyLaunchPadView> LaunchPads { get; init; } = Array.Empty<ColonyLaunchPadView>();
}

/// <summary>A launch pad of a complex, colony frame, and the heading launches leave it on.</summary>
public sealed record ColonyLaunchPadView(string ComplexId, ColonyPointView Position, double DownrangeRad);

/// <summary>
/// One plot: <paramref name="Status"/> Reserved, Queued, Built or Freed; its envelope (reserved ground) and, once claimed, its footprint, each a
/// rectangle about its centre turned to <c>HeadingRad</c> (radians counter-clockwise from east, along its length).
/// </summary>
public sealed record ColonyPlotView(string Id, string Status, string Role, string? ComplexId, string? InstallationId, string? DesignId,
    ColonyPointView Centre, double LengthM, double WidthM, double HeadingRad, ColonyPointView? FootprintCentre, double FootprintLengthM, double FootprintWidthM);

public sealed record ColonyBridgeView(ColonyPointView From, ColonyPointView To);

/// <summary>A road: <paramref name="Kind"/> Local, Main, Regional, Service or Taxiway; a rerouted regional road keeps its origin and destination.</summary>
public sealed record ColonyWayView(string Id, string Kind, double WidthM, IReadOnlyList<ColonyPointView> Points, IReadOnlyList<ColonyBridgeView> Bridges,
    ColonyPointView? Origin, ColonyPointView? Destination);

/// <summary>A river of the saved terrain (<paramref name="Kind"/> River, Frozen or Lava): its middle line and half width.</summary>
public sealed record ColonyWaterLineView(string Kind, double HalfWidthM, IReadOnlyList<ColonyPointView> Centre);

/// <summary>Reserved ground drawn as a faint outline: <paramref name="Kind"/> Complex, Corridor, Approach or LaunchCorridor.</summary>
public sealed record ColonyOutlineView(string Id, string Kind, IReadOnlyList<ColonyPointView> Polygon);

/// <summary>A piece of the layout's roads (or its river), as min/max metres in the plan; <paramref name="Bridge"/> where a road crosses the river.</summary>
public sealed record ColonyRoadView(double MinX, double MinY, double MaxX, double MaxY, bool Bridge);

/// <summary>
/// Prefab drop pods 1219: the last few drop-pod landings on a colony, oldest first, and the colony's game time now
/// (<paramref name="Now"/>), for the Layout tab's landing animation. Owner only.
/// </summary>
public sealed record DropPodLandingsView(DateTime Now, IReadOnlyList<DropPodLandingView> Landings) : IComponentView;

/// <summary>
/// A colony's passenger ledger (passengers and migration goal, 20 Dec 2026): people waiting here to leave, the colonists it
/// agreed to take in, its open jobs and migration pull (wages and luxuries), and plain words when nobody is moving. Migration
/// needs no Logistics Office; ships on the Passengers goal carry the people.
/// </summary>
public sealed record MigrationView(
    long Waiting,
    long Accepting,
    long OpenJobs,
    double Pull,
    string Status,
    IReadOnlyList<PassengerRouteView> Routes) : IComponentView;

/// <summary>
/// People waiting at a colony for one destination. <see cref="Pushed"/> leave because they do not fit (overcrowded, unhappy or
/// starving); <see cref="Voluntary"/> for better wages and open jobs. <see cref="Ships"/> are ships on the Passengers goal
/// flying this route now.
/// </summary>
public sealed record PassengerRouteView(int DestinationId, string DestinationName, string Species, long Pushed, long Voluntary, int Ships);

/// <summary>
/// One drop-pod salvo: <paramref name="Units"/> of <paramref name="Name"/> came down in <paramref name="Pods"/> pods at
/// <paramref name="At"/> (game time), aerobraking and on parachutes when <paramref name="Atmosphere"/>, else on retro-rockets;
/// <paramref name="Deployed"/> when they set themselves up (installed) for want of warehouse room. <paramref name="Seq"/> is unique per colony.
/// </summary>
/// <summary>
/// One drop-pod landing on a colony; <paramref name="Deployed"/> when it set itself up, <paramref name="People"/> when colonists came
/// down, <paramref name="Cargo"/> when cargo packed in drop pods came down and unpacked into the colony's stores.
/// </summary>
public sealed record DropPodLandingView(int Seq, DateTime At, string Name, long Units, int Pods, bool Atmosphere, bool Deployed, bool People = false,
    bool Cargo = false);

/// <summary>
/// The colony seen side-on, looking north (the engine's ColonySideCut, which is also its damage scene): every lot in one street
/// west to east, standing on the ground. Metres: X east, centred on the street's middle; Y up, 0 the ground's surface.
/// The ground is <paramref name="RegolithM"/> of regolith on bedrock down to -<paramref name="GroundDepthM"/>.
/// <paramref name="TopM"/> is the highest roof, <paramref name="BottomM"/> the deepest dig.
/// </summary>
public sealed record ColonySideView(double LengthM, double TopM, double BottomM, double RegolithM, double GroundDepthM, IReadOnlyList<ColonySideLotView> Lots);

/// <summary>
/// One lot in the side cut: <paramref name="Lot"/> is its index in <see cref="ColonyLayoutView.Lots"/>. It runs from
/// <paramref name="MinX"/> to <paramref name="MaxX"/>; each of its <paramref name="Cells"/> (columns) is drawn with
/// <paramref name="Pieces"/> and digs <paramref name="Cuts"/> out of the ground, both about the column's centre.
/// </summary>
public sealed record ColonySideLotView(int Lot, double MinX, double MaxX, double TopM, IReadOnlyList<ColonyCellView> Cells,
    IReadOnlyList<ColonyPieceView> Pieces, IReadOnlyList<ColonyPieceView> Cuts);

/// <summary>
/// A rectangle of a facility's side elevation about its column's centre (X east) and up from the ground (Y). <paramref name="Zone"/>
/// is the zone of the lot's <see cref="ColonyLotView.Zones"/> it belongs to (-1 for a cut); a <paramref name="Shell"/> is walls
/// <paramref name="WallM"/> thick round a hollow.
/// </summary>
public sealed record ColonyPieceView(int Zone, double MinX, double MinY, double MaxX, double MaxY, bool Shell = false, double WallM = 0);

/// <summary>
/// All installations of one design: a grid of <paramref name="Cells"/>, each one copy of the facility at
/// <paramref name="CellLengthM"/> x <paramref name="CellWidthM"/>, drawn with <paramref name="Zones"/> on the plan and with <see cref="Solids"/> in 3D.
/// (<paramref name="MinX"/>, <paramref name="MinY"/>, <paramref name="LengthM"/>, <paramref name="WidthM"/>) is the lot's rectangle.
/// </summary>
public sealed record ColonyLotView(
    string DesignId,
    string Name,
    string TemplateName,
    string Kind,
    int Count,
    int OperationalCount,
    double CellLengthM,
    double CellWidthM,
    double HeightM,
    double UnitMassKg,
    double MinX,
    double MinY,
    double LengthM,
    double WidthM,
    IReadOnlyList<ColonyCellView> Cells,
    IReadOnlyList<ColonyZoneView> Zones)
{
    /// <summary>One copy's 3D model, as the designer, the 3D layout and a siege have it (engine ColonySite3DBuilder). Empty for one with no zones or no mass yet.</summary>
    public IReadOnlyList<ColonySolidView> Solids { get; init; } = Array.Empty<ColonySolidView>();
}

/// <summary>
/// A solid of a facility's 3D model, metres about the facility's middle: +X along its length, +Y to its back, +Z up from the ground.
/// <paramref name="Zone"/> is the one of <see cref="ColonyLotView.Zones"/> it stands for; <paramref name="Form"/> is Box, Cylinder, Dome,
/// Ellipsoid, Cone, Tower, Frame or Fence (engine SiteSolid), or Pit or Shaft for a hole in the ground; <paramref name="WallM"/> a fence's thickness.
/// </summary>
public sealed record ColonySolidView(int Zone, string Form, double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ, double WallM = 0);

/// <summary>One drawn copy of a facility, centred at (<paramref name="CentreX"/>, <paramref name="CentreY"/>), standing for <paramref name="Units"/> installations.</summary>
public sealed record ColonyCellView(double CentreX, double CentreY, int Units);

/// <summary>
/// One zone of a facility's shape, as a rectangle about the cell's centre in metres (+X east, +Y north).
/// <paramref name="Op"/> is "rect", "shell", "disc" or "bell"; <paramref name="RimM"/> is a shell's wall. <paramref name="Materials"/>
/// lists the zone's resources, heaviest first; <paramref name="MassShare"/> is its share of the facility's mass.
/// </summary>
public sealed record ColonyZoneView(string Id, string Op, double MinX, double MinY, double MaxX, double MaxY, double RimM,
    string? Contents, string Materials, double MassShare);

/// <summary>What an external part of a ship is, for the map's colouring. From the component's layout category.</summary>
public enum ExternalPartKind : byte
{
    Other,
    Engine,
    Weapon,
    Sensor,
    Radiator,
    Solar,
    Antenna,
    // Kinds only the 3D model of a ship with no armour has (ADA-410).
    /// <summary>A fuel tank. With no hull to paint, the tanks and the cargo bays wear the ship's livery.</summary>
    Tank,
    /// <summary>A cargo bay or shuttlebay.</summary>
    Cargo,
    /// <summary>Crew quarters or a bridge.</summary>
    Habitat,
    Reactor,
    /// <summary>The ship's frame: its spine truss and the struts between its parts.</summary>
    Truss,
}

/// <summary>
/// One zone of a component that shows outside the hull: a closed polygon given as flat x,y pairs in metres, ship frame
/// (+X nose, +Y port), counter-clockwise, not closed (the last vertex joins the first). <paramref name="OverHull"/> is true
/// for a surface or external mount, drawn over the hull; false for the outer part of a component that crosses the armour.
/// (<paramref name="AftX"/>, <paramref name="AftY"/>) is the unit direction of the component's own aft end in the ship frame:
/// the axis an engine's exhaust leaves along, so the map can shade the part round that axis and light its lip.
/// </summary>
/// <remarks>
/// <paramref name="SlotId"/> is the layout slot the part belongs to (the ship's component slot id), so a part can be dropped
/// when its component is destroyed; empty for a part not tied to a slot.
/// </remarks>
public sealed record ExternalPartShape(ExternalPartKind Kind, bool OverHull, double[] PolygonM, double AftX = -1, double AftY = 0, string SlotId = "");

/// <summary>
/// One damaged stretch of a ship's armour: the outline segment of an armour plate, ship frame (+X nose, +Y port), metres, in
/// the outline's own (counter-clockwise) order, so the ship's interior lies to the left of (X0, Y0) to (X1, Y1).
/// <paramref name="Health"/> is the plate's health: 0 for a full breach (a hole), above 0 and below 1 for a chipped plate.
/// Plates at full health are never listed.
/// </summary>
public readonly record struct ArmorBreachSegment(double X0, double Y0, double X1, double Y1, float Health);

public sealed record ShipView(
    string DesignName,
    int CrewRequired = 0,
    string? CommanderName = null,
    /// <summary>Average component health 0–1 across all installed components.</summary>
    double AverageComponentHealth = 1,
    int OperationalComponents = 0,
    int TotalComponents = 0,
    /// <summary>The sides' (belt's) armour; 0 when they have none.</summary>
    double ArmorThicknessMm = 0) : IComponentView
{
    /// <summary>The top and bottom's armour, mm; 0 when they have none.</summary>
    public double ArmorTopBottomMm { get; init; }

    /// <summary>The id of the design the ship was built from (<see cref="ShipDesignSummary.Id"/>). Empty for another faction's ship.</summary>
    public string DesignId { get; init; } = "";

    /// <summary>A station: no engines, it keeps the orbit it was released into.</summary>
    public bool IsStation { get; init; }

    /// <summary>
    /// The ship's plan-view hull outline, ship frame (+X nose, +Y port), metres, centred on the ship's position, as flat
    /// x,y pairs (x0, y0, x1, y1, ...). Not closed: the last vertex joins the first. Null when the design has no layout yet.
    /// The same array instance is shared by every ship of a design, so equal projections compare equal.
    /// </summary>
    public IReadOnlyList<double>? HullOutlineM { get; init; }

    /// <summary>Length of the hull outline along the nose axis, metres; 0 with no outline.</summary>
    public double HullLengthM { get; init; }

    /// <summary>Width of the hull outline, metres; 0 with no outline.</summary>
    public double HullWidthM { get; init; }

    /// <summary>
    /// The parts of the design's components that show outside the hull, ship frame like <see cref="HullOutlineM"/>: every zone
    /// of a surface or external component, and only the part outside the armour of a component that crosses it (an engine
    /// bell, a turret). Null when the design has no layout. The same array instance is shared by every ship of a design.
    /// </summary>
    public IReadOnlyList<ExternalPartShape>? ExternalParts { get; init; }

    /// <summary>
    /// The ship's damaged armour plates as outline segments (see <see cref="ArmorBreachSegment"/>), for the map to draw holes and
    /// scorching. Null when no plate is damaged, so an intact ship carries nothing. Kept as the same array between projections
    /// while the damage is unchanged, so equal projections compare equal.
    /// </summary>
    public ArmorBreachSegment[]? ArmorBreaches { get; init; }

    /// <summary>How hot the air burns round the hull on an aerobraking pass: the heat flux over what the hull stands, 0..1 in twentieths;
    /// 0 outside the air. Anyone who sees the ship sees it glow.</summary>
    public double ReentryHeat { get; init; }

    /// <summary>The ship's stored nose heading in the map plane (radians from world +X, anticlockwise), or null before any
    /// burn, warp, intercept or aerobraking pass has set it. Shared with damage (<c>ShipFacing</c>) and saved with the game.</summary>
    public double? HeadingRad { get; init; }

    /// <summary>What its owner chose of its livery, its class's choices over its faction's. Null when nothing is chosen, or its colours
    /// are not known to the viewer (a contact not identified).</summary>
    public ShipLiverySpec? Livery { get; init; }

    /// <summary>The captain's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int CommanderPortraitSeed { get; init; }

    /// <summary>The captain's <see cref="PortraitRoles"/> value (<c>captain</c> while seated). Empty when there is no one in the post.</summary>
    public string CommanderPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string CommanderPortraitSpecies { get; init; } = "";

    /// <summary>The seated captain's entity id, or null when the chair is empty (same as <see cref="ShipSnapshot.CommanderId"/>). Owner only.</summary>
    public int? CommanderId { get; init; }

    /// <summary>
    /// Owner only: where <see cref="CrewRequired"/> comes from, one row per component design with crew
    /// (crew per copy x copies). The rows add up to CrewRequired.
    /// </summary>
    public IReadOnlyList<ShipCrewRow> CrewByComponent { get; init; } = Array.Empty<ShipCrewRow>();

    /// <summary>Owner only. Crew bunks (crew quarters only; a bridge's cabins are <see cref="OfficerSlots"/>), people. 0 when <see cref="Automated"/>.</summary>
    public int CrewBerths { get; init; }

    /// <summary>Owner only. Where <see cref="CrewBerths"/> come from, one row per design that gives crew bunks.</summary>
    public IReadOnlyList<ShipBerthRow> BerthsByComponent { get; init; } = Array.Empty<ShipBerthRow>();

    /// <summary>Owner only. Officers (the captain for now) are housed in the bridge's officer slots, not in crew bunks.</summary>
    public int OfficerSlots { get; init; }

    /// <summary>Owner only. Where <see cref="OfficerSlots"/> come from, one row per bridge design (slots per copy x copies).</summary>
    public IReadOnlyList<ShipBerthRow> OfficerSlotsByComponent { get; init; } = Array.Empty<ShipBerthRow>();

    /// <summary>Owner only. Officers aboard: 1 when the captain is aboard, else 0. They are not part of <see cref="CrewAboard"/>.</summary>
    public int OfficersAboard { get; init; }

    /// <summary>Owner only. Officers the ship wants: 1 (the captain) with a bridge, 0 when <see cref="Automated"/>.</summary>
    public int OfficersRequired { get; init; }

    /// <summary>Owner only. Everyone aboard: <see cref="CrewAboard"/> + <see cref="OfficersAboard"/>. Life support and wages follow this.</summary>
    public int PeopleAboard { get; init; }

    /// <summary>
    /// Owner only. True when the ship has no bridge: fully automated. It needs no crew, captain or life support,
    /// takes no orders of its own (the engine rejects them with <c>CommandTranslator.AutomatedShipNoOrders</c>), and may ride in a fleet
    /// and follow the flagship. Show "Uncrewed" instead of crew and officer demand; never show Under-crewed or No captain.
    /// </summary>
    public bool Automated { get; init; }

    /// <summary>Owner only. True when the ship has a bridge but no captain aboard ("No captain", not under-crewed).</summary>
    public bool NoCaptain { get; init; }

    /// <summary>
    /// Owner only. True when the engine tracks the people aboard this ship (every ship it makes). While false,
    /// <see cref="CrewAboard"/>, <see cref="CrewFactor"/>, <see cref="EngineCrewFactor"/> and <see cref="UnderCrewed"/> are defaults
    /// and should not be shown.
    /// </summary>
    public bool CrewTracked { get; init; }

    /// <summary>Owner only. Crew aboard (not counting the captain), at most min(required, crew bunks). Compare with <see cref="CrewRequired"/>.</summary>
    public int CrewAboard { get; init; }

    /// <summary>
    /// Owner only. F for the work parts, 0..1: the crew left after the engines and then the bridge are filled, over the
    /// work parts' own crew; 1 when the ship has no crewed work parts. Work parts run at F² (geo and grav surveyors,
    /// miners, shuttlebay transfer rate, construction bay). Lasers, fire control, sensors, reactors and the bridge do not
    /// degrade (weapon crew waits for the damage rework).
    /// </summary>
    public double CrewFactor { get; init; } = 1;

    /// <summary>
    /// Owner only. Share of the engines' own crew requirement that is filled, 0..1 (crew fill the engines first);
    /// warp power (and so warp speed) is scaled by it.
    /// </summary>
    public double EngineCrewFactor { get; init; } = 1;

    /// <summary>Owner only. True when crew aboard is below the part crew (<see cref="CrewRequired"/>). Never true for an automated ship; a missing captain is <see cref="NoCaptain"/>.</summary>
    public bool UnderCrewed { get; init; }

    /// <summary>Owner only. One line on what the crew shortfall limits, e.g. "12/28 crew: engines 60 %, work parts 18 %" (work parts as F²). Empty when fully crewed.</summary>
    public string CrewNote { get; init; } = "";
}

/// <summary>Bunks (or officer slots) from one component design on a ship: per copy x copies.</summary>
public sealed record ShipBerthRow(string DesignId, string Name, int Count, int BerthsPerCopy)
{
    public int Berths => BerthsPerCopy * Count;
}

/// <summary>Newtonian propulsion stats; ΔV values are pre-computed server-side.</summary>
public sealed record ThrustView(
    double ThrustNewtons,
    double FuelBurnRateKgPerSec,
    double ExhaustVelocityMps,
    double DeltaVMps,
    /// <summary>ΔV at full fuel tanks; 0 when it can't be determined.</summary>
    double MaxDeltaVMps) : IComponentView
{
    /// <summary>Mass of fuel currently aboard (kg), for burn-time/fuel-cost previews.</summary>
    public double TotalFuelKg { get; init; }

    /// <summary>
    /// Mass the fuel tanks can hold (kg): the store's volume filled with this drive's fuel.
    /// 0 when the ship has no fuel store or the fuel type is unknown. Used with
    /// <see cref="TotalFuelKg"/> for a fuel-fraction ring; already the figure behind
    /// <see cref="MaxDeltaVMps"/>.
    /// </summary>
    public double FuelCapacityKg { get; init; }

    /// <summary>Display name of the fuel the drive burns.</summary>
    public string FuelName { get; init; } = "";

    /// <summary>How the main thrusters sound: the profile of the engine template giving the most thrust, or
    /// <see cref="ThrusterSoundProfile.Default"/> when that template sets none. View data only.</summary>
    public ThrusterSoundProfile Sound { get; init; } = ThrusterSoundProfile.Default;
}

public sealed record WarpAbilityView(double MaxSpeedMps) : IComponentView;

/// <summary>
/// A ship's jump drive (<see cref="ShipSnapshot.JumpDrive"/>): what the drives can take through a jump point and
/// what one jump costs. Null on the snapshot when the ship has no jump drive.
/// </summary>
public sealed record JumpDriveView(
    /// <summary>Heaviest hull (dry mass, kg) the drives can jump. <see cref="double.MaxValue"/> means no limit (a ship from an older save).</summary>
    double MaxJumpMassKg,
    /// <summary>kJ a jump takes per tonne of the ship's dry mass.</summary>
    double EnergyPerTonneKJ,
    /// <summary>Energy type (cargo id, e.g. "electricity") the jump draws from the ship's store.</summary>
    string EnergyTypeId,
    /// <summary>kJ one jump of this ship takes: <see cref="EnergyPerTonneKJ"/> × dry mass in tonnes. Cargo never changes it.</summary>
    double EnergyForJumpKJ);

/// <summary>
/// Why a ship cannot jump now (<see cref="ShipSnapshot.JumpRefusal"/>). NoDrive, HullTooHeavy and BatteriesTooSmall
/// are the cases where <see cref="ShipSnapshot.JumpRefusalText"/> says why a jump order would fail.
/// StillCharging is only informational: the ship can jump, and a jump order waits until the store is full enough.
/// </summary>
public enum JumpRefusalReason
{
    /// <summary>The ship can jump now: it has a drive, the hull fits and the store holds the jump energy.</summary>
    None,
    /// <summary>No jump drive.</summary>
    NoDrive,
    /// <summary>The hull's dry mass is over <see cref="JumpDriveView.MaxJumpMassKg"/>.</summary>
    HullTooHeavy,
    /// <summary>The store can never hold <see cref="JumpDriveView.EnergyForJumpKJ"/>, or nothing aboard makes energy.</summary>
    BatteriesTooSmall,
    /// <summary>The store could hold the jump energy but holds less now. A jump order waits for the charge.</summary>
    StillCharging,
    /// <summary>The ship has a hull in tow: it has to let go before it jumps.</summary>
    Towing,
}

/// <summary>Power generation/storage state (owner-only): the current load/output/demand and
/// stored energy, plus a short chronological history for plotting.</summary>
public sealed record EnergyView(
    double Load,
    double Output,
    double MaxOutput,
    double Demand,
    double Stored,
    double StoreMax) : IComponentView
{
    public IReadOnlyList<EnergyHistogramPoint> Histogram { get; init; } = Array.Empty<EnergyHistogramPoint>();
}

/// <summary>
/// A ship's power supply against its current demand, for the entity card's power ring (owner-only).
/// Projected for every owned ship. A ship with no power plant has HasPlant false and zeros.
/// Generation_kW is what the plants can give now (a reactor out of fuel gives nothing).
/// Demand_kW is the warp's demand only: ship life support (crew plan phase 4) is in the engine's must-run
/// demand but is reported apart, in <see cref="LifeSupport_kW"/> and <see cref="LifeSupportServed_kW"/>.
/// </summary>
public sealed record ShipPowerView(double Generation_kW, double Demand_kW, double Stored_kJ, double StoreMax_kJ, bool HasPlant) : IComponentView
{
    /// <summary>
    /// Generation over demand, 0..1. A ship that draws nothing (including one with no plant) counts
    /// as fully powered, the same rule as the colony ring.
    /// </summary>
    public double Share => Demand_kW > 0 ? Math.Clamp(Generation_kW / Demand_kW, 0, 1) : 1;

    /// <summary>
    /// Demand from the ship's other loads (sensors and other consumers), kW. With the default priority
    /// order these run on spare output once the batteries are full, after warp and charging
    /// (<see cref="PriorityOrder"/>). Not part of <see cref="Demand_kW"/>.
    /// </summary>
    public double AuxDemand_kW { get; init; }

    /// <summary>
    /// The share of <see cref="AuxDemand_kW"/> served now, kW: by default only what charging leaves; with the loads
    /// above Battery charge they come first, and between Battery discharge and Battery charge the batteries help.
    /// </summary>
    public double AuxServed_kW { get; init; }

    /// <summary>
    /// Output going into the batteries now, kW: what is left at Battery charge in the priority order while the
    /// store has room (by default the spare over warp demand; other loads wait until full). Not counted in Delivered_kW.
    /// </summary>
    public double Charging_kW { get; init; }

    /// <summary>
    /// Seconds until the batteries are full, or null when not charging. Charging_kW is the plant
    /// side; the store fills at <see cref="Battery_kW"/> (after the charge loss) when that is set.
    /// </summary>
    // ---- Ship life support (crew plan phase 4) ----

    /// <summary>True for a ship that tracks crew (has a ShipCrewDB). While false the life support fields are 0 and the row should not show.</summary>
    public bool HasLifeSupport { get; init; }

    /// <summary>People aboard that life support keeps alive (the ship's crew aboard).</summary>
    public int LifeSupportCrew { get; init; }

    /// <summary>Life support per crew aboard, kW (1 kW × the faction's life-support efficiency tech). 0 without crew tracking.</summary>
    public double LifeSupportPerCrew_kW { get; init; }

    /// <summary>
    /// Life support booked on the plant, kW: <see cref="LifeSupportCrew"/> × <see cref="LifeSupportPerCrew_kW"/>
    /// (0 for a ship with no plant). Part of the engine's must-run demand, but not of <see cref="Demand_kW"/> or <see cref="TotalDemand_kW"/>.
    /// </summary>
    public double LifeSupport_kW { get; init; }

    /// <summary>
    /// True: life support is a must-run load, served before warp and charging and counted in the warp check,
    /// not an aux load that waits for full batteries.
    /// </summary>
    public bool LifeSupportMustRun { get; init; } = true;

    /// <summary>
    /// Life support actually powered now, kW: <see cref="LifeSupport_kW"/> × <see cref="LifeSupportServedFraction"/>.
    /// </summary>
    public double LifeSupportServed_kW { get; init; }

    /// <summary>
    /// Share of life support powered now, 0..1; 1 with no life-support load. The engine serves its
    /// must-run demand (warp plus life support, shared alike) from the plant's output and, while the
    /// batteries hold charge, from them up to their discharge limit: (generation + battery discharge
    /// limit if charged) / (warp + life support demand), capped at 1. Below 1 only when the batteries
    /// are empty (or rate-limited) and the plant cannot carry the must-run load.
    /// </summary>
    public double LifeSupportServedFraction { get; init; } = 1;

    public double? FullIn_s
    {
        get
        {
            if (!(Charging_kW > 0) || !(StoreMax_kJ > Stored_kJ))
                return null;
            double rate = Battery_kW > 0 ? Battery_kW : Charging_kW;
            return (StoreMax_kJ - Math.Max(0, Stored_kJ)) / rate;
        }
    }

    /// <summary>True while the batteries charge and the other loads wait for them (not a shortage).</summary>
    public bool LoadsWaitOnCharge => Charging_kW > 0 && AuxDemand_kW > 0 && AuxServed_kW < AuxDemand_kW;

    /// <summary>Warp demand plus the other loads, kW. Excludes ship life support (see <see cref="LifeSupport_kW"/>).</summary>
    public double TotalDemand_kW => Demand_kW + AuxDemand_kW;

    /// <summary>What the plants serve now, kW: warp demand up to generation, plus the served other loads.</summary>
    public double Delivered_kW => Math.Min(Demand_kW, Generation_kW) + AuxServed_kW;

    /// <summary>
    /// Delivered over all demand (warp and other loads), 0..1, for the Power tab's ring. Nothing drawing
    /// counts as fully powered. <see cref="Share"/> stays warp-only for the entity card.
    /// </summary>
    public double SupplyShare => TotalDemand_kW > 0 ? Math.Clamp(Delivered_kW / TotalDemand_kW, 0, 1) : 1;

    /// <summary>What made and used the ship's power over the last days, oldest first, up to now.</summary>
    public IReadOnlyList<ShipPowerSampleView> History { get; init; } = Array.Empty<ShipPowerSampleView>();

    /// <summary>One row per source kind on board (solar, RTG, reactor, fuel cell), in dispatch order.</summary>
    public IReadOnlyList<ShipPowerSourceRow> Sources { get; init; } = Array.Empty<ShipPowerSourceRow>();

    /// <summary>The ship's loads grouped by kind: engines and warp, sensors, other loads, miners.</summary>
    public IReadOnlyList<ShipPowerLoadGroup> LoadGroups { get; init; } = Array.Empty<ShipPowerLoadGroup>();

    /// <summary>
    /// Who gets the plant's output first, top first (see <see cref="ShipPowerPriorityEntry"/>). Change it with
    /// <see cref="SetShipPowerPriorityCommand"/>. Empty only on a view built without it (or a ship with no plant).
    /// </summary>
    public IReadOnlyList<ShipPowerPriorityEntry> PriorityOrder { get; init; } = Array.Empty<ShipPowerPriorityEntry>();

    /// <summary>
    /// The batteries' rate, kJ/s (kW): + charging (energy going into the store, after the charge
    /// loss), - discharging. The rate now, as the engine integrates it (the cap set by the
    /// battery charge and discharge limits).
    /// </summary>
    public double Battery_kW { get; init; }

    /// <summary>Stored over capacity, 0..1; 0 when there is no storage.</summary>
    public double StoredFraction { get; init; }

    /// <summary>Highest power the batteries take in, kW (before the charge loss). 0 with no storage.</summary>
    public double MaxCharge_kW { get; init; }

    /// <summary>Highest power the batteries give out, kW. 0 with no storage.</summary>
    public double MaxDischarge_kW { get; init; }

    /// <summary>
    /// Seconds until the store is full (Battery_kW &gt; 0) or empty (Battery_kW &lt; 0) at the
    /// current Battery_kW; null when idle or with no storage.
    /// </summary>
    public double? TimeToFullOrEmpty_s { get; init; }

    /// <summary>
    /// Always true on ships: their power runs continuously, so there is no daily pass to wait for.
    /// </summary>
    public bool HasDispatched { get; init; } = true;

    /// <summary>When the battery figures were last set by a daily pass; null before the first (and always on ships).</summary>
    public DateTime? LastDispatch { get; init; }
}

/// <summary>
/// One kind of ship power source. Kind is "Solar", "RTG", "Reactor" or "Fuel cell"; Name lists the
/// installed designs. Output_kW is what it can give now (an RTG after decay, a reactor or fuel cell
/// with fuel left); Nameplate_kW is installed (an RTG when new).
/// </summary>
public sealed record ShipPowerSourceRow(string Kind, string Name, int Count, double Output_kW, double Nameplate_kW)
{
    /// <summary>Reactor fuel or fuel-cell propellant; null for solar and RTGs.</summary>
    public string? FuelId { get; init; }
    public string? FuelName { get; init; }

    /// <summary>Reactor: the fuel built into the reactors. Fuel cell: the propellant in the hold. kg.</summary>
    public double? FuelRemaining_kg { get; init; }

    /// <summary>Burn at full output, kg/s.</summary>
    public double? FuelBurnAtFull_kgPerS { get; init; }

    /// <summary>Seconds the fuel lasts at full output, or null when nothing burns.</summary>
    public double? RunwayAtFull_s => FuelRemaining_kg is { } kg && FuelBurnAtFull_kgPerS is { } rate && rate > 0 ? kg / rate : null;

    /// <summary>RTG: years for the output to halve.</summary>
    public double? HalfLife_years { get; init; }

    /// <summary>RTG: output now over output when new, 0..1.</summary>
    public double? DecayRemaining => HalfLife_years is not null && Nameplate_kW > 0 ? Math.Clamp(Output_kW / Nameplate_kW, 0, 1) : null;

    /// <summary>A plain warning such as "Out of fuel", or null.</summary>
    public string? Note { get; init; }

    /// <summary>What it makes now, kW: sources run only as hard as the loads and the charging ask, in dispatch order.</summary>
    public double Making_kW { get; init; }
}

/// <summary>
/// One group of ship loads. Kind is "Engines and warp", "Sensors", "Other loads" or "Miners".
/// Satisfaction is the share served now, 0..1, or null when the engine does not measure it (a miner
/// that is idle or reports it went short). State is "Powered", "Partial", "No power", "Idle", or
/// "Charging" for sensors and other loads waiting while the batteries charge (output exists; not a shortage).
/// </summary>
public sealed record ShipPowerLoadGroup(string Kind, double Demand_kW, double Served_kW, double? Satisfaction, string State,
    IReadOnlyList<ShipPowerLoadRow> Loads, string? Note = null);

/// <summary>One installed load design: Draw_kW is the nameplate of all its copies (a warp drive's bubble sustain).</summary>
public sealed record ShipPowerLoadRow(string DesignId, string Name, int Count, double Draw_kW, string? Note = null);

/// <summary>One component design's crew on a ship: crew per copy times copies.</summary>
public sealed record ShipCrewRow(string DesignId, string Name, int Count, int CrewPerCopy)
{
    public int Crew => CrewPerCopy * Count;
}

/// <summary>One sample of the energy history; <see cref="Seconds"/> is relative to the start of
/// the sampling window.</summary>
public sealed record EnergyHistogramPoint(int Seconds, double Output, double Demand, double Stored);

/// <summary>Present while the entity is mid-warp; carries the current warp speed.</summary>
public sealed record WarpMovingView(double SpeedMps) : IComponentView
{
    // The warp route's endpoints (metres), for drawing the travel line on the map.
    public Vec3 EntryPointAbsolute { get; init; }
    public Vec3 ExitPointAbsolute { get; init; }
    /// <summary>Exit point relative to the warp target, which may itself be moving.</summary>
    public Vec3 ExitPointRelative { get; init; }
    public int? TargetEntityId { get; init; }
}

/// <summary>Geological survey state of a body, scoped to the requesting faction.</summary>
public sealed record GeoSurveyLayerView(
    DepositLayer Layer,
    bool IsComplete = false,
    bool HasStarted = false,
    /// <summary>0–100 of this layer, 0 if it has not started and 100 if complete.</summary>
    double PercentComplete = 0,
    long PointsRequired = 0,
    long PointsCompleted = 0);

public sealed record GeoSurveyView(
    bool IsSurveyComplete,
    bool HasSurveyStarted = false,
    /// <summary>0–100 of the current ship stage, only meaningful once the survey has started.</summary>
    double PercentComplete = 0,
    long PointsRequired = 0,
    long PointsCompleted = 0,
    /// <summary>Highest completed crust survey level for this faction (0 unsurveyed, 1 surface, 2 crust).</summary>
    int Level = 0,
    /// <summary>Highest ship survey level this faction can field a scanner for (1 without Crust Survey, 2 with it: it unlocks the Crust Surveyor). A given ship's reach depends on the scanners it carries.</summary>
    int ShipTierCap = 1,
    /// <summary>
    /// Mantle and/or seabed progress for this faction, when the body has that layer.
    /// Crust stays on <see cref="Level"/> / <see cref="PercentComplete"/>. Null when the body
    /// has neither a mantle nor a seabed. Added for Uxie; trailing and optional.
    /// </summary>
    IReadOnlyList<GeoSurveyLayerView>? Layers = null,
    /// <summary>The faction's passive sensors resolved the body to the first-scan gate (100 elements): it may found a colony (docs/plans/sensor-rework.md).</summary>
    bool SensorScanned = false,
    /// <summary>Most resolution elements across the body's disc in any of the faction's sensor readings, n (100 passes the gate).</summary>
    double SensorElements = 0,
    /// <summary>Best quality, 0-1, of the faction's sensor readings of the body.</summary>
    double SensorQuality = 0,
    /// <summary>What the sensor scan read: "body type, temperature, …", and a spectral hint; empty before a scan.</summary>
    string SensorKnown = "") : IComponentView;

/// <summary>Marks a body the faction could found a colony on (once geo-surveyed).</summary>
public sealed record ColonizableView : IComponentView;

/// <summary>How much the requesting faction knows about a value behind survey masking.</summary>
public enum DepositAccess
{
    None,
    Partial,
    Full,
}

/// <summary>A body's mineral deposits, masked to the requesting faction's survey knowledge
/// (amounts are pre-obscured server-side at partial access).</summary>
public sealed record MineralDepositsView(IReadOnlyList<MineralDepositRow> Deposits) : IComponentView;

public enum DepositLayer
{
    Crust,
    Mantle,
    Seabed,
}

public sealed record MineralDepositRow(
    int MineralId,
    string Name,
    DepositAccess Access,
    long Amount,
    double Accessibility,
    DepositLayer Layer = DepositLayer.Crust);

/// <summary>Gravitational (jump-point) survey state of a location, scoped to the requesting faction.</summary>
public sealed record GravSurveyView(
    bool IsSurveyComplete,
    bool HasSurveyStarted = false,
    /// <summary>0–100, only meaningful once the survey has started.</summary>
    double PercentComplete = 0) : IComponentView
{
    /// <summary>The system the location's jump point leads to; null until the faction has
    /// completed the survey (revealing the destination is the survey's reward).</summary>
    public string? JumpPointToSystemId { get; init; }
}

/// <summary>Marks an entity as a usable jump point. Only projected once the requesting faction has
/// discovered it, so visibility is enforced at the boundary.</summary>
public sealed record JumpPointView : IComponentView
{
    /// <summary>Whether the point has been stabilized (it has a gate on it).</summary>
    public bool IsStabilized { get; init; }

    /// <summary>The system the point leads to; null while the faction does not know that system.</summary>
    public string? DestinationSystemId { get; init; }

    /// <summary>The paired jump point in <see cref="DestinationSystemId"/>; null while the faction has not discovered it.</summary>
    public int? DestinationJumpPointId { get; init; }
}

/// <summary>An entity's cargo storage: capacity and contents per cargo type. Only projected for the
/// owning faction (its presence also marks refuel targets for the fleet UI).</summary>
public sealed record CargoStorageView(
    double TotalStoredMassKg,
    double TransferRateKgPerSec,
    double TransferRangeDvMps)
    : IComponentView
{
    public IReadOnlyList<CargoTypeStoreView> Stores { get; init; } = Array.Empty<CargoTypeStoreView>();

    /// <summary>A colony's warehouse stock rules, one per item, ordered by name. Empty for a ship.</summary>
    public IReadOnlyList<StockRuleView> StockRules { get; init; } = Array.Empty<StockRuleView>();

    /// <summary>True when the colony administrator manages the warehouse (<see cref="SetAdminManagesWarehouse"/>).</summary>
    public bool AdminManagesWarehouse { get; init; }

    /// <summary>Goods the colony makes on its own, by cargo id, with who makes them ("Mines", "Farms", ...). Their Make needs no industry head.</summary>
    public IReadOnlyDictionary<string, string> PassiveProducers { get; init; } = new Dictionary<string, string>();

    /// <summary>Market listing slots in use. 0 without a logistics office.</summary>
    public int MarketSlotsUsed { get; init; }

    /// <summary>Market listing slots the colony's offices give. 0 without a logistics office.</summary>
    public int MarketSlotsMax { get; init; }

    /// <summary>True when the colony's industry seat is filled, so Min rules queue production.</summary>
    public bool IndustrySeatFilled { get; init; }

    /// <summary>True when the colony's market is managed (market seat filled, or an NPC colony), so Max rules sell and the market prices itself.</summary>
    public bool MarketSeatFilled { get; init; }

    /// <summary>
    /// Industry head intel: units the colony's industry finished last calendar month, by cargo id (only items it made).
    /// Empty when the industry seat is empty: the industry head reports it.
    /// </summary>
    public IReadOnlyDictionary<string, long> ProducedLastMonth { get; init; } = new Dictionary<string, long>();

    /// <summary>
    /// Drop pod parts 1224: the pod shell, as a share of the goods' mass, for goods packed in drop pods. A colony: packed for it, by its
    /// air or gravity and the faction's techs. A ship: packed with no destination named.
    /// </summary>
    public double DropPodShellShare { get; init; } = DropPodPacking.ShellShare;

    /// <summary>Same-faction colonies in transfer range. Empty for a colony and for a ship with no rate.</summary>
    public IReadOnlyList<int> InstallColonyIds { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Prefab drop pods 1219: same-faction colonies on the body below that this store (a ship in orbit) can drop drop pods onto from
    /// where it is now, one way down, whether or not ordinary cargo can land there. Empty for a colony.
    /// </summary>
    public IReadOnlyList<int> DropPodColonyIds { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Cargo drop pods 1219: those of <see cref="DropPodColonyIds"/> that unpacked cargo cannot reach from here (no Spaceport there, no
    /// shuttles that reach): only drop pods, packed cargo among them, can go down.
    /// </summary>
    public IReadOnlyList<int> UnpackedCargoBlockedColonyIds { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Drop-pod ship orders 1219: the faction's colonies, anywhere, that unpacked cargo from this store (a ship) cannot go down to even
    /// from low orbit: no Spaceport there and shuttles that do not reach. Cargo for them must be packed in drop pods. Empty for a colony.
    /// </summary>
    public IReadOnlyList<int> DropPodsOnlyColonyIds { get; init; } = Array.Empty<int>();
}

/// <summary>
/// One warehouse stock rule. <see cref="Min"/>: make up to this much (with the industry seat, production is queued
/// toward it; not held back from sale). <see cref="Max"/>: sell if above (with the market seat). The industry and market
/// ranges are independent. Null = unset. Set with
/// <c>SetStockRuleCommand</c>, clear with <c>ClearStockRuleCommand</c>.
/// </summary>
public sealed record StockRuleView(string CargoId, string Name, long? Min, long? Max)
{
    /// <summary>Make up to (the industry's production target, not held back from sale): the same value as <see cref="Min"/>.</summary>
    public long? IndustryMin => Min;

    /// <summary>The market ceiling (sell above): the same value as <see cref="Max"/>.</summary>
    public long? MarketMax => Max;

    /// <summary>Recycle above (with the industry seat). Null = unset, or a leftover the colony ignores (see <see cref="IsRecyclable"/>).</summary>
    public long? IndustryMax { get; init; }

    /// <summary>Buy below (with the market seat). Null = unset.</summary>
    public long? MarketMin { get; init; }

    /// <summary>
    /// True when the warehouse shows the Recycle (IndustryMax) slider for this good: components and installations (recycled
    /// above it) and regolith (sifted above it). On a player colony water, waste water, the air separation gases, biosolids,
    /// scrap and residue have none: their Make sets where they stop. An NPC colony also shows it for those.
    /// </summary>
    public bool IsRecyclable { get; init; }

    /// <summary>One of the five colony population needs (<see cref="CargoItemView.IsColonyNeed"/>).</summary>
    public bool IsColonyNeed { get; init; }

    /// <summary>Units in the warehouse now.</summary>
    public long Stock { get; init; }

    /// <summary>Units the colony's queued production jobs will still make of it.</summary>
    public long Queued { get; init; }

    /// <summary>Volume of one unit (m³), so a ruled item with no stock can still be drawn against its store.</summary>
    public double VolumePerUnit { get; init; }

    /// <summary>Mass of one unit in kg.</summary>
    public long MassPerUnitKg { get; init; }

    /// <summary>The store type the item goes in (matches <see cref="CargoTypeStoreView.TypeId"/>). Empty when unknown.</summary>
    public string StoreTypeId { get; init; } = "";

    /// <summary>Where the item stands on the colony's market as of the last market pass.</summary>
    public StockListingState ListingState { get; init; }

    /// <summary>
    /// The largest IndustryMin / MarketMin (units) the engine accepts for this item before the warehouse rules would
    /// overfill its store type (what is stored now plus every rule's gap to its min). Null = unlimited. Lowering a min
    /// is always accepted.
    /// </summary>
    public long? MaxAllowedMin { get; init; }

    /// <summary>True when the colony administrator set this rule (it may adjust it); false once the player sets it.</summary>
    public bool AdminSet { get; init; }

    /// <summary>True when the colony has an administrator's recommendation for this rule and can take it back (<see cref="ResetStockRuleToAdminCommand"/>).</summary>
    public bool CanResetToAdmin { get; init; }

    /// <summary>What the administrator would set for a player-set rule. Null when it would set no rule, or the rule is its own.</summary>
    public StockRecommendationView? Recommended { get; init; }

    /// <summary>Who makes this good on its own here ("Mines", "Farms", ...), stopping at Make with no industry head. Empty when nobody does.</summary>
    public string PassiveProducer { get; init; } = "";

    /// <summary>True while <see cref="PassiveProducer"/> is stopped at Make.</summary>
    public bool PassivePaused { get; init; }

    /// <summary>
    /// How the last market pass scored this item for a listing slot, e.g. "value 1,200 x fills 1.25 x holding 1.25 =
    /// 1,875". Null when it has no market row or no pass has run since load.
    /// </summary>
    public string? SlotScore { get; init; }
}

/// <summary>The administrator's recommended bounds for a stock rule. Null = unset.</summary>
public sealed record StockRecommendationView(long? MarketMin, long? IndustryMin, long? IndustryMax, long? MarketMax);

/// <summary>A warehouse rule's market standing.</summary>
public enum StockListingState
{
    /// <summary>Nothing to buy or sell right now (or the rule has no market bound): no listing, no slot used.</summary>
    Idle,
    /// <summary>The colony has a listing for it.</summary>
    Listed,
    /// <summary>It has something to trade but every market slot is taken by higher-ranked rows.</summary>
    NoSlot,
    /// <summary>It has a market bound but no market head is seated, so the market does not act on it.</summary>
    NoHead,
}

/// <summary>
/// One built fluid tank (a Fluid Tank, a Fluid Tank Farm or a treatment plant's holding basin) and the fluid it is set to
/// store. Set with <c>SetFluidTankGoodCommand</c>.
/// </summary>
public sealed record FluidTankView(
    /// <summary>The tank component's instance id.</summary>
    int InstanceId,
    string Name,
    double VolumeM3,
    /// <summary>UniqueID of the only fluid the tank stores, or null for Any.</summary>
    string? GoodId,
    /// <summary>Name of that fluid, or "Any".</summary>
    string GoodName,
    bool Working)
{
    /// <summary>UniqueID of the fluid the tank holds now, or null when it is empty. The engine keeps one amount per fluid, so
    /// this is the allocation of <c>FluidTanks.Allocate</c>.</summary>
    public string? HeldGoodId { get; init; }

    /// <summary>Name of the fluid the tank holds, or "" when it is empty.</summary>
    public string HeldGoodName { get; init; } = "";

    /// <summary>m³ the tank holds.</summary>
    public double HeldM3 { get; init; }

    /// <summary><see cref="HeldM3"/> over <see cref="VolumeM3"/>; over 1 when the fluid no longer fits its tanks.</summary>
    public double FillFraction { get; init; }
}

/// <summary>
/// One stored fluid of a fluid store: what it holds and what it can hold, m³, by the same allocation as
/// <see cref="FluidTankView.HeldM3"/>.
/// </summary>
public sealed record FluidRoomView(string GoodId, string Name, double HeldM3, double UsableM3)
{
    /// <summary>True at the storage warning's early level (85 %) of <see cref="UsableM3"/> or more.</summary>
    public bool NearLimit { get; init; }

    /// <summary>What holds the tanks this fluid cannot use, e.g. "Oxygen (312 m³) is taking the 5,000 m³ tank.". Empty when none.</summary>
    public string OthersText { get; init; } = "";
}

/// <summary>A fluid a fluid tank can be set to store.</summary>
public sealed record FluidChoiceView(string GoodId, string Name);

public sealed record CargoTypeStoreView(
    string TypeId,
    string TypeName,
    double MaxVolume,
    double FreeVolume)
{
    public IReadOnlyList<CargoItemView> Items { get; init; } = Array.Empty<CargoItemView>();

    /// <summary>Fluid storage only: each built fluid tank and its fluid selector setting. Empty for other stores.</summary>
    public IReadOnlyList<FluidTankView> FluidTanks { get; init; } = Array.Empty<FluidTankView>();

    /// <summary>Fluid storage only: the fluids a tank can be set to store (plus Any). Empty for other stores.</summary>
    public IReadOnlyList<FluidChoiceView> FluidChoices { get; init; } = Array.Empty<FluidChoiceView>();

    /// <summary>Fluid storage only: each stored fluid, in id order, with what it holds and can hold. Empty for other stores.</summary>
    public IReadOnlyList<FluidRoomView> FluidRooms { get; init; } = Array.Empty<FluidRoomView>();
}

public sealed record CargoItemView(
    int Id,
    string Name,
    string ItemKind,
    string Description,
    long Units,
    long UnitsInEscrow,
    double MassStoredKg,
    double MassPerUnitKg,
    double VolumeStored,
    double VolumePerUnit,
    long FreeUnitSpace,
    /// <summary>Whether Install can be clicked. A ship crate is disabled when no colony is in range.</summary>
    bool CanInstall)
{
    /// <summary>Installation points to mount this crate. Zero when it cannot be mounted.</summary>
    public long MountCost { get; init; }

    /// <summary>Whether the cargo menu shows Install. A freighter stays false. A ship with the rate
    /// stays true even when <see cref="CanInstall"/> is false.</summary>
    public bool ShowInstall { get; init; }

    /// <summary>The component design's id when this row is a component instance, else empty.</summary>
    public string DesignId { get; init; } = "";

    /// <summary>The item's cargo id (the id a stock rule takes); the design id for a component instance.</summary>
    public string CargoId { get; init; } = "";

    /// <summary>
    /// One of the five colony population needs (food, water, consumer goods, medical supplies, luxury goods, by role, so a
    /// renamed mod good counts), or those goods packed in drop pods. The cargo pickers' "Colony Needs" filter keeps these.
    /// </summary>
    public bool IsColonyNeed { get; init; }

    /// <summary>A finished facility a Construction Bay can mount: the design is crate-able.</summary>
    public bool IsCrate { get; init; }

    /// <summary>Prefab audit 1219: a prefab facility (a crate that packs as drop pods).</summary>
    public bool IsPrefab { get; init; }

    /// <summary>
    /// Prefab drop pods 1219: the drop pods one unit is packed into (by its mass), 0 when it is not a drop pod. A drop pod can be dropped
    /// from low orbit one way down onto a colony without a Spaceport. Colonists: 1, and <see cref="PeoplePerPod"/> says how many share a pod.
    /// </summary>
    public int DropPods { get; init; }

    /// <summary>Construction bay seeding 1219: colonists to a drop pod when the item is passengers (750 kg of people to a pod); 0 otherwise.</summary>
    public double PeoplePerPod { get; init; }

    /// <summary>
    /// Cargo drop pods 1219: the goods' own mass per unit (kg) when the item is cargo packed in drop pods (its <see cref="Units"/> are
    /// the goods' units; <see cref="MassPerUnitKg"/> includes the pod shell); 0 otherwise.
    /// </summary>
    public double PackedGoodsKgPerUnit { get; init; }

    /// <summary>True when the item is cargo packed in drop pods (<see cref="PackedGoodsKgPerUnit"/>).</summary>
    public bool IsPacked => PackedGoodsKgPerUnit > 0;

    /// <summary>Cargo drop pods 1219: true when the item can be packed into drop pods as it is loaded (ordinary goods and ship components).</summary>
    public bool CanPack { get; init; }

    /// <summary>
    /// Drop pods <paramref name="units"/> of this item come down in: colonists <see cref="PeoplePerPod"/> to a pod, packed cargo
    /// <see cref="DropPodPacking.KgPerPod"/> of goods to a pod, else <see cref="DropPods"/> each.
    /// </summary>
    public long PodsFor(long units)
        => units <= 0 || DropPods <= 0 ? 0
            : PeoplePerPod > 0 ? Math.Max(1, (long)Math.Ceiling(units / PeoplePerPod - 1e-9))
            : IsPacked ? DropPodPacking.Pods(units, PackedGoodsKgPerUnit)
            : units * DropPods;
    /// <summary>A blended good's pile (scrap, food, luxuries; industry-water slice 3): shares, grade and badge. Null otherwise.</summary>
    public BlendView? Blend { get; init; }
}

/// <summary>An entity's weapons and fire controls. Owner-only.</summary>
public sealed record FireControlView(IReadOnlyList<FireControlSnapshot> FireControls) : IComponentView
{
    /// <summary>Every weapon on the entity, assigned or not.</summary>
    public IReadOnlyList<WeaponSnapshot> Weapons { get; init; } = Array.Empty<WeaponSnapshot>();

    /// <summary>Faction ordnance designs held in this entity's cargo, available to load.</summary>
    public IReadOnlyList<OrdnanceStoreItem> Ordnance { get; init; } = Array.Empty<OrdnanceStoreItem>();

    /// <summary>The entity's point defence and interceptor settings; null when it has neither PD mounts nor interceptors.</summary>
    public PointDefenceSnapshot? PointDefence { get; init; }

    /// <summary>Other factions' colonies on the body this entity orbits, which its fire controls can strike from orbit.</summary>
    public IReadOnlyList<GroundTargetSnapshot> GroundTargets { get; init; } = Array.Empty<GroundTargetSnapshot>();
}

/// <summary>
/// A colony a ship in orbit can target (space-to-ground combat). <paramref name="InStrikeRange"/>: the ship is low enough
/// over the body to strike it now (else its weapons hold fire at it).
/// </summary>
public sealed record GroundTargetSnapshot(int ColonyId, string Name, bool InStrikeRange, IReadOnlyList<InstallationTargetSnapshot> Installations)
{
    /// <summary>The colony's site is below the ship's horizon: the planet blocks beams and kinetic rounds (missiles may fly round).</summary>
    public bool BelowHorizon { get; init; }
}

/// <summary>One installation of a <see cref="GroundTargetSnapshot"/>: its slot id (the aim), name and health 0..1.</summary>
public sealed record InstallationTargetSnapshot(string SlotId, string Name, float Health);

/// <summary>What a ship's point defence mounts shoot at.</summary>
public enum PointDefenceModeChoice
{
    Off,
    /// <summary>Missiles aimed at this ship.</summary>
    PointDefence,
    /// <summary>Missiles aimed at this ship or a friendly ship.</summary>
    AreaDefence,
    /// <summary>Missiles aimed at this ship, held to half range for a better hit chance.</summary>
    FinalDefensiveFire,
}

/// <summary>The order automatic fire takes incoming missiles in.</summary>
public enum TargetingPriorityChoice
{
    /// <summary>Most urgent first (soonest to detonate or arrive).</summary>
    Threat,
    Largest,
    Smallest,
    Fastest,
    Closest,
    Furthest,
}

/// <summary>When launchers loaded with anti-missile interceptors fire on their own.</summary>
public enum InterceptorDoctrineChoice
{
    /// <summary>Never.</summary>
    Hold,
    /// <summary>At missiles aimed at this ship.</summary>
    Tight,
    /// <summary>At missiles aimed at this ship or a friendly ship.</summary>
    Free,
}

/// <summary>A ship's point defence settings and what it has to fight missiles with.</summary>
/// <param name="ShotsPerIncoming">Interceptors in flight wanted per incoming missile.</param>
/// <param name="Mounts">Working point defence mounts.</param>
/// <param name="InterceptorsInFlight">This ship's interceptors still flying.</param>
public sealed record PointDefenceSnapshot(
    PointDefenceModeChoice Mode,
    TargetingPriorityChoice Priority,
    InterceptorDoctrineChoice Doctrine,
    int ShotsPerIncoming,
    int Mounts,
    int InterceptorsInFlight);

/// <summary>
/// Emission control and sensor pointing for the owner of a ship, colony or fleet (docs/plans/sensor-rework.md, steps 4
/// and 5). For a fleet, <see cref="Level"/> is the most emitting of its ships and <see cref="Mixed"/> says they differ.
/// </summary>
public sealed record EmconView(EmconSetting Level, bool Mixed = false) : IComponentView
{
    /// <summary>When a hostile torch last reached this ship or colony at main-beam strength (it was painted), and by what.</summary>
    public DateTime? LastPaintedAt { get; init; }
    public string LastPaintedBy { get; init; } = "";
    /// <summary>The ship's or colony's active sensors and where each points.</summary>
    public IReadOnlyList<ActiveSensorPointingRow> ActiveSensors { get; init; } = Array.Empty<ActiveSensorPointingRow>();
}

/// <summary>One active sensor: its torch power, its pointing and (for a lock) its target.</summary>
public sealed record ActiveSensorPointingRow(string ComponentInstanceId, string Name, double TorchPower_W, SensorPointingSetting Pointing,
    int LockTargetId, string LockTargetName, bool TorchOn, double SweepPointings, double SweepDwell_s);

/// <summary>Contact identification levels (the engine's ContactIdLevel).</summary>
public enum ContactIdLevelView
{
    Blip = 0,
    Size = 1,
    Class = 2,
    Identified = 3,
}

/// <summary>
/// What the viewing faction's sensors know of an entity it does not own (docs/plans/sensor-rework.md, phase 5 and the
/// identification ladder): the level reached, a label at that level ("Unknown object", "Object, ~40 m", "Ship, Frigate
/// class" or the name), the estimates with error bars, whether the range is known or only a bearing, and the spectra for
/// the contact panel's triangle view.
/// </summary>
public sealed record ContactView(ContactIdLevelView Level, string Label, double Quality, double SignalToNoise, double ResolutionElements,
    bool RangeKnown, double RangeRelativeError, double EstimateRelativeError) : IComponentView
{
    /// <summary>Mass estimate, kg, and its ±; null below Size.</summary>
    public double? MassEstimateKg { get; init; }
    public double MassErrorKg { get; init; }
    /// <summary>Speed estimate, m/s, and its ±.</summary>
    public double? SpeedEstimate_ms { get; init; }
    public double SpeedError_ms { get; init; }
    /// <summary>When it was last detected.</summary>
    public DateTime LastDetection { get; init; }
    /// <summary>It is painting us (a torch of its reached one of ours at main-beam strength) within the last scan or so.</summary>
    public bool PaintingUs { get; init; }
    /// <summary>The flux, W/m² per waveform, reaching the faction's best-placed receiver (min, peak, max nm; magnitude).</summary>
    public IReadOnlyList<SpectrumTriangle> Spectrum { get; init; } = Array.Empty<SpectrumTriangle>();
    /// <summary>That receiver's upside-down V: band min, ideal, max nm, best and worst sensitivity, W/m².</summary>
    public SensorV? BestSensor { get; init; }
    /// <summary>Our sensors have lost it: the position is predicted from how it was moving at <see cref="LastDetection"/>.</summary>
    public bool IsGhost { get; init; }
    /// <summary>The faction whose sensors hold it, when it is another's that shares them; null for our own contact.</summary>
    public string? SharedBy { get; init; }
    /// <summary>The player tracks it (<see cref="SetContactTrackCommand"/>).</summary>
    public bool Tracked { get; init; }
    /// <summary>The tracked contact's range alert (<see cref="SetContactRangeAlertCommand"/>); null without one.</summary>
    public ContactRangeAlertView? RangeAlert { get; init; }
}

/// <summary>Alert when a tracked contact comes within <paramref name="Range_m"/> of <paramref name="TargetId"/>. <paramref name="Inside"/>: it is there now.</summary>
public sealed record ContactRangeAlertView(int TargetId, string TargetName, double Range_m, bool Inside);

/// <summary>A signal triangle: zero at min and max, peak at the middle (an EMWaveForm and its magnitude).</summary>
public sealed record SpectrumTriangle(double Min_nm, double Peak_nm, double Max_nm, double Magnitude)
{
    /// <summary>
    /// For a star's light, and the starlight a target reflects: its temperature, K, so the graph draws Planck's curve
    /// (<see cref="Pulsar4X.Sensors.BlackbodySpectrum"/>) instead of the triangle. 0: drawn as the triangle.
    /// </summary>
    public double StarCurve_K { get; init; }
}

/// <summary>A receiver's upside-down V: best sensitivity at its ideal wavelength, worst at its band's edges.</summary>
public sealed record SensorV(double Min_nm, double Ideal_nm, double Max_nm, double Best_Wm2, double Worst_Wm2, string Name = "");

/// <summary>One fire-control component: its current target, engagement state, and assigned weapons.</summary>
public sealed record FireControlSnapshot(
    string Id,
    string Name,
    int? TargetId,
    string? TargetName,
    bool IsEngaging)
{
    public IReadOnlyList<string> AssignedWeaponIds { get; init; } = Array.Empty<string>();

    /// <summary>With a colony target: the installation (slot id) aimed at; null for the whole colony.</summary>
    public string? AimSlotId { get; init; }
    /// <summary>With a colony target: in how many seconds its ground attack missiles are to strike (0 once that time has come); null as soon as they can.</summary>
    public double? GroundStrikeInS { get; init; }

    /// <summary>Weapons may fire: the fire control's own torch lock (FireControlTrack.Locked).</summary>
    public bool Locked { get; init; }
    /// <summary>The target is out of line of sight: a colony below the horizon (FireControlTrack.BelowHorizon).</summary>
    public bool BelowHorizon { get; init; }
    /// <summary>The torch has the target's echo.</summary>
    public bool ActiveLock { get; init; }
    /// <summary>The faction has a sensor contact on the target: the fire control knows roughly where to point.</summary>
    public bool HasContact { get; init; }
    /// <summary>Echo × gain over the threshold, 1 at the lock range; 0 with no echo.</summary>
    public double SignalToNoise { get; init; }
    /// <summary>A colony target's ground clutter over the noise (FireControlTrack.ClutterToNoise): over 1 the lock is clutter-limited.</summary>
    public double ClutterToNoise { get; init; }
    /// <summary>The torch is on (heard by every receiver in band).</summary>
    public bool TorchOn { get; init; }
    /// <summary>The torch's power, W.</summary>
    public double TorchPower_W { get; init; }
    /// <summary>Lock range against this target, m; 0 before the first update.</summary>
    public double LockRange_m { get; init; }
    /// <summary>Seconds since the track's estimate was last updated; infinity with none.</summary>
    public double TrackAge_s { get; init; } = double.PositiveInfinity;
}

/// <summary>One weapon component: its fire-control assignment, magazine state and loaded ordnance.</summary>
public sealed record WeaponSnapshot(
    string Id,
    string Name,
    string? FireControlId,
    int MagazineCurrent,
    int MagazineSize,
    string? OrdnanceId,
    string? OrdnanceName,
    long OrdnanceStored)
{
    /// <summary>A launcher loaded with an anti-missile interceptor: point defence fires it, per the interceptor doctrine.</summary>
    public bool IsInterceptor { get; init; }
}

/// <summary>An ordnance design with how many units the entity holds in cargo.</summary>
public sealed record OrdnanceStoreItem(string Id, string Name, long Stored);

/// <summary>A colony's mining operation joined with its planet's deposits and stockpile — one row per
/// known mineral. Amounts are masked to what the requesting faction has surveyed.</summary>
public sealed record ColonyMiningView(int NumberOfMines)
    : IComponentView
{
    public IReadOnlyList<MineralMiningRow> Minerals { get; init; } = Array.Empty<MineralMiningRow>();

    /// <summary>The mines installed here, one row per design, with how many of it.</summary>
    public IReadOnlyList<MineDesignView> Mines { get; init; } = Array.Empty<MineDesignView>();

    /// <summary>Every mine design the faction has and has not marked obsolete (Count 0), for "build mines here".</summary>
    public IReadOnlyList<MineDesignView> MineDesigns { get; init; } = Array.Empty<MineDesignView>();

    /// <summary>
    /// What scales the mines' rate when they dig, each 0..1 (1 is no loss): infrastructure capacity, the mining power
    /// tier's share of demand, the mining staffing share, and food and water. <see cref="MineralMiningRow.AnnualProduction"/>
    /// is before these; multiply by <see cref="OutputFactor"/> for what the mines dig at today's factors.
    /// </summary>
    public double Infrastructure { get; init; } = 1;
    public double Power { get; init; } = 1;
    public double Staff { get; init; } = 1;
    public double Needs { get; init; } = 1;
    public double OutputFactor => Infrastructure * Power * Staff * Needs;
}

/// <summary>
/// A mine design: its layer, what it digs as main products (at its top rate) and as by-products, and its rate for one
/// mine before accessibility and the colony's factors, kg a year. <see cref="Count"/> is how many are installed (0 for a
/// design in <see cref="ColonyMiningView.MineDesigns"/>).
/// </summary>
public sealed record MineDesignView(
    string DesignId,
    string Name,
    DepositLayer Layer,
    int Count,
    IReadOnlyList<string> MainMinerals,
    IReadOnlyList<string> ByProducts,
    long KgPerYear);

public sealed record MineralMiningRow(
    int MineralId,
    string Name,
    string Description,
    long? Stockpile,           // null when the colony has no storage at all
    long? AvailableToMine,     // null when the faction's survey data can't resolve the amount
    double Accessibility,
    long AnnualProduction,     // 0 when the colony can't mine this mineral
    bool CanMine,
    DepositLayer Layer = DepositLayer.Crust)
{
    /// <summary>Annual production of this mineral by every colony on the body, all factions included
    /// (multi-faction phase 1). Equals <see cref="AnnualProduction"/> for a lone colony.</summary>
    public long BodyAnnualProduction { get; init; }

    /// <summary>Years until <see cref="AvailableToMine"/> runs out at <see cref="BodyAnnualProduction"/>.
    /// Null when nothing on the body mines it or the amount is not surveyed.</summary>
    public double? YearsToDepletion { get; init; }

    /// <summary>Units the colony's stores can still take of this mineral; null when it has no store for its cargo type.
    /// A main product stops when this is 0; a by-product is thrown away.</summary>
    public long? StoreRoom { get; init; }
}

/// <summary>A cohort's kind. A cohort is never idle. Idle remains so an old snapshot still reads.</summary>
public enum AcademyCourseKind
{
    Idle,
    Class,
    Command,
    /// <summary>A crew (ratings) course: graduates go into the colony's crew pool. Crew plan phase 2.</summary>
    Crew,
}

/// <summary>
/// Owning faction only. This colony's candidate pool, and every candidate in the faction's pools for the picker.
/// <see cref="EmptyReason"/> is set when this colony has no candidates. <see cref="FactionCandidates"/> lists our own
/// candidates first, then candidates of known factions that let us hire them (<see cref="CandidateView.Foreign"/>).
/// </summary>
public sealed record RecruitmentView(
    IReadOnlyList<CandidateView> Candidates,
    string? EmptyReason,
    IReadOnlyList<CandidateView> FactionCandidates) : IComponentView;

/// <summary>One person who could be hired. Wage is a placeholder until payroll exists. Our own candidates cost nothing to hire. A candidate from another faction costs a one-off <see cref="Fee"/>, paid to that faction.</summary>
public sealed record CandidateView(
    int Id,
    string Name,
    int Age,
    int ColonyId,
    string Location,
    int Wage,
    string LabCategory,
    int MaxLabs)
{
    /// <summary>The wage for the current game month (Wage per day × days in the month), cr.</summary>
    public int WagePerMonth { get; init; }

    /// <summary>The candidate's portrait seed. It stays the same after hiring: the hired person's <see cref="CommanderSnapshot.PortraitSeed"/> equals this.</summary>
    public int PortraitSeed { get; init; }

    /// <summary>Always <see cref="PortraitRoles.Candidate"/>.</summary>
    public string PortraitRole { get; init; } = PortraitRoles.Candidate;
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human".</summary>
    public string PortraitSpecies { get; init; } = "human";

    /// <summary>True for a candidate of another faction. Hiring them pays <see cref="Fee"/> to <see cref="HomeFaction"/>.</summary>
    public bool Foreign { get; init; }

    /// <summary>The candidate's home faction, for a foreign candidate. -1 and "" for our own.</summary>
    public int HomeFactionId { get; init; } = -1;
    public string HomeFaction { get; init; } = "";

    /// <summary>The one-off fee for a foreign candidate, cr. 0 for our own.</summary>
    public long Fee { get; init; }

    /// <summary>Why we cannot hire this candidate now (a fee we cannot pay, no free civilians at their colony). Empty when we can.</summary>
    public string HireRefusal { get; init; } = "";
}

/// <summary>Every mounted academy on a colony, plus the people a recruit cohort would draw on.</summary>
public sealed record NavalAcademyView(
    IReadOnlyList<NavalAcademyClassView> Academies,
    long Population,
    int PeoplePerEnsign) : IComponentView;

/// <summary>One mounted academy. Class size is how many students can be enrolled at once.</summary>
public sealed record NavalAcademyClassView(
    int ComponentId,
    int ClassSize,
    int TrainingPeriodMonths,
    int SeatsInUse,
    int MeanCap,
    IReadOnlyList<AcademyCohortView> Cohorts)
{
    /// <summary>Crew-course seats, separate from the officer seats in <see cref="ClassSize"/>, people.</summary>
    public int CrewSeats { get; init; }

    /// <summary>Crew-course seats taken by running crew cohorts, people.</summary>
    public int CrewSeatsInUse { get; init; }

    /// <summary>Length of a crew course, months.</summary>
    public int CrewCourseLengthMonths { get; init; }

    /// <summary>Date the next crew cohort graduates into the pool. Null when no crew course runs.</summary>
    public DateTime? NextCrewGraduation { get; init; }

    /// <summary>People in the cohort graduating at <see cref="NextCrewGraduation"/>. 0 when none.</summary>
    public int NextCrewGraduationCount { get; init; }

    /// <summary>Why a crew course cannot start now (e.g. no free crew seats, too few colonists). Empty when it can.</summary>
    public string CrewCourseReason { get; init; } = "";

    /// <summary>"Paused: funds negative" (<see cref="FundsText.PausedFundsNegative"/>) while new courses are refused for negative funds. Empty otherwise.</summary>
    public string FundsReason { get; init; } = "";
}

/// <summary>One run. A class enrolls <see cref="Count"/> recruits. A command course is one officer.</summary>
public sealed record AcademyCohortView(
    int CohortId,
    AcademyCourseKind Course,
    int Count,
    DateTime Graduation,
    int OfficerId,
    int PopulationTaken);

// --------------------------------------------------------------------------------------------
// Industry (production lines) and local construction. Owner-only.
// --------------------------------------------------------------------------------------------

/// <summary>An entity's industrial capability: its production lines, their job queues, and what
/// each line can build (with cost previews against the local stockpile).</summary>
public sealed record IndustryView(IReadOnlyList<ProductionLineView> ProductionLines) : IComponentView
{
    /// <summary>Ship launch pads on this colony: one per launch pad of each site-built Spaceport. Empty when the colony has none (a Prefab Spaceport moves cargo only).</summary>
    public IReadOnlyList<LaunchPadStateView> Pads { get; init; } = Array.Empty<LaunchPadStateView>();

    /// <summary>Item 74: the pad key (<see cref="LaunchPadStateView.Id"/>) of each recent ship or yard hull launch, oldest first.</summary>
    public IReadOnlyList<string> RecentLaunchPads { get; init; } = Array.Empty<string>();

    /// <summary>How many ships and yard hulls have launched from this colony's pads.</summary>
    public int Launches { get; init; }

    /// <summary>How heavy a ship the place can build and launch. Null on a ship that is not a station.</summary>
    public LaunchLimitView? LaunchLimit { get; init; }

    /// <summary>ADA-352: the launch fuel this colony's Spaceport burns for cargo and ships. Null when it has no Spaceport on the ground.</summary>
    public SpaceportFuelView? SpaceportFuel { get; init; }

    /// <summary>The seated industry head's entity id on this colony. -1 when the seat is empty or this entity is not a colony.</summary>
    public int IndustryHeadId { get; init; } = -1;

    /// <summary>The industry head's name. Null when the seat is empty.</summary>
    public string? IndustryHeadName { get; init; }

    /// <summary>The industry head's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int IndustryHeadPortraitSeed { get; init; }

    /// <summary>The industry head's <see cref="PortraitRoles"/> value (<c>industry-head</c> while seated). Empty when there is no one in the post.</summary>
    public string IndustryHeadPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string IndustryHeadPortraitSpecies { get; init; } = "";

    /// <summary>Owner only. This faction's ships in transfer range that the colony could scrap (<c>RecycleShipCommand</c>); <see cref="RecycleCandidateView.Refusal"/> says why one cannot.</summary>
    public IReadOnlyList<RecycleCandidateView> RecycleShips { get; init; } = Array.Empty<RecycleCandidateView>();

    /// <summary>Owner only. Component and installation designs in the warehouse that could be recycled (<c>RecycleComponentCommand</c>).</summary>
    public IReadOnlyList<RecycleCandidateView> RecycleItems { get; init; } = Array.Empty<RecycleCandidateView>();

    /// <summary>
    /// Owner only. Item units, by design id, that the jobs already queued on this colony's lines will still make
    /// (the engine's queued supply, as used when the industry head queues refit parts). Designs with none are absent.
    /// </summary>
    public IReadOnlyDictionary<string, long> QueuedOutput { get; init; } = new Dictionary<string, long>();
}

/// <summary>
/// Something a colony could recycle. <see cref="Kind"/> is "Ship" or "Component". <see cref="LineId"/> is the line the
/// job would go on (null when none can take it); <see cref="Refusal"/> is empty when it can be queued.
/// </summary>
public sealed record RecycleCandidateView(string Kind, int ShipEntityId, string DesignId, string Name, long Available, string? LineId)
{
    /// <summary>What one item returns to the warehouse.</summary>
    public IReadOnlyList<ResourceRequirement> Returns { get; init; } = Array.Empty<ResourceRequirement>();

    /// <summary>Industry points per item.</summary>
    public long PointCost { get; init; }

    public string Refusal { get; init; } = "";
}

/// <summary>What a recycle job adds to its <see cref="IndustryJobView"/>. Progress and counts are the job's own.</summary>
public sealed record RecycleJobInfo(string Kind, int ShipEntityId, string DesignId)
{
    /// <summary>What each item returns to the warehouse.</summary>
    public IReadOnlyList<ResourceRequirement> Returns { get; init; } = Array.Empty<ResourceRequirement>();

    /// <summary>Why it waits (ship out of range, cargo aboard with no room ashore, part gone from the warehouse). Empty when it can run.</summary>
    public string WaitReason { get; init; } = "";
}

/// <summary>
/// ADA-352: a colony Spaceport's launch fuel. <see cref="UpKgPerKg"/> and <see cref="DownKgPerKg"/> are kg of it burned per kg of
/// cargo to and from a ship in low orbit (the rocket equation at the fuel's exhaust velocity); down is the deorbit burn alone where
/// the air brakes the cargo (<see cref="Aerobraking"/>), else a powered landing.
/// </summary>
public sealed record SpaceportFuelView(string FuelId, string FuelName, IReadOnlyList<SpaceportFuelOption> Options)
{
    public double ExhaustVelocity_mps { get; init; }
    public double UpDv_mps { get; init; }
    public double DownDv_mps { get; init; }
    public double UpKgPerKg { get; init; }
    public double DownKgPerKg { get; init; }
    public bool Aerobraking { get; init; }
    /// <summary>Launch fuel the colony may burn now, kg.</summary>
    public double Available_kg { get; init; }
}

/// <summary>One launch fuel a Spaceport may burn: id, display name, exhaust velocity (m/s) and the kg it burns per kg lifted to low orbit.</summary>
public sealed record SpaceportFuelOption(string FuelId, string Name, double ExhaustVelocity_mps, double UpKgPerKg)
{
    /// <summary>How much of it the colony may burn now, kg.</summary>
    public double Available_kg { get; init; }
}

/// <summary>One Spaceport launch pad: <see cref="MaxTonnage"/> is the heaviest ship it can launch, kg.</summary>
public sealed record LaunchPadStateView(long MaxTonnage, bool Free)
{
    /// <summary>False when the pad is rated too low for low orbit here; its <see cref="MaxTonnage"/> is then 0.</summary>
    public bool ReachesOrbit { get; init; } = true;

    /// <summary>The ship on the pad. Empty when the pad is free.</summary>
    public string ShipName { get; init; } = "";

    /// <summary>The design of the ship on the pad. Empty when the pad is free.</summary>
    public string ShipDesignName { get; init; } = "";

    /// <summary>Mass of the ship on the pad, kg (the same unit as <see cref="MaxTonnage"/>). 0 when free.</summary>
    public long ShipMass { get; init; }

    /// <summary>The pad's id at its colony, for <see cref="SetLaunchPadFuelCommand"/>.</summary>
    public string Id { get; init; } = "";

    /// <summary>Id of the propellant this pad burns: one of <see cref="SpaceportFuelView.Options"/>.</summary>
    public string LaunchFuelId { get; init; } = "";

    /// <summary>Display name of the propellant this pad burns.</summary>
    public string LaunchFuel { get; init; } = "";

    /// <summary>When this pad next sends a ship up. Null when nothing is due on it, or its ship is held.</summary>
    public DateTime? NextLaunch { get; init; }

    /// <summary>The ship that goes up at <see cref="NextLaunch"/>: on the pad, in the queue or still in a yard. "A, B" when it sends two up on that run. Empty when none is due.</summary>
    public string NextShipName { get; init; } = "";

    /// <summary>Why the ship on this pad has not launched, e.g. "Not enough RP-1". Empty when it can go or the pad is free.</summary>
    public string Reason { get; init; } = "";

    /// <summary>Crew the design on this pad needs, people. 0 when the pad is free.</summary>
    public int CrewRequired { get; init; }

    /// <summary>Crew the ship will take aboard at launch: min(required, berths, colony pool), people (an NPC colony crews from its population).</summary>
    public int CrewToBoard { get; init; }

    /// <summary>True when the ship would launch with fewer crew than it needs.</summary>
    public bool CrewShort { get; init; }

    /// <summary>The launch-short warning, e.g. "Launches with 12/28 crew; train crew at an academy". Empty when not short.</summary>
    public string CrewWarning { get; init; } = "";

    /// <summary>"Paused: funds negative" (<see cref="FundsText.PausedFundsNegative"/>) while launches are held for negative funds. Empty otherwise.</summary>
    public string FundsReason { get; init; } = "";
}

public sealed record ProductionLineView(
    string Id,
    string Name,
    /// <summary>Industry points the line applies per day to its current (head) job; 0 when idle.</summary>
    double CurrentRatePerDay)
{
    public IReadOnlyList<IndustryJobView> Jobs { get; init; } = Array.Empty<IndustryJobView>();
    public IReadOnlyList<ConstructibleItemView> Constructibles { get; init; } = Array.Empty<ConstructibleItemView>();

    /// <summary>True when this line builds hulls. Slip size is gross tonnage, compared to ship mass.</summary>
    public bool IsShipyard { get; init; }

    /// <summary>True when the line is in orbit: an orbital facility over a colony, or any line on a station.</summary>
    public bool IsOrbital { get; init; }

    /// <summary>True for a zero-G line: one in orbit that builds no hulls. It alone runs recipes that need zero-G.</summary>
    public bool IsZeroG { get; init; }

    /// <summary>
    /// Repeat-job efficiency (industry progression plan v2 item 7): the recipe this line has practised, by display name, and the
    /// throughput it has gained on it (0.025 a batch in a row, up to 0.25). Empty and 0 when the line has none.
    /// </summary>
    public string RepeatItemName { get; init; } = "";
    public double RepeatBonus { get; init; }

    public double SlipSize { get; init; }

    public IReadOnlyList<YardHullView> Hulls { get; init; } = Array.Empty<YardHullView>();

    /// <summary>Ship-refit points per day on this colony. Zero when the yard has no refit rate.</summary>
    public long RefitPointsPerDay { get; init; }

    /// <summary>Refit points every refit pays once on top of its parts' <see cref="RefitPartView.Cost"/> (ShipRefitJob.SetupCost).</summary>
    public long RefitSetupCost { get; init; }

    public IReadOnlyList<RefitShipView> RefitShips { get; init; } = Array.Empty<RefitShipView>();

    public IReadOnlyList<RefitPartView> RefitCargo { get; init; } = Array.Empty<RefitPartView>();

    /// <summary>Obsolete: always empty. Refit jobs are IndustryJobView entries in the line's Jobs, with <see cref="IndustryJobView.Refit"/> set.</summary>
    public IReadOnlyList<RefitJobView> RefitJobs { get; init; } = Array.Empty<RefitJobView>();

    /// <summary>Faction ship designs the refit pane can target. Empty when this line is not a yard.</summary>
    public IReadOnlyList<RefitTargetView> RefitTargets { get; init; } = Array.Empty<RefitTargetView>();

    /// <summary>Design name of the facility this line belongs to. Empty when none is found.</summary>
    public string FacilityDesignName { get; init; } = "";

    /// <summary>Other faction designs with the facility's TemplateID. Never the current design.</summary>
    public IReadOnlyList<FacilityUpgradeView> UpgradeTargets { get; init; } = Array.Empty<FacilityUpgradeView>();

    /// <summary>True while an upgrade for this line is in the colony's installation queue.</summary>
    public bool UpgradeInProgress { get; init; }

    /// <summary>Why the Upgrade button is disabled. Empty when it can open the picker.</summary>
    public string UpgradeReason { get; init; } = "";

    /// <summary>
    /// Set on an agriculture (farm) line: farms grow food on their own and take no jobs, so the Industry window shows this
    /// in place of the job queue. Null on every other line.
    /// </summary>
    public PassiveFarmView? Farm { get; init; }
}

/// <summary>
/// A farm line's passive state. Farms grow food daily until the colony's food stock reaches <see cref="FoodCap"/>; the
/// pause switch (<see cref="SetFarmsPausedCommand"/>) is the colony's, so every farm line of a colony shows the same
/// <see cref="Paused"/>, <see cref="Status"/>, <see cref="FoodStock"/> and <see cref="FoodCap"/>.
/// </summary>
public sealed record PassiveFarmView(
    /// <summary>The good the farms grow (the food role's cargo id) and its name.</summary>
    string FoodId,
    string FoodName,
    bool Paused,
    /// <summary>A <see cref="PassiveFarmStatus"/> value.</summary>
    string Status,
    /// <summary>Food this line grows on the next day, kg: its share of the colony's farm output (0 while paused).</summary>
    double CurrentPerDay,
    /// <summary>The line's farm points: kg a day at full power, staff and room.</summary>
    double MaxPerDay,
    long FoodStock,
    /// <summary>Where the farms stop: the Food stock rule's Make plus 30 days of eating, else the food row's Max, else 180 days of use.</summary>
    long FoodCap);

/// <summary>Values of <see cref="PassiveFarmView.Status"/>, in the order they win when several apply.</summary>
public static class PassiveFarmStatus
{
    public const string Paused = "Paused";
    public const string NoPower = "No power";
    public const string WaitingOnWater = "Waiting on water";
    public const string AtCap = "At cap";
    public const string Growing = "Growing";
}

/// <summary>A design a facility can be upgraded to. The cost is the normal mount or assemble cost.</summary>
public sealed record FacilityUpgradeView(
    string DesignId,
    string Name,
    /// <summary>Mount (a crate from the warehouse) or Assemble (site-only, spends the recipe).</summary>
    string Kind,
    /// <summary>Installation points: mount cost of the crate, or the design's industry point cost.</summary>
    long PointCost)
{
    /// <summary>Recipe for an assemble, with local stock. Empty for a mount.</summary>
    public IReadOnlyList<IndustryCostItem> Costs { get; init; } = Array.Empty<IndustryCostItem>();

    /// <summary>Why this design cannot be queued now. Empty when it can.</summary>
    public string Reason { get; init; } = "";

    /// <summary>The design is marked obsolete; an upgrade to it is refused.</summary>
    public bool IsObsolete { get; init; }

    /// <summary>Stats where this design differs from the facility's current design, one row each. Empty when none differ.</summary>
    public IReadOnlyList<DesignStatChange> Changes { get; init; } = Array.Empty<DesignStatChange>();
}

/// <summary>One stat that differs between two designs, per unit. A stat one design lacks is 0 on that side.</summary>
public sealed record DesignStatChange(
    string Name,
    double Old,
    double New,
    /// <summary>Unit text from the template, or empty.</summary>
    string Unit,
    /// <summary>1 when a higher value is better, -1 when a lower one is, 0 when neither is clear.</summary>
    int BetterDirection);

/// <summary>A ship in transfer range of a shipyard line.</summary>
public sealed record RefitShipView(int EntityId, string Name, long Mass, bool OverSlip)
{
    public string SlipReason { get; init; } = "";

    public IReadOnlyList<RefitPartView> Parts { get; init; } = Array.Empty<RefitPartView>();
}

/// <summary>A ship part on the ship or in the warehouse. Cost is the refit points to remove or mount it (ShipRefitJob.PartCost).</summary>
public sealed record RefitPartView(int ComponentId, string Name, long Mass, long Cost)
{
    /// <summary>Component design id. The refit diff matches on this, not on the instance.</summary>
    public string DesignId { get; init; } = "";
}

/// <summary>A ship design the refit pane can turn the selected ship toward.</summary>
public sealed record RefitTargetView(string DesignId, string Name)
{
    public IReadOnlyList<RefitTargetPartView> Parts { get; init; } = Array.Empty<RefitTargetPartView>();

    /// <summary>The design is marked obsolete; a new refit to it is refused.</summary>
    public bool IsObsolete { get; init; }
}

/// <summary>One component design and how many copies a target ship design carries.</summary>
public sealed record RefitTargetPartView(string DesignId, string Name, int Count)
{
    /// <summary>Refit points to mount one of these (ShipRefitJob.PartCost).</summary>
    public long Cost { get; init; }
}

/// <summary>A component design the target needs that is not on the ship or in the warehouse.</summary>
public sealed record RefitMissingPartView(string DesignId, string Name, int Count)
{
    /// <summary>Refit points to mount one of these once built (ShipRefitJob.PartCost).</summary>
    public long Cost { get; init; }
}

/// <summary>Suggested checks and the parts still to build, for one target design.</summary>
public sealed record RefitDesignDiffResult(
    IReadOnlyList<int> RemoveInstanceIds,
    IReadOnlyList<int> MountInstanceIds,
    IReadOnlyList<RefitMissingPartView> Missing);

/// <summary>Obsolete: refit jobs are <see cref="IndustryJobView"/> entries now.</summary>
public sealed record RefitJobView(string ShipName, long PointCost, long PointsAccumulated, double Progress);

/// <summary>Shown on the ship while a refit names it. Not an editor.</summary>
public sealed record ShipRefitView(string YardName, long PointCost, long PointsAccumulated, double Progress) : IComponentView
{
    public IReadOnlyList<string> Removing { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Mounting { get; init; } = Array.Empty<string>();
}

/// <summary>A finished hull waiting on a shipyard line.</summary>
public sealed record YardHullView(string DesignId, string DesignName, string Name, long Mass, string Reason);

public sealed record IndustryJobView(
    string JobId,
    string Name,
    int NumberCompleted,
    int NumberOrdered,
    bool Repeat,
    string Status,
    bool MissingResources,
    double PercentComplete,
    long ProductionPointsLeft)
{
    /// <summary>What the job still needs (names pre-resolved), for status tooltips.</summary>
    public IReadOnlyList<ResourceRequirement> RemainingRequirements { get; init; } = Array.Empty<ResourceRequirement>();

    /// <summary>The design the job makes (the line's <see cref="ConstructibleItemView.DesignId"/>). Empty for refit and recycle jobs.</summary>
    public string DesignId { get; init; } = "";

    /// <summary>Why a production job waits when it is not an input, e.g. a sifting job on a body with nothing to sift. Empty otherwise.</summary>
    public string WaitReason { get; init; } = "";

    /// <summary>
    /// Owning faction only. The inputs this job's current item needs more of than the colony's stockpile holds,
    /// raw resources and buildable parts alike (empty when nothing is short, and for refit jobs). Each entry says
    /// whether this colony can build it and how a one-click queue is built: submit
    /// <c>QueueIndustryJobCommand(colonyId, entry.LineId, entry.DesignId, entry.QueueQuantity, false, false)</c>.
    /// The quantity is what the industry head's automatic chaining would queue for the same shortfall.
    /// </summary>
    public IReadOnlyList<MissingInputView> MissingInputs { get; init; } = Array.Empty<MissingInputView>();

    /// <summary>Crew one unit of a ship design job needs, people. 0 for anything that is not a ship.</summary>
    public int CrewRequired { get; init; }

    /// <summary>
    /// Ship jobs: warning that the colony's crew pool will not fill this ship when it launches, e.g.
    /// "Pool 5 of 28 crew; the ship will launch under-crewed". Empty when not short.
    /// </summary>
    public string CrewWarning { get; init; } = "";

    /// <summary>"Paused: funds negative" (<see cref="FundsText.PausedFundsNegative"/>) while the job spends no points for negative funds. Empty otherwise.</summary>
    public string FundsReason { get; init; } = "";

    /// <summary>Non-null on a shipyard refit job: the ship, the designs and the parts. Null on every other job.</summary>
    public RefitJobInfo? Refit { get; init; }

    /// <summary>True for a shipyard refit job.</summary>
    public bool IsRefit => Refit != null;

    /// <summary>Non-null on a recycle job.</summary>
    public RecycleJobInfo? Recycle { get; init; }

    /// <summary>True for a recycle job.</summary>
    public bool IsRecycle => Recycle != null;
}

/// <summary>
/// What a refit job in a shipyard line's job list adds to its <see cref="IndustryJobView"/>.
/// Progress is the job's own PercentComplete and ProductionPointsLeft; a refit is one item (1 of 1).
/// <see cref="WaitReason"/> is why a MissingResources refit waits.
/// </summary>
public sealed record RefitJobInfo(int ShipEntityId, string ShipName, string FromDesign, string ToDesign)
{
    /// <summary>Names of the parts coming off the ship.</summary>
    public IReadOnlyList<string> Removing { get; init; } = Array.Empty<string>();

    /// <summary>Names of the parts going on: those claimed in the warehouse and those still awaited.</summary>
    public IReadOnlyList<string> Mounting { get; init; } = Array.Empty<string>();

    /// <summary>Names of the parts not in the warehouse yet (also in <see cref="Mounting"/>). Empty when none are awaited.</summary>
    public IReadOnlyList<string> WaitingFor { get; init; } = Array.Empty<string>();

    /// <summary>Why the refit is stalled: "That ship is not in transfer range.", "That part is not on the ship." or "Waiting for <part>[, <part>]". Storage type and room never stall it. Empty when it can run.</summary>
    public string WaitReason { get; init; } = "";

    /// <summary>The yard's ship-refit points per day, shared by every refit job on the colony. Days left is about ProductionPointsLeft / PointsPerDay.</summary>
    public long PointsPerDay { get; init; }
}

public sealed record ResourceRequirement(string Name, long Amount)
{
    /// <summary>The good's cargo or design id; empty where the row was not made for one.</summary>
    public string ItemId { get; init; } = "";
}

/// <summary>The kinds of production line that can build a missing input, for <see cref="MissingInputView.LineKind"/>.</summary>
public static class IndustryLineKinds
{
    /// <summary>A line that turns raw resources into processed materials (e.g. plastic).</summary>
    public const string Refinery = "Refinery";
    /// <summary>A line that builds components, installations and the like.</summary>
    public const string Factory = "Factory";
    /// <summary>A line that builds ship hulls.</summary>
    public const string Shipyard = "Shipyard";
}

/// <summary>
/// One input a job is short of at this colony (see <see cref="IndustryJobView.MissingInputs"/>). Quantities are for
/// the job's current item, as <see cref="IndustryJobView.RemainingRequirements"/> is.
/// </summary>
/// <param name="ItemId">The resource or design id the job's cost table uses for this input.</param>
/// <param name="Name">Display name.</param>
/// <param name="Required">Units the current item still needs.</param>
/// <param name="InStock">Units the colony's stockpile holds now, less what the colony's other queued jobs still need of it.</param>
/// <param name="Short">Units still missing: <c>Required - InStock</c>, always above 0.</param>
public sealed record MissingInputView(string ItemId, string Name, long Required, long InStock, long Short)
{
    /// <summary>
    /// True when a production line on this colony can build the input: it is a buildable design (not a raw mineral)
    /// and a line here takes its type. When false, <see cref="DesignId"/>, <see cref="LineId"/> and the other queue
    /// fields are empty or 0 and the client should show no Queue button.
    /// </summary>
    public bool CanBuild { get; init; }

    /// <summary>
    /// Units the colony's stockpile holds now, before the other queued jobs' needs are taken off. <see cref="InStock"/>
    /// is what is left of this after them, so <c>Stored</c> above <see cref="InStock"/> means stock is held but reserved.
    /// </summary>
    public long Stored { get; init; }

    /// <summary>
    /// Units of this input that jobs already queued on this colony will still make, in item units like
    /// <see cref="Required"/>, <see cref="InStock"/> and <see cref="Short"/> (not jobs): each queued job's remaining batches
    /// (ordered less completed, current batch only) times the recipe's output per batch. An idle stock order counts 0.
    /// What the other queued jobs need beyond the stock is taken off it first. 0 for a raw resource. When this covers <see cref="Short"/>, <see cref="QueueQuantity"/> is 0: queuing again would only duplicate the feeder.
    /// </summary>
    public long Queued { get; init; }

    /// <summary>The design to queue (<c>QueueIndustryJobCommand.DesignId</c>). Empty when <see cref="CanBuild"/> is false.</summary>
    public string DesignId { get; init; } = "";

    /// <summary>The colony's fastest line that takes the input (<c>QueueIndustryJobCommand.ProductionLineId</c>), the same line chaining uses. Empty when not buildable here.</summary>
    public string LineId { get; init; } = "";

    /// <summary>The line's display name. Empty when not buildable here.</summary>
    public string LineName { get; init; } = "";

    /// <summary>
    /// Bottleneck text (industry progression plan v1 item 6): the exact shortage and every route to it, building and trade side
    /// by side, e.g. "Short 7,000 Regolith (have 0). Make: Refinery. Nearest surplus: Mars Outpost has 1,200 spare. Buy: Ceres
    /// Depot sells 4,000 at 2.50 cr." or "… No source anywhere." Worked out once a game day per colony and good.
    /// </summary>
    public string Bottleneck { get; init; } = "";

    /// <summary>One of <see cref="IndustryLineKinds"/>. Empty when not buildable here.</summary>
    public string LineKind { get; init; } = "";

    /// <summary>
    /// The quantity to queue (<c>QueueIndustryJobCommand.Quantity</c>), in jobs (batches), not item units:
    /// <c>ceil((Short - Queued) / the recipe's output per batch)</c>, capped at 65535 (a job's maximum). A recipe that makes
    /// 2 per batch and is 40 short queues 20 (41 short queues 21). Equals what automatic chaining queues. 0 when not
    /// buildable here, and 0 when queued jobs already cover the shortfall (<see cref="CanBuild"/> stays true). A queue can still be rejected
    /// (for example a hull over the slip); show the rejection reason.
    /// </summary>
    public int QueueQuantity { get; init; }
}

/// <summary>The values of <see cref="ConstructibleItemView.ZeroG"/>.</summary>
public static class ZeroGRecipes
{
    /// <summary>Runs only on a zero-G line.</summary>
    public const string Required = "required";
    /// <summary>Runs anywhere, faster and with less scrap on a zero-G line.</summary>
    public const string Bonus = "bonus";
}

/// <summary>One thing that speeds a line up or slows it down for a design, by name, and its factor (1.05 is 5% faster).</summary>
public sealed record EfficiencyPart(string Name, double Factor);

/// <summary>Something a production line can build, with per-unit costs and current local availability
/// so the client can preview a job without engine math.</summary>
public sealed record ConstructibleItemView(
    string DesignId,
    string Name,
    long IndustryPointsPerUnit,
    int OutputAmount,
    /// <summary>Whether the production checkbox can queue a construction mount.</summary>
    bool CanAutoInstall)
{
    public IReadOnlyList<IndustryCostItem> Costs { get; init; } = Array.Empty<IndustryCostItem>();

    /// <summary>
    /// Industry points a day this line puts into the design's industry type, before power, staffing and infrastructure
    /// scale it. 0 when the line has no rate for that type.
    /// </summary>
    public double LinePointsPerDay { get; init; }

    /// <summary>
    /// Job points one of those points does for this design: the line's sector (1.5 for its own, 0.5 for others) times the zero-G bonus.
    /// </summary>
    public double PointFactor { get; init; } = 1;

    /// <summary>
    /// Job points the line does for this design today for each point it is rated for: <see cref="LinePointsPerDay"/> times this is
    /// the true rate. <see cref="PointFactor"/>, practice, power, staffing, infrastructure and the people's needs are all in it.
    /// </summary>
    public double Efficiency { get; init; } = 1;

    /// <summary>What <see cref="Efficiency"/> is the product of. Empty when nothing speeds the line up or slows it down.</summary>
    public IReadOnlyList<EfficiencyPart> EfficiencyParts { get; init; } = Array.Empty<EfficiencyPart>();

    /// <summary>What zero-G does for the recipe (<see cref="ZeroGRecipes"/>). Empty for ground work and for anything not a recipe.</summary>
    public string ZeroG { get; init; } = "";

    /// <summary>A "bonus" recipe's gain on a zero-G line: the extra share of points (0.25), and the share of process scrap left (0.5;
    /// 1 for a recipe that leaves none). 0 and 1 for any other.</summary>
    public double ZeroGPointsGain { get; init; }
    public double ZeroGScrapShare { get; init; } = 1;

    /// <summary>Why a job for it would wait though its inputs are here, e.g. a food tier short of kinds of food. Empty otherwise.</summary>
    public string WaitReason { get; init; } = "";

    /// <summary>Why the checkbox is disabled. Empty when it can queue a mount.</summary>
    public string AutoInstallReason { get; init; } = "";

    /// <summary>Design mass in the same unit as slip size and pad tonnage.</summary>
    public long Mass { get; init; }

    /// <summary>True when this ship design is heavier than the line's slip.</summary>
    public bool OverSlip { get; init; }

    /// <summary>Why the design is disabled in the new-job combo. Empty when it fits the slip.</summary>
    public string SlipReason { get; init; } = "";

    /// <summary>Crew one unit needs, people (a ship design's sum, or a component's own crew).</summary>
    public int CrewRequired { get; init; }

    /// <summary>Ship designs: crew bunks the design has (crew quarters only), people. 0 for components.</summary>
    public int CrewBerths { get; init; }

    /// <summary>Ship designs: officer slots on the design's bridges. 0 for components.</summary>
    public int OfficerSlots { get; init; }

    /// <summary>Ship designs: true when the design has no bridge, so it is automated (CrewRequired is 0, no captain, no orders of its own).</summary>
    public bool Automated { get; init; }

    /// <summary>Ship designs: the designer's crew warning, e.g. "10 berths for 28 crew". Empty when none.</summary>
    public string CrewWarning { get; init; } = "";

    /// <summary>Where a component design can be mounted. 0 for ships and materials.</summary>
    public ComponentMountFlags MountFlags { get; init; }

    /// <summary>Component type, "Ship" for a ship design, or "Material" for a processed material.</summary>
    public string ComponentType { get; init; } = "";

    public bool IsShipDesign { get; init; }

    public bool IsMaterial { get; init; }

    /// <summary>Prefab audit 1219: a prefab facility (colony mount, freightable crate, drop pods). False for ships, materials and site-built facilities.</summary>
    public bool IsPrefab { get; init; }

    /// <summary>The faction marked this design obsolete: a new job for it is refused.</summary>
    public bool IsObsolete { get; init; }

    /// <summary>Component designs: the name of the template the design was made from. Empty for ships and materials.</summary>
    public string TemplateName { get; init; } = "";

    /// <summary>The design's description: a component design's (evaluated from its template's Description formula),
    /// or a processed material's. Empty when there is none (ship designs have none).</summary>
    public string Description { get; init; } = "";
}

public sealed record IndustryCostItem(
    string Name,
    long PerUnit,
    /// <summary>Units currently in the entity's stockpile.</summary>
    long Available,
    /// <summary>Whether the faction could produce/mine more of this input itself.</summary>
    bool CanProduce)
{
    /// <summary>The input's cargo or design id.</summary>
    public string ItemId { get; init; } = "";
}

/// <summary>An entity's installation queue: the daily rate, the jobs, stored crates, and site-only designs.
/// A ship also lists same-faction colonies in transfer range.</summary>
public sealed record ConstructionView(long PointsPerDay) : IComponentView
{
    public IReadOnlyList<ConstructionJobView> BuildQueue { get; init; } = Array.Empty<ConstructionJobView>();
    public IReadOnlyList<ConstructionCrateView> Crates { get; init; } = Array.Empty<ConstructionCrateView>();
    public IReadOnlyList<ConstructionSiteView> SiteDesigns { get; init; } = Array.Empty<ConstructionSiteView>();

    /// <summary>
    /// For a colony with someone doing the industry head's work: crate designs with none in the warehouse that a line here makes.
    /// Adding one to the queue has it built first. Empty with no one to order it.
    /// </summary>
    public IReadOnlyList<ConstructionOrderView> MadeToOrder { get; init; } = Array.Empty<ConstructionOrderView>();

    /// <summary>True when the actor is a ship. Colony Management does not list colonies for a colony.</summary>
    public bool IsShip { get; init; }

    /// <summary>
    /// True for a station, which is a ship that also builds onto itself: <see cref="OwnParts"/> and <see cref="OwnDesigns"/>, queued
    /// with no colony. <see cref="Crates"/> and <see cref="SiteDesigns"/> stay what it can build at a colony.
    /// </summary>
    public bool IsStation { get; init; }

    /// <summary>Parts in a station's hold that it can mount on itself.</summary>
    public IReadOnlyList<ConstructionCrateView> OwnParts { get; init; } = Array.Empty<ConstructionCrateView>();

    /// <summary>Parts a station can make and mount on itself from materials in its hold.</summary>
    public IReadOnlyList<ConstructionSiteView> OwnDesigns { get; init; } = Array.Empty<ConstructionSiteView>();

    public IReadOnlyList<ConstructionColonyView> ColoniesInRange { get; init; } = Array.Empty<ConstructionColonyView>();

    /// <summary>
    /// Construction bay seeding 1219: for a ship, same-faction colonies on the body it orbits that its Construction Bay cannot work
    /// on from here, each with why (the team shuttles down and back up: shuttles that reach, or a Spaceport there).
    /// </summary>
    public IReadOnlyList<ConstructionColonyView> ColoniesBlocked { get; init; } = Array.Empty<ConstructionColonyView>();

    /// <summary>
    /// Construction bay seeding 1219: for a colony, the points its offices spend a day after Industry staffing and power, and why that
    /// is less than <see cref="PointsPerDay"/> (null when it is not). For a station, the points its crew spends.
    /// </summary>
    public long EffectivePointsPerDay { get; init; }

    public string? RateNote { get; init; }
}

/// <summary>
/// A station's surface link: cargo it trades by itself with its owner's colony on the body below, on that colony's launch fuel. Set
/// <see cref="Enabled"/> with <see cref="SetSurfaceLinkCommand"/>, and what it keeps or sends down with <see cref="SetStockRuleCommand"/>.
/// </summary>
public sealed record SurfaceLinkView(bool Enabled) : IComponentView
{
    /// <summary>The colony it is linked to. Null when its owner has none on the body below: the fields under this are then empty.</summary>
    public int? ColonyId { get; init; }

    public string ColonyName { get; init; } = "";

    /// <summary>Lifting and landing rates now, kg/s.</summary>
    public double UpRate_kgs { get; init; }

    public double DownRate_kgs { get; init; }

    /// <summary>The colony's launch fuel, and how much of it launches may use, kg.</summary>
    public string FuelName { get; init; } = "";

    public double FuelAvailable_kg { get; init; }

    /// <summary>Launch fuel burned per kg lifted and per kg landed.</summary>
    public double UpFuelPerKg { get; init; }

    public double DownFuelPerKg { get; init; }

    /// <summary>Why nothing can go up, or come down ("No Spaceport. …", "No launch fuel. …"). Null when it can.</summary>
    public string? UpBlocker { get; init; }

    public string? DownBlocker { get; init; }

    public SurfaceLinkDayView Today { get; init; } = new(0, 0, 0);

    public SurfaceLinkDayView Yesterday { get; init; } = new(0, 0, 0);

    public IReadOnlyList<SurfaceLinkGoodView> Goods { get; init; } = Array.Empty<SurfaceLinkGoodView>();
}

/// <summary>What a surface link moved in one day and the launch fuel it burned, kg.</summary>
public sealed record SurfaceLinkDayView(double Lifted_kg, double Landed_kg, double Fuel_kg);

/// <summary>
/// One good on a surface link, units: aboard, wanted aboard (its jobs' inputs and <paramref name="Keep"/>), and at the colony.
/// <paramref name="Keep"/> and <paramref name="SendAbove"/> are the station's stock rule (Min and Max). With no SendAbove, only what
/// its own lines made (<paramref name="IsProduct"/>) goes down.
/// </summary>
public sealed record SurfaceLinkGoodView(string CargoId, string Name, long Held, long Wanted, long AtColony, long? Keep, long? SendAbove, bool IsProduct);

/// <summary>A crate the industry head can have made for the installation queue; <paramref name="OnTheWay"/> counts those already being made for it, <paramref name="Refusal"/> says why it cannot be installed here.</summary>
public sealed record ConstructionOrderView(string DesignId, string Name, long MountCost, int OnTheWay, string? Refusal);

/// <summary>A same-faction colony in cargo-transfer range of a construction ship; <paramref name="Blocked"/> says why the bay cannot work on it, when it cannot.</summary>
public sealed record ConstructionColonyView(int EntityId, string Name, string? Blocked = null);

public sealed record ConstructionJobView(
    string Name,
    /// <summary>Mount or Assemble.</summary>
    string Kind,
    /// <summary>Point cost copied onto the job when it was queued.</summary>
    long PointCost,
    long PointsAccumulated,
    /// <summary>Progress on the current item, 0.0–1.0.</summary>
    double Progress)
{
    /// <summary>Colony a ship job mounts on. Empty when the actor mounts on itself.</summary>
    public string TargetName { get; init; } = "";

    /// <summary>"Not enough RP-1" while an orbital facility waits for the launch fuel that lifts its next parts. Else empty.</summary>
    public string WaitReason { get; init; } = "";

    /// <summary>Design the job builds. With <see cref="ComponentId"/>, names the job for a move command.</summary>
    public string DesignId { get; init; } = "";

    /// <summary>Crate a mount names. Null for an assemble.</summary>
    public int? ComponentId { get; init; }
}

/// <summary>A warehouse crate that can be mounted. The cost is the mass formula, not the recipe.</summary>
public sealed record ConstructionCrateView(
    int ComponentId,
    string DesignId,
    string Name,
    long MountCost,
    /// <summary>Why this crate cannot be mounted on this colony (a mantle or seabed facility on a body without that layer), from
    /// <c>GeoSurveyLevels.InstallRefusal</c>. Null when it can, and for a ship's view (the target colony is not known yet).</summary>
    string? Refusal = null);

/// <summary>A researched design with no cargo flag. Listed even when its recipe is short.</summary>
public sealed record ConstructionSiteView(string DesignId, string Name, long IndustryPointCosts)
{
    public IReadOnlyList<string> MissingResources { get; init; } = Array.Empty<string>();

    /// <summary>Why this design cannot be built on this colony (see <see cref="ConstructionCrateView.Refusal"/>). Null when it can.</summary>
    public string? Refusal { get; init; }

    /// <summary>The faction marked this design obsolete: assembling a new one is refused.</summary>
    public bool IsObsolete { get; init; }
}

/// <summary>One named contribution to a modified stat (for breakdown tooltips).</summary>
public sealed record ValueModifier(string Name, double Delta);

/// <summary>A stat with its effective value, base value, and the modifiers between them.</summary>
public sealed record ModifiedValue(double Value, double BaseValue, IReadOnlyList<ValueModifier> Modifiers);

/// <summary>A research lab: its design, where it is, who runs it, its economics, and its tech queue
/// (ids into <see cref="ResearchSnapshot.Techs"/>). Only projected for the owning faction.</summary>
public sealed record ResearcherView(
    string DesignName,
    string DesignTemplateName,
    string DesignDescription,
    int LocationId,
    string LocationName,
    int? ScientistId,
    string? ScientistName,
    ModifiedValue CostPerDay,
    ModifiedValue PointsPerDay,
    int FundingLevel,
    IReadOnlyList<string> TechQueue) : IComponentView
{
    /// <summary>The lab's scientist's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int ScientistPortraitSeed { get; init; }

    /// <summary>The lab's scientist's <see cref="PortraitRoles"/> value (<c>scientist</c> while seated). Empty when there is no one in the post.</summary>
    public string ScientistPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string ScientistPortraitSpecies { get; init; } = "";

    /// <summary>Days in the current game month (the research bill is the daily cost times this).</summary>
    public int DaysInMonth { get; init; } = 30;

    /// <summary>
    /// This lab's running cost for the current game month, cr: <see cref="CostPerDay"/> × <see cref="DaysInMonth"/>.
    /// Research costs accrue each day the lab researches and are billed once, on the 1st of the next month.
    /// </summary>
    public decimal CostPerMonth { get; init; }

    /// <summary>When this month's research bill is booked: the 1st of the next game month.</summary>
    public DateTime? NextPayday { get; init; }
}

// --------------------------------------------------------------------------------------------
// Faction research state. Tech progress lives in faction data (not on lab entities), so it's
// pushed as its own faction-scoped snapshot rather than as entity views.
// --------------------------------------------------------------------------------------------

public sealed record TechCategorySnapshot(string Id, string Name);

/// <summary>A technology as the faction sees it: identity, classification, progress, and what the
/// next level unlocks (names pre-resolved server-side).</summary>
public sealed record TechSnapshot(
    string Id,
    string Name,
    string DisplayName,
    string MaxLevelName,
    string Description,
    string CategoryId,
    string CategoryName,
    int Level,
    int MaxLevel,
    int ResearchCost,
    int ResearchProgress,
    bool IsResearchable)
{
    public IReadOnlyList<string> NextLevelUnlocks { get; init; } = Array.Empty<string>();
}

/// <summary>Mirrors the engine's commander classification.</summary>
public enum CommanderKind
{
    Navy,
    Ground,
    Scientist,
    Civilian,
}

/// <summary>A commander's bonus for chooser tooltips; the filter target is pre-resolved to a display name.</summary>
public sealed record CommanderBonusSnapshot(string Name, double Value, bool IsPercentage, string? FilterName);

/// <summary>A named skill the commander already knows. The line is the player-facing description.</summary>
public sealed record CommanderSkillSnapshot(string Name, string Line);

/// <summary>
/// One skill domain. Points rise by one when a finished order maps here.
/// Quality is 1 + points / 100. Cap is the commander's experience cap, or 100 when that cap is 0.
/// </summary>
public sealed record CommanderDomainSnapshot(string Name, int Points, int Cap, float Quality, string Line);

/// <summary>One doctrine axis of a person in words: "Caution", "Cautious", and what that means for the player.</summary>
public sealed record CommanderDoctrineSnapshot(string Axis, string Label, string Line);

/// <summary>A faction commander (scientist, officer, …) for the personnel roster and assignment UIs.</summary>
public sealed record CommanderSnapshot(
    int Id,
    string Name,
    CommanderKind Kind,
    bool IsAssigned,
    int Experience,
    int ExperienceCap,
    DateTime CommissionedOn)
{
    public IReadOnlyList<CommanderBonusSnapshot> Bonuses { get; init; } = Array.Empty<CommanderBonusSnapshot>();

    /// <summary>Named skills this commander knows. Empty when they know none.</summary>
    public IReadOnlyList<CommanderSkillSnapshot> Skills { get; init; } = Array.Empty<CommanderSkillSnapshot>();

    /// <summary>Command, Nav, and Survey. Present even when every value is 0.</summary>
    public IReadOnlyList<CommanderDomainSnapshot> Domains { get; init; } = Array.Empty<CommanderDomainSnapshot>();

    /// <summary>Caution, sensors and initiative: how this person runs a fleet.</summary>
    public IReadOnlyList<CommanderDoctrineSnapshot> Doctrine { get; init; } = Array.Empty<CommanderDoctrineSnapshot>();

    /// <summary>Numeric rank within the commander's career track.</summary>
    public int Rank { get; init; }

    /// <summary>Rank title resolved server-side from the game theme (e.g. "Captain"); null when the
    /// theme has no title for this rank/track.</summary>
    public string? RankName { get; init; }

    /// <summary>When the commander reached their current rank.</summary>
    public DateTime RankedOn { get; init; }

    /// <summary>Display name of the current posting (commanded ship, lab, admin post), pre-resolved
    /// server-side; null when unassigned.</summary>
    public string? AssignmentName { get; init; }

    /// <summary>The number the Client's portrait renderer turns into this person's face. Set once, kept for life, saved. Never 0 for a person.</summary>
    public int PortraitSeed { get; init; }

    /// <summary>One of <see cref="PortraitRoles"/>: picks the uniform. Follows the person's current post.</summary>
    public string PortraitRole { get; init; } = PortraitRoles.Civilian;
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human".</summary>
    public string PortraitSpecies { get; init; } = "human";
}

/// <summary>A dismissed named leader waiting in the free-agent pool, whom this faction may hire.</summary>
public sealed record FreeAgentSnapshot(
    int Id,
    string Name,
    CommanderKind Kind,
    int Rank,
    string? RankName,
    int PortraitSeed,
    string PortraitSpecies,
    /// <summary>The faction that dismissed them, or -1 when unknown.</summary>
    int FormerFactionId,
    string FormerFactionName,
    DateTime DismissedOn,
    /// <summary>When they retire from the pool if nobody hires them.</summary>
    DateTime AvailableUntil,
    CommanderSnapshot Person);

/// <summary>The faction's research state: tech categories (game-static), every unlocked tech with
/// its progress, and the faction's scientists.</summary>
public sealed class ResearchSnapshot
{
    public IReadOnlyList<TechCategorySnapshot> Categories { get; init; } = Array.Empty<TechCategorySnapshot>();
    public IReadOnlyList<TechSnapshot> Techs { get; init; } = Array.Empty<TechSnapshot>();
    public IReadOnlyList<CommanderSnapshot> Scientists { get; init; } = Array.Empty<CommanderSnapshot>();

    /// <summary>
    /// The whole tech tree as the faction sees it: every tech, locked ones too, with what each of its levels opens. The
    /// research window lays it out; <see cref="Techs"/> stays the list of techs the faction holds.
    /// </summary>
    public IReadOnlyList<TechTreeEntrySnapshot> Tree { get; init; } = Array.Empty<TechTreeEntrySnapshot>();
}

/// <summary>
/// One tech in the tree. <see cref="Locked"/>: no tech the faction holds has opened it yet. <see cref="Level"/> of
/// <see cref="MaxLevel"/>: researched levels (done when they are equal).
/// </summary>
public sealed record TechTreeEntrySnapshot(
    string Id,
    string Name,
    string Description,
    string CategoryId,
    string CategoryName,
    int Level,
    int MaxLevel,
    bool Locked)
{
    /// <summary>What each level opens: other techs, and parts, goods and facilities (named).</summary>
    public IReadOnlyList<TechTreeOpensSnapshot> Opens { get; init; } = Array.Empty<TechTreeOpensSnapshot>();
}

/// <summary>An id a tech opens on reaching <see cref="Level"/>, with its display name.</summary>
public sealed record TechTreeOpensSnapshot(int Level, string Id, string Name);

// --------------------------------------------------------------------------------------------
// Component design (faction-scoped). The interactive designer runs CLIENT-side (formula evaluation
// is too chatty for a per-input round-trip) against the mod data both sides already share plus the
// faction's synced design-time state; the server only validates: CreateComponentDesignCommand
// replays the submitted inputs onto a fresh engine designer and registers the result.
// --------------------------------------------------------------------------------------------

/// <summary>The faction's design surface: the component templates it can design from, and the
/// component, ship and missile designs it has.</summary>
public sealed class ComponentDesignsSnapshot
{
    public IReadOnlyList<ComponentTemplateSummary> Templates { get; init; } = Array.Empty<ComponentTemplateSummary>();
    public IReadOnlyList<ComponentDesignSummary> Designs { get; init; } = Array.Empty<ComponentDesignSummary>();
    public IReadOnlyList<ShipDesignSummary> ShipDesigns { get; init; } = Array.Empty<ShipDesignSummary>();
    public IReadOnlyList<MissileDesignSummary> MissileDesigns { get; init; } = Array.Empty<MissileDesignSummary>();
    /// <summary>
    /// The crate list a fleet Bootstrap order starts from, in priority order, from mod data. Only designs this
    /// faction has and that can be crated are listed.
    /// </summary>
    public IReadOnlyList<BootstrapCrateRequest> BootstrapDefaults { get; init; } = Array.Empty<BootstrapCrateRequest>();
    /// <summary>Active user-space faction profile display name, or null when no profile is attached.</summary>
    public string? ActiveProfileName { get; init; }
    /// <summary>Whether the attached faction profile's design library import and auto-save are enabled.</summary>
    public bool ProfileLibraryEnabled { get; init; }
    /// <summary>How many saved profile designs are waiting on prerequisite techs or components.</summary>
    public int PendingProfileDesignCount { get; init; }
}

/// <summary>
/// What an SM console sees of one faction (an SM snapshot only; a normal session is never sent another faction's overview).
/// The parts are the same DTOs the client already uses for its own faction: <see cref="Faction"/> (funds, running costs and the
/// most recent ledger rows, newest first), <see cref="Research"/> (every tech with level and progress, scientists), <see cref="ComponentDesigns"/>
/// (templates and every held component design, NPC catalog designs included), plus what the own-faction views leave to entity
/// views: the research <see cref="Labs"/> (queue, points, funding) and the <see cref="ShipDesigns"/> the faction holds.
/// </summary>
public sealed record FactionOverview(int FactionId, FactionSnapshot Faction)
{
    /// <summary>The faction runs on its own (an NPC with the AI's hiring and research); false for a human player's faction.</summary>
    public bool IsNpc { get; init; }

    /// <summary>The ledger has more rows than <see cref="FactionSnapshot.Transactions"/> carries (it keeps the newest).</summary>
    public int LedgerRows { get; init; }

    public ResearchSnapshot? Research { get; init; }

    /// <summary>The faction's research labs: queue (tech ids into <see cref="ResearchSnapshot.Techs"/>), points per day, funding, scientist.</summary>
    public IReadOnlyList<ResearcherView> Labs { get; init; } = Array.Empty<ResearcherView>();

    public ComponentDesignsSnapshot? ComponentDesigns { get; init; }

    /// <summary>The ship designs the faction holds, by name.</summary>
    public IReadOnlyList<ShipDesignSummary> ShipDesigns { get; init; } = Array.Empty<ShipDesignSummary>();
}

/// <summary>A held ship design: identity, state and what it is made of (<see cref="RefitTargetPartView"/> as the refit pane uses).</summary>
[method: System.Text.Json.Serialization.JsonConstructor]
public sealed record ShipDesignSummary(string Id, string Name, int Version, bool IsObsolete, bool IsValid, long MassPerUnit, int CreditCost, int CrewRequired)
{
    /// <summary>Identity only; the rest is filled in with initializers (the faction's own design list).</summary>
    public ShipDesignSummary(string id, string name) : this(id, name, 0, false, false, 0, 0, 0)
    {
    }

    /// <summary>A station design: the Design panel opens it under Stations rather than Ships.</summary>
    public bool IsStation { get; init; }
    public IReadOnlyList<RefitTargetPartView> Parts { get; init; } = Array.Empty<RefitTargetPartView>();
    public long IndustryPoints { get; init; }
    /// <summary>Components in the design, counting each copy.</summary>
    public int ComponentCount { get; init; }
}

/// <summary>Where a component can be mounted. Bit values match the engine's ComponentMountType.</summary>
[Flags]
public enum ComponentMountFlags
{
    None = 0,
    ShipComponent = 1 << 0,
    ShipCargo = 1 << 1,
    PlanetInstallation = 1 << 2,
    Pdc = 1 << 3,
    Fighter = 1 << 4,
    Missile = 1 << 5,
}

/// <summary>A component template the faction can design from.</summary>
public sealed record ComponentTemplateSummary(string Id, string Name, string ComponentType, string Description)
{
    public ComponentMountFlags MountFlags { get; init; }

    /// <summary>Prefab audit 1219: designs from this template are prefab facilities (colony mount, freightable crate, drop pods).</summary>
    public bool IsPrefab { get; init; }
}

/// <summary>An amount of one resource, by cargo id, with its display name.</summary>
public sealed record ResourceCostLine(string CargoId, string Name, long Amount);

/// <summary>An existing component design; <see cref="PropertyValues"/> carries the inputs it was
/// created with so the client can reload it into the designer.</summary>
public sealed record ComponentDesignSummary(string Id, string Name, string TemplateId, string TemplateName)
{
    /// <summary>Can be mounted on a planet and carried in a ship's hold. A fleet Bootstrap order can ship these.</summary>
    public bool IsCrate { get; init; }
    /// <summary>Prefab audit 1219: a prefab facility: a crate that also packs as drop pods.</summary>
    public bool IsPrefab { get; init; }
    /// <summary>Mounts on a planet but cannot ride in a hold. It is built on site, from hauled resources.</summary>
    public bool IsSiteOnly { get; init; }
    /// <summary>The design's own research is not finished, so a new one cannot be made or assembled yet.</summary>
    public bool NeedsResearch { get; init; }
    /// <summary>What one unit costs to build, per resource.</summary>
    public IReadOnlyList<ResourceCostLine> ResourceCosts { get; init; } = Array.Empty<ResourceCostLine>();
    /// <summary>The gravity and pressure window of an infrastructure design. Null for every other design.</summary>
    public InfrastructureWindow? Infrastructure { get; init; }
    public IReadOnlyList<DesignerInput> PropertyValues { get; init; } = Array.Empty<DesignerInput>();
    /// <summary>Crew one copy needs, people.</summary>
    public int CrewRequired { get; init; }
    /// <summary>Crew bunks one copy gives (crew quarters only), people.</summary>
    public int Berths { get; init; }

    /// <summary>Officer slots one copy gives (a bridge), people.</summary>
    public int OfficerSlots { get; init; }

    /// <summary>True for a bridge or operations room: a design with one carries crew, a design with none is automated.</summary>
    public bool IsBridge { get; init; }

    public long MassPerUnit { get; init; }
    public double VolumePerUnit { get; init; }
    public int CreditCost { get; init; }
    public long ResearchCost { get; init; }
    public long IndustryPoints { get; init; }
    public double EnergyCost { get; init; }
    public IReadOnlyDictionary<string, double> DisplayStats { get; init; } = new Dictionary<string, double>();

    /// <summary>The faction marked this design obsolete (SetComponentDesignObsoleteCommand).</summary>
    public bool IsObsolete { get; init; }
}


/// <summary>One of the faction's missile designs.</summary>
public sealed record MissileDesignSummary(string Id, string Name)
{
    public int Version { get; init; }
    public bool IsObsolete { get; init; }
    public long MassPerUnit { get; init; }
}

/// <summary>One player-set designer property value: numeric for sliders/ranges/enums, a string id
/// (tech/fuel/ordnance/category id or formula key) for selection lists. The serializable form of a
/// designer's player-settable state — sent with <c>CreateComponentDesignCommand</c> so the server
/// can replay and validate the design, and carried on <see cref="ComponentDesignSummary"/> so the
/// client can reload an existing design into its designer.</summary>
public sealed record DesignerInput(string PropertyName, double? NumericValue = null, string? StringValue = null);

// --------------------------------------------------------------------------------------------
// Fleet command hierarchy (faction-scoped). The galaxy is otherwise organised by system, but a
// faction's fleets form their own tree of sub-fleets and member ships, so they're modelled
// separately. Per-entity details (position for centring, etc.) come from the system EntitySnapshots.
// --------------------------------------------------------------------------------------------

public sealed record GoalSnapshot(
    string Name,
    string Status,
    string Message = "")
{
    /// <summary>Set once the player has cancelled. The buttons hide, and a transit may still be finishing.</summary>
    public bool PlayerCancelled { get; init; }

    /// <summary>
    /// Why the unit chose this job itself, and what it leaves alone for now. Empty when there is nothing to say. For the
    /// owner only, like the rest of the goal.
    /// </summary>
    public string Why { get; init; } = "";
}


/// <summary>One queued order on a fleet or ship, with its execution state (for lists/tooltips).</summary>
public sealed record OrderSnapshot(
    string Name,
    bool IsRunning,
    bool IsFinished,
    string Details = "",
    /// <summary>True for a not-yet-running thrust maneuver the player can still edit/delete.</summary>
    bool IsEditableManeuver = false)
{
    public string Status = "";
    /// <summary>The order's id, for order-addressed commands (e.g. pause).</summary>
    public string OrderId { get; init; } = "";

    public bool IsBlocking { get; init; }

    /// <summary>Which action lanes the order occupies (movement / external / self).</summary>
    public bool UsesMovementLane { get; init; }
    public bool UsesExternalLane { get; init; }
    public bool UsesSelfLane { get; init; }

    /// <summary>Pause the simulation when this order actions.</summary>
    public bool PauseOnAction { get; init; }

    /// <summary>The burn-centre time of an editable maneuver (null otherwise), so the maneuver
    /// panel can edit the order from the snapshot alone.</summary>
    public DateTime? ManeuverNodeTime { get; init; }

    /// <summary>The orbit-relative ΔV (X = radial, Y = prograde, Z = normal) of an editable
    /// maneuver; null otherwise.</summary>
    public Vec3? ManeuverDeltaVMps { get; init; }

    /// <summary>
    /// Real 0..1 progress for this order when the engine can measure it
    /// (cargo moved, transit elapsed, survey points, and similar). Null when
    /// progress is unknown; the UI then shows a plain row, not a fake bar.
    /// Null also while <see cref="IsWaiting"/> — do not draw a bar for a wait.
    /// </summary>
    public double? Progress { get; init; }

    /// <summary>
    /// True while the order is holding for an external condition, such as
    /// stock still in production. The row stays active; progress is null.
    /// </summary>
    public bool IsWaiting { get; init; }

    /// <summary>
    /// Engine status text for the row, e.g. "Waiting for stock: Iron in production".
    /// Empty when there is no extra status. Render this as the waiting caption.
    /// </summary>
    public string StatusText { get; init; } = "";

    /// <summary>
    /// Short name of the step the order is on, e.g. "Injection burn" or "Coasting".
    /// Shown small under the order name. Empty for orders without steps.
    /// </summary>
    public string PhaseText { get; init; } = "";

    /// <summary>
    /// 0..1 progress of the step in <see cref="PhaseText"/> alone, drawn as a slim bar
    /// under the step line. Null when the step has no measurable progress.
    /// </summary>
    public double? PhaseProgress { get; init; }
}

/// <summary>The entity's own order queue (owner-only; fleets/ships also carry orders in the
/// fleet-hierarchy snapshots, this view serves per-entity UI like the entity window).</summary>
public sealed record OrdersView(GoalSnapshot goal, IReadOnlyList<OrderSnapshot> Orders) : IComponentView;

/// <summary>How a ship's-log line sits on the page. To, From, and Action are indented.</summary>
public enum ShipLogKind
{
    Own,
    To,
    From,
    Action,
}

/// <summary>
/// What a log entry is about, for the log filters (<c>LogFilter</c> in the client). A ship's-log line carries one
/// (<see cref="ShipLogLine.Category"/>); a game-log event's is worked out from its type and message. Other is the default,
/// so a line from an older save, or any line that is not about combat, is Other.
/// Incoming and Outgoing are from the viewing faction's side: what enemy weapons did to our ships and colonies, and what
/// our weapons (guns and missiles) did to others. Saves store the number, so the values are fixed: a line saved as the
/// old Hits (4) reads as Incoming, the old Missiles (5) as Outgoing.
/// </summary>
public enum LogCategory
{
    Other = 0,
    Detections = 1,
    PointDefence = 2,
    WeaponsFire = 3,
    Incoming = 4,
    Outgoing = 5,
}

/// <summary>One saved line. The text already names the other party.</summary>
public sealed record ShipLogLine(DateTime At, ShipLogKind Kind, string Text)
{
    /// <summary>
    /// A hit on this ship: the sequence of its hit replay in the host's in-memory store, else -1. The record may be gone
    /// (pushed out, or the game was loaded since), so a viewer also checks its target and time against the line.
    /// </summary>
    public long ReplaySequence { get; init; } = -1;

    /// <summary>Lines with the same group that follow one another may be folded into one row (shoot-downs); null for none.</summary>
    public string? Group { get; init; }

    /// <summary>What the line is about, for the log filter.</summary>
    public LogCategory Category { get; init; }
}

/// <summary>The owner's book for one ship, fleet, or colony. Another faction does not get this view.</summary>
public sealed record ShipLogView(IReadOnlyList<ShipLogLine> Lines) : IComponentView;


/// <summary>A ship as a fleet member: identity, the system it currently resides in, and the
/// display details the fleet UI shows (design, commander, queued orders).</summary>
public sealed record ShipSnapshot(
    int Id,
    string Name,
    string SystemId,
    string DesignName = "",
    string? CommanderName = null)
{
    /// <summary>The captain's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int CommanderPortraitSeed { get; init; }

    /// <summary>The captain's <see cref="PortraitRoles"/> value (<c>captain</c> while seated). Empty when there is no one in the post.</summary>
    public string CommanderPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string CommanderPortraitSpecies { get; init; } = "";

    public GoalSnapshot? Goal { get; init; }
    /// <summary>The captain picks work when the ship is idle (<see cref="SetCaptainsInitiativeCommand"/>).</summary>
    public bool CaptainsInitiative { get; init; }
    public IReadOnlyList<OrderSnapshot> Orders { get; init; } = Array.Empty<OrderSnapshot>();

    /// <summary>This hull's own geo-survey kit. A fleet flag is "any child can".</summary>
    public bool CanGeoSurvey { get; init; }

    /// <summary>This hull's own grav-survey kit. A fleet flag is "any child can".</summary>
    public bool CanGravSurvey { get; init; }

    /// <summary>
    /// This hull has a jump drive. A fleet flag is "any child can". It does not look at hull mass or the store:
    /// see <see cref="JumpRefusal"/> for whether the ship can actually jump.
    /// </summary>
    public bool CanJump { get; init; }

    /// <summary>This hull's jump drive, or null when it has none.</summary>
    public JumpDriveView? JumpDrive { get; init; }

    /// <summary>
    /// Why this ship cannot jump now, or <see cref="JumpRefusalReason.None"/>. NoDrive, HullTooHeavy,
    /// BatteriesTooSmall and Towing make a jump order fail; StillCharging only makes it wait.
    /// </summary>
    public JumpRefusalReason JumpRefusal { get; init; }

    /// <summary>One line on <see cref="JumpRefusal"/>, e.g. "the hull is too heavy for its jump drive". Empty for None.</summary>
    public string JumpRefusalText { get; init; } = "";

    /// <summary>This hull's own asteroid miner. A fleet flag is "any child can".</summary>
    public bool CanMineAsteroids { get; init; }

    /// <summary>The seated captain, or null when the chair is empty and the player plots actions.</summary>
    public int? CommanderId { get; init; }

    /// <summary>False for a ship whose rooms are all operations rooms: no captain can be seated.</summary>
    public bool HasCaptainSeat { get; init; } = true;

    /// <summary>This hull has a Construction Bay that can mount crates.</summary>
    public bool HasConstructionBay { get; init; }

    /// <summary>Owned colonies currently inside this ship's cargo-transfer range.</summary>
    public IReadOnlyList<int> ColoniesInCargoRange { get; init; } = Array.Empty<int>();

    /// <summary>Effective span, the narrower of the bridge and the seated rank. One of <see cref="CommandSpanLabels"/>.</summary>
    public string CommandSpan { get; init; } = "";

    /// <summary>One line under the captain. Names the effective span, the bridge, the officer, and which of them limits reach.</summary>
    public string SpanLine { get; init; } = "";

    /// <summary>What to change to reach a well: fit a bridge, seat or promote an officer. Empty when the ship already does.</summary>
    public string ReachFixWell { get; init; } = "";

    /// <summary>What to change to reach a system. Empty when the ship already does.</summary>
    public string ReachFixSystem { get; init; } = "";

    /// <summary>The engine gate's command state for this ship.</summary>
    public CommandView Command { get; init; } = new();

    /// <summary>Systems a haul or trade from this ship may use.</summary>
    public IReadOnlyList<string> LogisticsSystemIds { get; init; } = Array.Empty<string>();

    /// <summary>Crew the design needs, people.</summary>
    public int CrewRequired { get; init; }

    /// <summary>Crew bunks the design has (crew quarters only), people.</summary>
    public int CrewBerths { get; init; }

    /// <summary>Officer slots on the ship's bridges.</summary>
    public int OfficerSlots { get; init; }

    /// <summary>Crew aboard, not counting the captain (see <see cref="CrewTracked"/>).</summary>
    public int CrewAboard { get; init; }

    /// <summary>Officers aboard: 1 when the captain is aboard.</summary>
    public int OfficersAboard { get; init; }

    /// <summary>True when the ship has no bridge: automated, no crew or captain, no orders of its own.</summary>
    public bool Automated { get; init; }

    /// <summary>True when the ship has a bridge but no captain aboard.</summary>
    public bool NoCaptain { get; init; }

    /// <summary>True when the engine tracks crew aboard. While false, ignore CrewAboard and UnderCrewed.</summary>
    public bool CrewTracked { get; init; }

    /// <summary>For the fleet tree badge: crew aboard below part crew. Never true for an automated ship.</summary>
    public bool UnderCrewed { get; init; }
}

/// <summary>
/// Well-known ids for the standing-order condition and action types. The set is defined by engine
/// code (not mod data), so the ids are part of the contract both sides compile against: the client
/// builds its pick-lists from them, the server maps them back to engine conditions/actions.
/// </summary>
public static class StandingOrderTypes
{
    // conditions
    public const string FuelCondition = "condition:fuel";

    // actions
    public const string MoveToNearestColony = "action:move-to-nearest-colony";
    public const string MoveToNearestGeoSurvey = "action:move-to-nearest-geo-survey";
    public const string MoveToNearestAnomaly = "action:move-to-nearest-anomaly";
    public const string Refuel = "action:refuel";
    public const string Resupply = "action:resupply";
}

public enum StandingOrderComparison
{
    LessThan,
    LessThanOrEqual,
    EqualTo,
    GreaterThan,
    GreaterThanOrEqual,
}

/// <summary>How a condition combines with the next condition in the list.</summary>
public enum StandingOrderLogic
{
    And,
    Or,
}

/// <summary>One threshold condition of a standing order (e.g. "fleet average fuel &lt; 30%").</summary>
public sealed record StandingOrderCondition(
    string ConditionType,
    StandingOrderComparison Comparison,
    float Threshold,
    /// <summary>Combines this condition with the next one; null on the last condition.</summary>
    StandingOrderLogic? Logic = null);

/// <summary>
/// One standing (conditional) order: when the conditions hold and the fleet is otherwise idle, the
/// actions are queued in order. Serializable, so it doubles as the read model on
/// <see cref="FleetSnapshot.StandingOrders"/> and the write payload of <c>SetStandingOrdersCommand</c>.
/// </summary>
public sealed record StandingOrder(
    string Name,
    IReadOnlyList<StandingOrderCondition> Conditions,
    IReadOnlyList<string> Actions);

/// <summary>A fleet node in the command hierarchy.</summary>
public sealed class FleetSnapshot
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int? FlagshipId { get; init; }
    public string? FlagshipName { get; init; }
    public string? CommanderName { get; init; }

    /// <summary>The flagship's captain's portrait seed (see <see cref="CommanderSnapshot.PortraitSeed"/>). 0 when there is no one in the post.</summary>
    public int CommanderPortraitSeed { get; init; }

    /// <summary>The flagship's captain's <see cref="PortraitRoles"/> value (<c>captain</c> while seated). Empty when there is no one in the post.</summary>
    public string CommanderPortraitRole { get; init; } = "";
    /// <summary>The Client portrait pack (species folder) that draws this person: their species, else their faction's primary species, else "human". Empty for an empty post.</summary>
    public string CommanderPortraitSpecies { get; init; } = "";

    /// <summary>
    /// The flagship's captain. Null when the fleet has no flagship or that chair is empty.
    /// Seating the fleet commander writes this person onto the flagship.
    /// </summary>
    public int? CommanderId { get; init; }

    /// <summary>The system the fleet currently resides in (null when unknown/in transit).</summary>
    public string? SystemId { get; init; }
    public string? SystemName { get; init; }

    /// <summary>The nearest faction-visible body the flagship is orbiting (hidden ancestors such as
    /// undiscovered anomalies are skipped server-side).</summary>
    public int? OrbitingEntityId { get; init; }
    public string? OrbitingName { get; init; }

    public bool InheritOrders { get; init; }
    public bool CanGeoSurvey { get; init; }
    public bool CanGravSurvey { get; init; }

    /// <summary>Some ship in the fleet or its sub-fleets has a jump drive. See <see cref="AnyShipCanJump"/> for one that can jump.</summary>
    public bool CanJump { get; init; }

    /// <summary>
    /// Some ship in the fleet or its sub-fleets can jump: it has a drive, its hull fits and its store can hold the jump
    /// energy (its <see cref="ShipSnapshot.JumpRefusal"/> is None or StillCharging).
    /// </summary>
    public bool AnyShipCanJump { get; init; }
    public bool CanMineAsteroids { get; init; }

    /// <summary>Effective span of the flagship. One of <see cref="CommandSpanLabels"/>.</summary>
    public string CommandSpan { get; init; } = "";

    /// <summary>One line under the fleet commander. Names the effective span, the bridge, and the officer.</summary>
    public string SpanLine { get; init; } = "";

    /// <summary>How far trade, freight, and a haul contract reach. One step wider than <see cref="CommandSpan"/>.</summary>
    public string LogisticsSpan { get; init; } = "";

    /// <summary>The engine gate's command state for this fleet.</summary>
    public CommandView Command { get; init; } = new();

    /// <summary>Systems a trade or haul order may use. The fleet's system, plus one jump when <see cref="LogisticsSpan"/> says so.</summary>
    public IReadOnlyList<string> LogisticsSystemIds { get; init; } = Array.Empty<string>();
    public GoalSnapshot? Goal { get; init; }
    public IReadOnlyList<OrderSnapshot> Orders { get; init; } = Array.Empty<OrderSnapshot>();
    public IReadOnlyList<StandingOrder> StandingOrders { get; init; } = Array.Empty<StandingOrder>();
    public IReadOnlyList<FleetSnapshot> SubFleets { get; init; } = Array.Empty<FleetSnapshot>();
    public IReadOnlyList<ShipSnapshot> Ships { get; init; } = Array.Empty<ShipSnapshot>();
}
