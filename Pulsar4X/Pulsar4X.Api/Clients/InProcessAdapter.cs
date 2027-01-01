using System.Collections.Concurrent;

namespace Pulsar4X.Api.Clients;

/// <summary>
/// Zero-copy in-process <see cref="IGameClient"/> for single-player / local games: forwards directly
/// to an <see cref="IGameServer"/> in the same process (no serialization), and keeps the replicated
/// <see cref="IClientGalaxy"/> current from bulk snapshots and the server event stream.
/// </summary>
public sealed class InProcessAdapter : IGameClient
{
    private readonly IGameServer _server;

    /// <summary>The wrapped server, for the composition root (which built it) to reach
    /// engine-side bridges like the designer-data handoff. Not part of the UI contract.</summary>
    public IGameServer Server => _server;
    private readonly ClientGalaxy _galaxy = new();

    // Server events arrive on engine/threadpool threads; we only enqueue here (thread-safe) and apply
    // them to the galaxy on the UI thread in Update(), so the galaxy is never mutated mid-frame.
    private readonly ConcurrentQueue<GameEventEnvelope> _inbound = new();
    private IDisposable? _subscription;

    internal InProcessAdapter(IGameServer server) => _server = server;

    public PlayerSession Session { get; private set; } = PlayerSession.None;
    public bool IsConnected { get; private set; }
    public IClientGalaxy Galaxy => _galaxy;
    public event Action<GameEventEnvelope>? EventReceived;

    public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Rebinding to another faction: drop the old session and its replicated state; the new
        // subscription re-primes the galaxy from the server's initial-state push.
        if (IsConnected)
        {
            _subscription?.Dispose();
            _subscription = null;
            _server.Disconnect(Session);
            Session = PlayerSession.None;
            IsConnected = false;
            _galaxy.Reset();
            while (_inbound.TryDequeue(out _)) { }
        }

