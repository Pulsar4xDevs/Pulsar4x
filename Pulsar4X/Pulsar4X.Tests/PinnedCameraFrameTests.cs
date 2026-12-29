using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Playtest 1222: zoomed in on a pinned ship with the clock running at minute or hour steps, the ship flickered and the map
/// fell to 9 FPS. Tilted, every orbit-ring segment is projected through the camera (<see cref="Camera.TryProjectSegment_m"/>),
/// and each projection reads the pinned ship's position (<see cref="Camera.CameraWorldPosition"/>, a <see cref="SnapshotPosition"/>).
/// Its memo is keyed by the drawn time, and the drawn time moved on with every read, so each read propagated the orbit again
/// and landed somewhere else. Within a frame (<see cref="MapDisplayClock.BeginFrame"/>) the pinned point must not move.
/// A UI state with no window over a fake galaxy: one planet and a ship in low orbit round it.
/// </summary>
[TestFixture]
[NonParallelizable]
public class PinnedCameraFrameTests
{
    const string Sol = "sol";
    const int Earth = 1, Ship = 2;
    const double EarthMu = 3.986e14, OrbitM = 7.0e6;

    [Test]
    public void APinnedShip_ReadsTheSamePointForTheWholeFrame_WhileTheClockRunsAtHourSteps()
    {
        MapDisplayClock.Shared.Reset();
        var state = NewState();
        state.Camera.PinToEntity(Ship, Sol, state);
        state.Camera.SetZoomLevel((float)Camera.MaxZoomLevel);

        MapDisplayClock.Shared.BeginFrame();
        _ = state.Camera.CameraWorldPosition;
        // Let the clock run: at an hour a second, 20 ms is 72 s of orbit, some 540 km at 7.5 km/s.
        Spin(20);
        MapDisplayClock.Shared.BeginFrame();
        var first = state.Camera.CameraWorldPosition;
        for (int i = 0; i < 2000; i++)
        {
            // What a ring segment costs the camera: its pinned point read two or three times (TryProjectSegment_m).
            state.Camera.TryProjectSegment_m(new Pulsar4X.Orbital.Vector2(first.X + 10, first.Y),
                new Pulsar4X.Orbital.Vector2(first.X + 20, first.Y + 5), out _, out _);
            if (i % 200 == 0)
                Spin(1);
        }
        var last = state.Camera.CameraWorldPosition;
        Assert.That(last.X, Is.EqualTo(first.X), "the pinned point does not move within a frame");
        Assert.That(last.Y, Is.EqualTo(first.Y));

        Spin(20);
        MapDisplayClock.Shared.BeginFrame();
        var next = state.Camera.CameraWorldPosition;
        double moved = Math.Sqrt((next.X - first.X) * (next.X - first.X) + (next.Y - first.Y) * (next.Y - first.Y));
        Assert.That(moved, Is.GreaterThan(1000), "the next frame is drawn later in the orbit");
    }

    static void Spin(int ms)
    {
        long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * ms / 1000;
        while (Stopwatch.GetTimestamp() < until) { }
    }

