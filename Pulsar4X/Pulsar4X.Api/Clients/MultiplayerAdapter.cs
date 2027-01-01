namespace Pulsar4X.Api.Clients;

/// <summary>
/// The network <see cref="IGameClient"/>. It is the same replicated-galaxy client as
/// <see cref="InProcessAdapter"/> (same event application, same per-frame <see cref="Update"/>), running
/// over a <see cref="RemoteGameServer"/> instead of an in-process server, so the UI cannot tell them apart.
/// </summary>
public sealed class MultiplayerAdapter : IGameClient
{
    private readonly InProcessAdapter _inner;

    public RemoteGameServer Remote { get; }

    public MultiplayerAdapter(string host, int port)
    {
        Remote = new RemoteGameServer(host, port);
        _inner = new InProcessAdapter(Remote);
        _inner.EventReceived += e => EventReceived?.Invoke(e);
    }

    public PlayerSession Session => _inner.Session;
    public bool IsConnected => _inner.IsConnected;
    public IClientGalaxy Galaxy => _inner.Galaxy;
    public event Action<GameEventEnvelope>? EventReceived;

    public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default)
        => Task.Run(() => _inner.ConnectAsync(request, cancellationToken), cancellationToken);
    public Task DisconnectAsync(CancellationToken cancellationToken = default) => _inner.DisconnectAsync(cancellationToken);
    public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default)
        => Task.Run(() => _inner.SubmitCommandAsync(command, cancellationToken), cancellationToken);
    public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null) => _inner.PreviewMove(shipId, bodyId, options);
    public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1) => _inner.AppraiseGood(colonyId, cargoId, quantity);
    public PriceIntelView GetPriceIntel(int colonyId) => _inner.GetPriceIntel(colonyId);
    public ProfitHintsView GetProfitHints(int colonyId) => _inner.GetProfitHints(colonyId);
    public GoodInfoView? GetGoodInfo(string goodId, int? placeId) => _inner.GetGoodInfo(goodId, placeId);
    public GroundForcesView GetGroundForces() => _inner.GetGroundForces();
    public GroundMarchForecast PreviewMarch(int armyId, int colonyId) => _inner.PreviewMarch(armyId, colonyId);
    public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design) => _inner.PreviewGroundDesign(design);
    public GroundKitStats PreviewGroundKit(GroundKitSpec kit) => _inner.PreviewGroundKit(kit);
    public GroundClashView GetGroundClash(int battleId, int clash) => _inner.GetGroundClash(battleId, clash);
    public GroundInteriorView GetGroundInterior(int colonyId) => _inner.GetGroundInterior(colonyId);
    public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent) => _inner.ReplayGroundHit(battleId, clash, hitEvent);
    public ShipMapModel? GetShipModel(int shipId) => _inner.GetShipModel(shipId);
    public ShipMapModel? GetDesignModel(string designId) => _inner.GetDesignModel(designId);
    public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null) => _inner.PreviewTransferWindows(systemId, originBodyId);
    public DeltaVMapView PreviewDeltaVMap(string systemId) => _inner.PreviewDeltaVMap(systemId);
    public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default) => _inner.SetTimeControlAsync(request, cancellationToken);
    public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default) => _inner.SetSystemFocusAsync(systemId, cancellationToken);
    public void Update() => _inner.Update();
}
