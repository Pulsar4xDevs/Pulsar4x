namespace Pulsar4X.Api;

/// <summary>
/// The server-authoritative surface the engine exposes, scoped to a <see cref="PlayerSession"/>
/// (a faction). It is deliberately <b>push-only</b>: clients connect, subscribe, and issue writes —
/// all state arrives through the event stream (initial snapshot on <see cref="Subscribe"/>, then
/// self-contained deltas). <see cref="PreviewMove"/>, <see cref="AppraiseGood"/>, and <see cref="GetPriceIntel"/> are the reads:
/// a move plan, a recipe cost, or a price-intel snapshot is too heavy
/// to put on every snapshot, and the window asks for the one target the player clicked.
///
/// Implemented in the engine by <c>EngineGameServer</c>.
/// </summary>
public interface IGameServer
{
    // --- connection ---
    ConnectResult Connect(ConnectRequest request);
    void Disconnect(PlayerSession session);

    // --- writes ---
    void SetTimeControl(PlayerSession session, TimeControlRequest request);
    CommandResult SubmitCommand(PlayerSession session, GameCommand command);

    /// <summary>Plan a move from this ship to this body. Does not start anything.
    /// A null <paramref name="options"/> is today's defaults.</summary>
    TripPreview PreviewMove(PlayerSession session, int shipId, int bodyId, MoveOrderOptions? options = null);

    /// <summary>Estimate what a good or component design costs to make, from its recipe or factory job at current market prices on this colony's body.
    /// For a component, <paramref name="cargoId"/> is the design's UniqueID. Does not change any state. Quantity defaults to 1.</summary>
    GoodAppraisal AppraiseGood(PlayerSession session, int colonyId, string cargoId, long quantity = 1);

    /// <summary>
    /// Same-body trade-partner price snapshot for this colony: higher Bids and cheaper Asks for goods it trades.
    /// Locked (Unlocked false) when no market head is seated or the head does not know Price intel.
    /// Does not change any state.
    /// </summary>
    PriceIntelView GetPriceIntel(PlayerSession session, int colonyId);

    /// <summary>
    /// The market head's Profit hints for this colony: goods it can make now, ranked by expected profit at current
    /// same-body prices. Locked (Unlocked false) when no market head is seated or the head does not know Profit hints.
    /// Does not change any state.
    /// </summary>
    ProfitHintsView GetProfitHints(PlayerSession session, int colonyId);

    /// <summary>
    /// The good inspector's page for a mineral, material, recipe or design: the ways to get it and what takes it, one hop each
    /// way. <paramref name="placeId"/> is an own colony or ship whose stock, lines and rates to give, or null for reference
    /// only. Null when the faction knows no such good. Does not change any state.
    /// </summary>
    GoodInfoView? GetGoodInfo(PlayerSession session, string goodId, int? placeId);

    /// <summary>Time until the next transfer window, with a rough Δv, from one body to every other body in this
    /// star system. A null <paramref name="originBodyId"/> uses the faction's start colony body (its first colony
    /// in this system). Cached in the engine, so it is cheap to ask again. Does not change any state.</summary>
    TransferWindowTable PreviewTransferWindows(PlayerSession session, string systemId, int? originBodyId = null);

    /// <summary>ADA-284: the system's delta-v map from the faction's home body in it (its first colony there), the bodies it knows only.
    /// Does not change any state.</summary>
    DeltaVMapView PreviewDeltaVMap(PlayerSession session, string systemId);

    /// <summary>This faction's armies, the ground battles it has a side in, and what it can raise and send where. Does not change any state.</summary>
    GroundForcesView GetGroundForces(PlayerSession session);

    /// <summary>What a <see cref="MarchArmyCommand"/> to this colony would come to if it were given now: the way, the time, fuel, food and water. Does not change any state. It looks for
    /// the way over the planet and goes it day by day: call it off the frame.</summary>
    GroundMarchForecast PreviewMarch(PlayerSession session, int armyId, int colonyId);

    /// <summary>What a soldier or vehicle put together like this would be: what is wrong with it, its armour, guns and price, and, with
    /// <see cref="GroundDesignSpec.TestAgainst"/>, how it does against another design. That takes up to some seconds the first time: call it off
    /// the frame then. Does not change any state; <see cref="SaveGroundDesignCommand"/> saves it.</summary>
    GroundDesignStats PreviewGroundDesign(PlayerSession session, GroundDesignSpec design);

    /// <summary>What a ground weapon made from a template like this would be, and what is wrong with it. Does not change any state; <see cref="SaveGroundKitCommand"/> saves it.</summary>
    GroundKitStats PreviewGroundKit(PlayerSession session, GroundKitSpec kit);

    /// <summary>A clash of a ground battle that has been fought, by its place in <see cref="GroundBattleView.Clashes"/>, to play back beat by beat.
    /// The same however often it is asked for, and after a save and load. Does not change any state.</summary>
    GroundClashView GetGroundClash(PlayerSession session, int battleId, int clash);

    /// <summary>The assault on a colony (<see cref="GroundForcesView.Sieges"/>), as far as it is fought, to follow or play back beat by beat, and
    /// its building as it is now. Does not change any state.</summary>
    GroundInteriorView GetGroundInterior(PlayerSession session, int colonyId);

    /// <summary>Fires a hit of a fought clash (<see cref="GroundLogHit.Event"/>) again: the same shot at the same target with the same seed. Its
    /// 3D replay goes to the hit replay viewer, under <see cref="GroundHitView.ReplaySequence"/>. Changes nothing in the game.</summary>
    GroundHitView ReplayGroundHit(PlayerSession session, int battleId, int clash, int hitEvent);

    /// <summary>The 3D model of a ship's design for the system map, built once per design layout and shared. Null when the
    /// ship is unknown or its design has no layout. Slow the first time for a design (a few ms): call it off the frame.</summary>
    ShipMapModel? GetShipModel(PlayerSession session, int shipId);

    /// <summary>The 3D model of the session's faction's ship design <paramref name="designId"/>, for a hull still being built
    /// (item 62). Null when the design is unknown. Slow the first time for a design: call it off the frame.</summary>
    ShipMapModel? GetDesignModel(PlayerSession session, string designId) => null;

    /// <summary>Tell the server which system this session is watching, so the engine can
    /// prioritise its processing (foreground-observer scheduling). Null clears the focus.</summary>
    void SetSystemFocus(PlayerSession session, string? systemId);

    // --- events (push) ---
    /// <summary>
    /// Subscribe to this faction's event stream. The current state is pushed immediately (time,
    /// faction, known systems, fleets); thereafter self-contained deltas keep it current. Dispose the
    /// returned token to unsubscribe.
    /// </summary>
    IDisposable Subscribe(PlayerSession session, Action<GameEventEnvelope> handler);
}
