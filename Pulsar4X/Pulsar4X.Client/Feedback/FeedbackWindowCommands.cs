using System;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// Forwards <see cref="IGameClient"/> and rejects <see cref="IGameClient.SubmitCommandAsync"/>
/// (and time-control writes) while a feedback submit with a save attached is packing the zip.
/// Installed around the bound client in <see cref="GlobalUIState.OnGameClientBound"/>.
/// The guard is for player input only: the feedback backend's own clock restore after a save goes to
/// <see cref="Unwrap"/>'s inner client (see <see cref="FeedbackGame.FromClient"/>).
/// </summary>
public sealed class FeedbackWindowCommands : IGameClient
{
    readonly Func<bool> _blocksCommands;

    /// <param name="blocksCommands">When writes are dropped; defaults to <see cref="FeedbackWindow.BlocksCommands"/>
    /// (tests pass their own, since the window needs the SDL-backed UI state).</param>
    public FeedbackWindowCommands(IGameClient inner, Func<bool>? blocksCommands = null)
    {
        Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _blocksCommands = blocksCommands ?? (() => FeedbackWindow.BlocksCommands);
    }

    public IGameClient Inner { get; }

    public static IGameClient Unwrap(IGameClient? client)
        => client is FeedbackWindowCommands guarded ? guarded.Inner : client!;

    public static IGameClient Wrap(IGameClient client)
        => client is FeedbackWindowCommands ? client : new FeedbackWindowCommands(client);

    public PlayerSession Session => Inner.Session;
    public bool IsConnected => Inner.IsConnected;
    public IClientGalaxy Galaxy => Inner.Galaxy;

    public event Action<GameEventEnvelope>? EventReceived
    {
        add => Inner.EventReceived += value;
        remove => Inner.EventReceived -= value;
    }

    public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default)
        => Inner.ConnectAsync(request, cancellationToken);

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
        => Inner.DisconnectAsync(cancellationToken);

    public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default)
    {
        if (_blocksCommands())
            return Task.FromResult(CommandResult.Reject("Feedback is saving the game; wait a moment."));
        return Inner.SubmitCommandAsync(command, cancellationToken);
    }

    public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null)
        => Inner.PreviewMove(shipId, bodyId, options);

    public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1)
        => Inner.AppraiseGood(colonyId, cargoId, quantity);

    public PriceIntelView GetPriceIntel(int colonyId)
        => Inner.GetPriceIntel(colonyId);

    public ProfitHintsView GetProfitHints(int colonyId)
        => Inner.GetProfitHints(colonyId);

    public GoodInfoView? GetGoodInfo(string goodId, int? placeId)
        => Inner.GetGoodInfo(goodId, placeId);

    public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null)
        => Inner.PreviewTransferWindows(systemId, originBodyId);

    public DeltaVMapView PreviewDeltaVMap(string systemId)
        => Inner.PreviewDeltaVMap(systemId);

    public GroundForcesView GetGroundForces()
        => Inner.GetGroundForces();

    public GroundMarchForecast PreviewMarch(int armyId, int colonyId)
        => Inner.PreviewMarch(armyId, colonyId);

    public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design)
        => Inner.PreviewGroundDesign(design);

    public GroundKitStats PreviewGroundKit(GroundKitSpec kit)
        => Inner.PreviewGroundKit(kit);

    public GroundClashView GetGroundClash(int battleId, int clash)
        => Inner.GetGroundClash(battleId, clash);

    public GroundInteriorView GetGroundInterior(int colonyId)
        => Inner.GetGroundInterior(colonyId);

    public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent)
        => Inner.ReplayGroundHit(battleId, clash, hitEvent);

    public ShipMapModel? GetShipModel(int shipId)
        => Inner.GetShipModel(shipId);

    public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default)
    {
        if (_blocksCommands())
            return Task.CompletedTask;
        return Inner.SetTimeControlAsync(request, cancellationToken);
    }

    public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default)
        => Inner.SetSystemFocusAsync(systemId, cancellationToken);

    public void Update() => Inner.Update();
}
