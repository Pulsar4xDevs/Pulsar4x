namespace Pulsar4X.Api;

/// <summary>
/// The surface the client UI programs against, with no knowledge of whether the engine is
/// in-process or across a network. Implemented by <c>InProcessAdapter</c> (zero-copy, single
/// player) and <c>MultiplayerAdapter</c> (network).
///
/// Writes are asynchronous so they stay off the render path; the UI reads game state
/// synchronously from <see cref="Galaxy"/>, which the adapter keeps current from snapshots and the
/// server event stream.
/// </summary>
public interface IGameClient
{
    PlayerSession Session { get; }
    bool IsConnected { get; }

    /// <summary>The synchronously-readable replicated galaxy model the UI renders from.</summary>
    IClientGalaxy Galaxy { get; }

    // The async writes carry a CancellationToken so a network adapter can abort an in-flight call
    // (e.g. a player cancelling a hung ConnectAsync). The in-process adapter completes synchronously,
    // so the token only short-circuits an already-cancelled call.
    Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Submit a command. Over a network the token cancels the <i>wait</i> for the server's
    /// result — not the command's effect, which the server may still apply once it arrives.</summary>
    Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default);

    /// <summary>Plan a move for the clicked target. A null <paramref name="options"/> is today's defaults.</summary>
    TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null);

    /// <summary>Estimate what a good or component design costs to make, from its recipe or factory job at current market prices on this colony's body.
    /// For a component, <paramref name="cargoId"/> is the design's UniqueID.</summary>
    GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1);

    /// <summary>Same-body trade-partner price snapshot for this colony. See <see cref="PriceIntelView"/> for locked vs empty.</summary>
    PriceIntelView GetPriceIntel(int colonyId);

    /// <summary>The market head's Profit hints for this colony. See <see cref="ProfitHintsView"/> for locked vs empty.</summary>
    ProfitHintsView GetProfitHints(int colonyId);

    /// <summary>The good inspector's page: the ways to get a good and what takes it. A null <paramref name="placeId"/> is
    /// reference only. Null when the faction knows no such good.</summary>
    GoodInfoView? GetGoodInfo(string goodId, int? placeId);

    /// <summary>Transfer windows from one body to every other body in this system, for the System window column.
    /// A null <paramref name="originBodyId"/> uses the start colony body; the table's OriginId says which body was used.</summary>
    TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null);

    /// <summary>ADA-284: the system's delta-v map (see <see cref="IGameServer.PreviewDeltaVMap"/>).</summary>
    DeltaVMapView PreviewDeltaVMap(string systemId);

    /// <summary>This faction's armies and ground battles (see <see cref="IGameServer.GetGroundForces"/>).</summary>
    GroundForcesView GetGroundForces();

    /// <summary>What an army's march to a colony would come to (see <see cref="IGameServer.PreviewMarch"/>). Call it off the frame.</summary>
    GroundMarchForecast PreviewMarch(int armyId, int colonyId);

    /// <summary>What a ground unit put together like this would be (see <see cref="IGameServer.PreviewGroundDesign"/>).</summary>
    GroundDesignStats PreviewGroundDesign(GroundDesignSpec design);

    /// <summary>What a ground weapon made from a template like this would be (see <see cref="IGameServer.PreviewGroundKit"/>).</summary>
    GroundKitStats PreviewGroundKit(GroundKitSpec kit);

    /// <summary>A fought clash to play back (see <see cref="IGameServer.GetGroundClash"/>).</summary>
    GroundClashView GetGroundClash(int battleId, int clash);

    /// <summary>The assault on a colony, and its building now (see <see cref="IGameServer.GetGroundInterior"/>).</summary>
    GroundInteriorView GetGroundInterior(int colonyId);

    /// <summary>A hit of a clash's log fired again (see <see cref="IGameServer.ReplayGroundHit"/>).</summary>
    GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent);

    /// <summary>The 3D model of a ship's design for the system map (see <see cref="IGameServer.GetShipModel"/>). Null when the
    /// ship is unknown or has no layout. Slow the first time for a design: call it off the frame.</summary>
    ShipMapModel? GetShipModel(int shipId);

    /// <summary>The 3D model of one of this faction's ship designs (see <see cref="IGameServer.GetDesignModel"/>), for a hull still
    /// being built (item 62). Null when the design is unknown. Slow the first time: call it off the frame.</summary>
    ShipMapModel? GetDesignModel(string designId) => null;

    Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default);

    /// <summary>Tell the server which system the player is watching (engine processing priority).</summary>
    Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies all server updates received since the previous call to <see cref="Galaxy"/> as a single
    /// batch, then raises <see cref="EventReceived"/> for each. Call exactly once per frame on the UI
    /// thread, before any window reads <see cref="Galaxy"/>, so updates land atomically at a frame
    /// boundary — the galaxy stays consistent (and untouched by other threads) for the whole frame.
    /// </summary>
    void Update();

    /// <summary>Raised (during <see cref="Update"/>) after an incoming server event is applied to <see cref="Galaxy"/>.</summary>
    event Action<GameEventEnvelope>? EventReceived;
}
