using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>
    /// HostConsole auto-joins after a hosted server starts, which raises game-loaded and
    /// constructs DebugWindow. That used to throw when there is no local engine Game.
    /// These tests use a headless GlobalUIState (no SDL) because InClientHosting tests
    /// do not construct the real UI.
    /// </summary>
    [TestFixture]
    public class DebugWindowRemoteLoadTests
    {
        [Test]
        public void RaiseGameLoaded_with_a_remote_client_and_no_local_Game_does_not_throw()
        {
            var previous = UpdateWindowState._uiState;
            try
            {
                var state = HeadlessUiState();
                UpdateWindowState._uiState = state;
                Assert.That(GameLifecycle.Instance?.Game, Is.Null, "this fixture never constructs a local engine game");

                state.OnGameClientBound(new FakeRemoteGameClient(), null);
                Assert.That(state.IsGameLoaded, Is.True, "a joined or hosted session binds a client");

                // Same hook DevToolWindows.Register installs. Register itself needs field
                // initializers (DevTools) that a headless GlobalUIState does not run.
                state.OnGameLoaded += () => DebugWindow.GetInstance().SetGameEvents();
                Assert.DoesNotThrow(() => state.RaiseGameLoaded());

                var window = DebugWindow.GetInstance();
                Assert.That(window, Is.Not.Null);
                Assert.That(window.SystemState, Is.Null);
                Assert.DoesNotThrow(() => window.RefreshFactionEntites(state));
                Assert.DoesNotThrow(() => window.SetGameEvents());
            }
            finally
            {
                previous?.WindowManager?.UnloadAllWindows();
                UpdateWindowState._uiState?.WindowManager?.UnloadAllWindows();
                UpdateWindowState._uiState = previous;
            }
        }

        // Skip the SDL-backed GlobalUIState constructor (it creates a renderer).
        static GlobalUIState HeadlessUiState()
        {
            var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
            var windowManager = typeof(GlobalUIState).GetProperty(nameof(GlobalUIState.WindowManager),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new InvalidOperationException("WindowManager property not found");
            windowManager.SetValue(state, new WindowManager());
            return state;
        }

        sealed class FakeRemoteGameClient : IGameClient
        {
            public PlayerSession Session => default;
            public bool IsConnected => true;
            public IClientGalaxy Galaxy => throw new NotSupportedException();
            public event Action<GameEventEnvelope>? EventReceived { add { } remove { } }
            public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null) => throw new NotSupportedException();
            public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1) => throw new NotSupportedException();
            public PriceIntelView GetPriceIntel(int colonyId) => throw new NotSupportedException();
            public ProfitHintsView GetProfitHints(int colonyId) => throw new NotSupportedException();
            public ShipMapModel? GetShipModel(int shipId) => null;
            public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null) => throw new NotSupportedException();
            public DeltaVMapView PreviewDeltaVMap(string systemId) => throw new NotSupportedException();
            public GoodInfoView? GetGoodInfo(string goodId, int? placeId) => throw new NotSupportedException();
            public GroundForcesView GetGroundForces() => throw new NotSupportedException();
            public GroundMarchForecast PreviewMarch(int armyId, int colonyId) => throw new NotSupportedException();
            public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design) => throw new NotSupportedException();
            public GroundKitStats PreviewGroundKit(GroundKitSpec kit) => throw new NotSupportedException();
            public GroundClashView GetGroundClash(int battleId, int clash) => throw new NotSupportedException();
            public GroundInteriorView GetGroundInterior(int colonyId) => throw new NotSupportedException();
            public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent) => throw new NotSupportedException();
            public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void Update() { }
        }
    }
}