        var result = _server.Connect(request);
        if (result.Success)
        {
            Session = result.Session;
            IsConnected = true;
            // Subscribing primes the inbound queue with the initial state (known systems + time)
            // pushed by the server — no client-side fetch. It's applied on the next Update().
            _subscription = _server.Subscribe(Session, OnServerEvent);
        }
        return Task.FromResult(result);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        _subscription?.Dispose();
        _subscription = null;
        if (IsConnected) _server.Disconnect(Session);
        IsConnected = false;
        // In-process the adapter owns this server instance; release its engine hooks.
        (_server as IDisposable)?.Dispose();
        return Task.CompletedTask;
    }

    public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_server.SubmitCommand(Session, command));
    }

    public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null)
    {
        if (!IsConnected)
            return TripPreview.None("not connected");
        return _server.PreviewMove(Session, shipId, bodyId, options);
    }

    public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1)
    {
        if (!IsConnected)
            return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "not connected");
        return _server.AppraiseGood(Session, colonyId, cargoId, quantity);
    }

    public PriceIntelView GetPriceIntel(int colonyId)
    {
        if (!IsConnected)
            return PriceIntelView.Locked(colonyId, "not connected");
        return _server.GetPriceIntel(Session, colonyId);
    }

    public ProfitHintsView GetProfitHints(int colonyId)
    {
        if (!IsConnected)
            return ProfitHintsView.Locked(colonyId, "not connected");
        return _server.GetProfitHints(Session, colonyId);
    }

    public GoodInfoView? GetGoodInfo(string goodId, int? placeId)
        => IsConnected ? _server.GetGoodInfo(Session, goodId, placeId) : null;

    public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null)
    {
        if (!IsConnected)
            return TransferWindowTable.None(systemId ?? "", originBodyId ?? -1, "not connected");
        return _server.PreviewTransferWindows(Session, systemId, originBodyId);
    }

    public DeltaVMapView PreviewDeltaVMap(string systemId)
    {
        if (!IsConnected)
            return DeltaVMapView.None(systemId ?? "", "not connected");
        return _server.PreviewDeltaVMap(Session, systemId);
    }

    public GroundForcesView GetGroundForces()
        => IsConnected ? _server.GetGroundForces(Session) : GroundForcesView.None("not connected");

    public GroundMarchForecast PreviewMarch(int armyId, int colonyId)
        => IsConnected ? _server.PreviewMarch(Session, armyId, colonyId) : new GroundMarchForecast { Refusal = "Not connected." };

    public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design)
        => IsConnected ? _server.PreviewGroundDesign(Session, design) : GroundDesignStats.None("not connected");

    public GroundKitStats PreviewGroundKit(GroundKitSpec kit)
        => IsConnected ? _server.PreviewGroundKit(Session, kit) : GroundKitStats.None("not connected");

    public GroundClashView GetGroundClash(int battleId, int clash)
        => IsConnected ? _server.GetGroundClash(Session, battleId, clash) : GroundClashView.None(battleId, clash, "not connected");

    public GroundInteriorView GetGroundInterior(int colonyId)
        => IsConnected ? _server.GetGroundInterior(Session, colonyId) : GroundInteriorView.None(colonyId, "not connected");

    public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent)
        => IsConnected ? _server.ReplayGroundHit(Session, battleId, clash, hitEvent) : GroundHitView.None(battleId, clash, hitEvent, "not connected");

    public ShipMapModel? GetShipModel(int shipId)
        => IsConnected ? _server.GetShipModel(Session, shipId) : null;

    public ShipMapModel? GetDesignModel(string designId)
        => IsConnected ? _server.GetDesignModel(Session, designId) : null;

    public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _server.SetSystemFocus(Session, systemId);
        return Task.CompletedTask;
    }

    public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The server applies the change and broadcasts a TimeChanged delta back to us; the galaxy's
        // Time updates when we drain that in Update() — no local read-back (which would be a round-trip
        // over a network).
        _server.SetTimeControl(Session, request);
        return Task.CompletedTask;
    }

    // Called on an engine/threadpool thread — just queue; do not touch the galaxy here.
    private void OnServerEvent(GameEventEnvelope evt) => _inbound.Enqueue(evt);

    public void Update()
    {
        // Drain everything received since last frame and apply it as one batch on the UI thread.
        // The clock arrives the same way (pushed TimeChanged deltas) — no polling.
        // TODO: if this ever becomes a bottleneck, we could limit the number of events processed
        // per frame and defer the rest to the next Update() to keep the UI responsive.
        while (_inbound.TryDequeue(out var evt))
        {
            ApplyToGalaxy(evt);
            EventReceived?.Invoke(evt);
        }
    }

    // Applies a self-contained delta to the galaxy. Deltas carry their payload, so this never calls
    // back to the server (which would be a round-trip over a network).
    private void ApplyToGalaxy(GameEventEnvelope evt) => Apply(_galaxy, evt);

    /// <summary>The one event-to-galaxy mapping, shared with the SM snapshot (<see cref="Net.AdminSmSnapshot.ToGalaxy"/>).</summary>
    internal static void Apply(ClientGalaxy galaxy, GameEventEnvelope evt)
    {
        switch (evt.Type)
        {
            case GameEventType.TimeChanged:
                if (evt.Time is null) return;

                // The server pushes TimeChanged deltas with a SystemId if the change was to a system's clock
                if (evt.SystemId is not null)
                {
                    var systemToUpdate = galaxy.GetMutableSystem(evt.SystemId);
                    if (systemToUpdate is not null) systemToUpdate.DateTime = evt.Time.GameDateTime;
                }
                // Otherwise it's a global clock change
                else
                {
                    galaxy.Time = evt.Time;
                }
                return;

            case GameEventType.FleetsChanged:
                galaxy.SetFleets(evt.Fleets ?? System.Array.Empty<FleetSnapshot>(),
                                  evt.UnattachedShips ?? System.Array.Empty<ShipSnapshot>());
                return;

            case GameEventType.FactionChanged:
                if (evt.Faction != null) galaxy.Faction = evt.Faction;
                return;

            case GameEventType.ResearchChanged:
                if (evt.Research != null) galaxy.Research = evt.Research;
                return;

            case GameEventType.ComponentDesignsChanged:
                if (evt.ComponentDesigns != null) galaxy.ComponentDesigns = evt.ComponentDesigns;
                return;

            case GameEventType.CommandersChanged:
                if (evt.Commanders != null) galaxy.SetCommanders(evt.Commanders);
                if (evt.FreeAgents != null) galaxy.SetFreeAgents(evt.FreeAgents);
                return;

            case GameEventType.StancesChanged:
                if (evt.Stances != null) galaxy.SetStances(evt.Stances);
                return;

            case GameEventType.PauseStatusChanged:
                galaxy.PauseStatus = evt.PauseStatus;
                return;

            case GameEventType.TimePolicyChanged:
                if (evt.Policy != null) galaxy.TimePolicy = evt.Policy;
                return;

            case GameEventType.SmConsentPolicyChanged:
                if (evt.SmPolicy != null) galaxy.SmConsentPolicy = evt.SmPolicy;
                return;

            case GameEventType.SmConsentVote:
                galaxy.SmVote = evt.SmVote;
                return;

            case GameEventType.SmLog:
                if (evt.SmLog != null) galaxy.AddSmLog(evt.SmLog);
                return;

            case GameEventType.SmFactionOverviews:
                if (evt.FactionOverviews != null) galaxy.SetFactionOverviews(evt.FactionOverviews);
                return;

            case GameEventType.LogEvent:
                if (evt.Log != null) galaxy.AddLogEvents(evt.Log);
                return;

            case GameEventType.CommsChanged:
                if (evt.Comms != null) galaxy.Comms = evt.Comms;
                return;

            case GameEventType.SystemRevealed:
                // The reveal carries the whole system + its visible entities — apply it directly.
                if (evt.System != null)
                {
                    galaxy.AddKnownSystem(new SystemSummary(evt.System.SystemId, evt.System.Name)
                        { GalaxyX = evt.System.GalaxyX, GalaxyY = evt.System.GalaxyY });
                    galaxy.UpsertSystem(evt.System);
                }
                return;
        }

        if (evt.SystemId is null || evt.EntityId is not { } entityId) return;
        var system = galaxy.GetMutableSystem(evt.SystemId);
        if (system is null) return;

        switch (evt.Type)
        {
            case GameEventType.EntityRemoved:
            case GameEventType.EntityHidden:
                system.Remove(entityId);
                break;

            case GameEventType.EntityAdded:
            case GameEventType.EntityRevealed:
            case GameEventType.EntityChanged:
            case GameEventType.EntityRenamed:
                if (evt.Entity != null) system.Upsert(evt.Entity);
                break;
        }
    }
}