    static GlobalUIState NewState()
    {
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        typeof(GlobalUIState).GetProperty("GameClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new FakeClient());
        state.Camera = new Camera(() => new Pulsar4X.Orbital.Vector2(1280, 720));
        return state;
    }

    static readonly DateTime T0 = new(2059, 10, 31, 8, 0, 0, DateTimeKind.Utc);

    static EntitySnapshot Planet() => new()
    {
        Id = Earth, Kind = BodyKind.Planet,
        Views = new List<IComponentView> { new PositionView(new Vec3(1.496e11, 0, 0), new Vec3(0, 0, 0), null), new MassVolumeView(6e24, 6.4e6, 5500) },
    };

    static EntitySnapshot OrbitingShip() => new()
    {
        Id = Ship, Kind = BodyKind.Ship,
        Views = new List<IComponentView>
        {
            new PositionView(new Vec3(OrbitM, 0, 0), new Vec3(0, 0, 0), Earth),
            new OrbitView(OrbitM / 1000, 0, 2 * Math.PI * Math.Sqrt(OrbitM * OrbitM * OrbitM / EarthMu), Earth)
            {
                SemiMajorAxisM = OrbitM,
                MeanMotionRadPerSec = Math.Sqrt(EarthMu / (OrbitM * OrbitM * OrbitM)),
                StandardGravParameter = EarthMu,
                Epoch = T0,
            },
        },
    };

    sealed class FakeSystem : IClientSystem
    {
        readonly Dictionary<int, EntitySnapshot> _entities = new[] { Planet(), OrbitingShip() }.ToDictionary(e => e.Id);
        public string SystemId => Sol;
        public string Name => Sol;
        public DateTime DateTime => T0;
        public IReadOnlyCollection<EntitySnapshot> Entities => _entities.Values;
        public EntitySnapshot? GetEntity(int entityId) => _entities.GetValueOrDefault(entityId);
        public int Version => 1;
    }

    sealed class FakeGalaxy : IClientGalaxy
    {
        readonly FakeSystem _sol = new();
        // Running, an hour a tick, a tick a second.
        public TimeState Time => new(T0, true, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1));
        public IReadOnlyCollection<SystemSummary> KnownSystems => new[] { new SystemSummary(Sol, Sol) };
        public IClientSystem? GetSystem(string systemId) => systemId == Sol ? _sol : null;
        public IReadOnlyList<FleetSnapshot> Fleets => Array.Empty<FleetSnapshot>();
        public IReadOnlyList<ShipSnapshot> UnattachedShips => Array.Empty<ShipSnapshot>();
        public FactionSnapshot? Faction => null;
        public ResearchSnapshot? Research => null;
        public ComponentDesignsSnapshot? ComponentDesigns => null;
        public IReadOnlyList<CommanderSnapshot> Commanders => Array.Empty<CommanderSnapshot>();
        public IReadOnlyList<FactionStanceRow> Stances => Array.Empty<FactionStanceRow>();
        public IReadOnlyList<FreeAgentSnapshot> FreeAgents => Array.Empty<FreeAgentSnapshot>();
        public IReadOnlyList<LogEvent> EventLog => Array.Empty<LogEvent>();
        public CommsSnapshot Comms => CommsSnapshot.Empty;
    }

    sealed class FakeClient : IGameClient
    {
        public IClientGalaxy Galaxy { get; } = new FakeGalaxy();
        public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public PlayerSession Session => throw new NotSupportedException();
        public bool IsConnected => true;
        public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null) => throw new NotSupportedException();
        public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1) => throw new NotSupportedException();
        public PriceIntelView GetPriceIntel(int colonyId) => throw new NotSupportedException();
        public ProfitHintsView GetProfitHints(int colonyId) => throw new NotSupportedException();
        public GoodInfoView? GetGoodInfo(string goodId, int? placeId) => throw new NotSupportedException();
        public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null) => throw new NotSupportedException();
        public DeltaVMapView PreviewDeltaVMap(string systemId) => throw new NotSupportedException();
        public GroundForcesView GetGroundForces() => throw new NotSupportedException();
        public GroundMarchForecast PreviewMarch(int armyId, int colonyId) => throw new NotSupportedException();
        public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design) => throw new NotSupportedException();
        public GroundKitStats PreviewGroundKit(GroundKitSpec kit) => throw new NotSupportedException();
        public GroundClashView GetGroundClash(int battleId, int clash) => throw new NotSupportedException();
        public GroundInteriorView GetGroundInterior(int colonyId) => throw new NotSupportedException();
        public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent) => throw new NotSupportedException();
        public ShipMapModel? GetShipModel(int shipId) => null;
        public void Update() { }
        public event Action<GameEventEnvelope>? EventReceived { add { } remove { } }
    }
}
