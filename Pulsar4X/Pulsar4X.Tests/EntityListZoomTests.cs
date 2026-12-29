using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// The right-hand entity list's zoom (<see cref="MapZoomTo.ZoomAndPin(GlobalUIState, int, string)"/>, called by
/// <c>Selector.ListEntityClicked</c>) against the entity card's zoom icon
/// (<see cref="MapZoomTo.ZoomAndPin(GlobalUIState, EntityState)"/>): same zoom level, pin and camera position,
/// whatever the camera was pinned to before, and across systems. A UI state with no window, over a fake galaxy.
/// </summary>
[TestFixture]
public class EntityListZoomTests
{
    const string Sol = "sol";
    const string Alpha = "alpha";
    const double Au = 1.495978707e11;

    // Sol: a star, a planet with a moon, an asteroid, a colony on the planet and a ship. Alpha: a star, a planet and a ship.
    const int SolStar = 1, Earth = 2, Moon = 3, Rock = 4, EarthColony = 5, SolShip = 6;
    const int AlphaStar = 11, AlphaPlanet = 12, AlphaShip = 13;

    static readonly int[] SolEntities = { SolStar, Earth, Moon, Rock, EarthColony, SolShip };

    [TestCaseSource(nameof(SolEntities))]
    public void ListClick_GivesTheSameCameraAsTheCardZoomIcon(int entityId)
    {
        var card = NewState(Sol);
        var snapshot = card.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(entityId)!;
        MapZoomTo.ZoomAndPin(card, new EntityState(snapshot, Sol));

        var list = NewState(Sol);
        Assert.That(MapZoomTo.ZoomAndPin(list, entityId, Sol), Is.True);

        AssertSameCamera(list.Camera, card.Camera);
        Assert.That(list.Camera.IsPinnedToEntity, Is.True);
        Assert.That(list.Camera.PinnedEntityGuid, Is.EqualTo(entityId));
        AssertCentredOn(list, Sol, entityId);
    }

    [Test]
    public void ListClick_WhilePinnedToAnotherEntity_CentresOnTheClickedEntity()
    {
        var state = NewState(Sol);
        var earth = state.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(Earth)!;
        MapZoomTo.ZoomAndPin(state, new EntityState(earth, Sol));
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(Earth));

        Assert.That(MapZoomTo.ZoomAndPin(state, Rock, Sol), Is.True);

        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(Rock));
        AssertCentredOn(state, Sol, Rock);
    }

    [Test]
    public void ListClick_ShipInAnotherSystem_SwitchesSystemAndCentresOnIt()
    {
        var state = NewState(Sol);
        Assert.That(MapZoomTo.ZoomAndPin(state, AlphaShip, Alpha), Is.True);

        Assert.That(state.SelectedStarSystemId, Is.EqualTo(Alpha));
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(AlphaShip));
        AssertCentredOn(state, Alpha, AlphaShip);

        var card = NewState(Alpha);
        MapZoomTo.ZoomAndPin(card, new EntityState(card.GameClient!.Galaxy.GetSystem(Alpha)!.GetEntity(AlphaShip)!, Alpha));
        AssertSameCamera(state.Camera, card.Camera);
    }

    /// <summary>Going back to a system restores its saved camera, pin and all; the list must not add the click to it.</summary>
    [Test]
    public void ListClick_IntoASystemWhoseSavedCameraIsPinned_CentresOnTheClickedEntity()
    {
        var state = NewState(Alpha);
        MapZoomTo.ZoomAndPin(state, new EntityState(state.GameClient!.Galaxy.GetSystem(Alpha)!.GetEntity(AlphaPlanet)!, Alpha));
        state.SetActiveSystem(Sol);
        MapZoomTo.ZoomAndPin(state, Earth, Sol);

        Assert.That(MapZoomTo.ZoomAndPin(state, AlphaShip, Alpha), Is.True);

        Assert.That(state.SelectedStarSystemId, Is.EqualTo(Alpha));
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(AlphaShip));
        AssertCentredOn(state, Alpha, AlphaShip);
    }

    [Test]
    public void ListClick_EntityNotInTheSystem_LeavesTheCameraAlone()
    {
        var state = NewState(Sol);
        var before = state.Camera.CameraWorldPosition;
        float zoom = state.Camera.ZoomLevel;

        Assert.That(MapZoomTo.ZoomAndPin(state, AlphaShip, Sol), Is.False);
        Assert.That(MapZoomTo.ZoomAndPin(state, Earth, "nowhere"), Is.False);

        Assert.That(state.SelectedStarSystemId, Is.EqualTo(Sol));
        Assert.That(state.Camera.IsPinnedToEntity, Is.False);
        Assert.That(state.Camera.ZoomLevel, Is.EqualTo(zoom));
        Assert.That(state.Camera.CameraWorldPosition, Is.EqualTo(before));
    }

    static void AssertSameCamera(Camera actual, Camera expected)
    {
        Assert.That(actual.ZoomLevel, Is.EqualTo(expected.ZoomLevel));
        Assert.That(actual.IsPinnedToEntity, Is.EqualTo(expected.IsPinnedToEntity));
        Assert.That(actual.PinnedEntityGuid, Is.EqualTo(expected.PinnedEntityGuid));
        Assert.That(actual.CameraWorldPosition, Is.EqualTo(expected.CameraWorldPosition));
    }

    static void AssertCentredOn(GlobalUIState state, string systemId, int entityId)
    {
        var p = state.GameClient!.Galaxy.GetSystem(systemId)!.GetEntity(entityId)!.GetView<PositionView>()!.AbsolutePosition;
        var cam = state.Camera.CameraWorldPosition;
        Assert.That(cam.X, Is.EqualTo(p.X).Within(1));
        Assert.That(cam.Y, Is.EqualTo(p.Y).Within(1));
        Assert.That(cam.Z, Is.EqualTo(p.Z).Within(1));
    }

    /// <summary>A UI state with a fixed-size camera and the fake galaxy, showing <paramref name="systemId"/>. Its
    /// constructor opens an SDL renderer, so it is built bare and given only what the zoom path reads.</summary>
    static GlobalUIState NewState(string systemId)
    {
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        typeof(GlobalUIState).GetField("_savedCameraStates", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new Dictionary<string, CameraState>());
        typeof(GlobalUIState).GetProperty("GameClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new FakeClient());
        state.Camera = new Camera(() => new Pulsar4X.Orbital.Vector2(1280, 720));
        state.SetActiveSystem(systemId);
        return state;
    }

    static EntitySnapshot Entity(int id, BodyKind kind, double xAu, double yAu, int? parentId, double radiusM = 0, params IComponentView[] extra)
    {
        var views = new List<IComponentView> { new PositionView(new Vec3(xAu * Au, yAu * Au, 0), new Vec3(0, 0, 0), parentId) };
        if (radiusM > 0)
            views.Add(new MassVolumeView(1, radiusM, 1));
        views.AddRange(extra);
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    sealed class FakeSystem : IClientSystem
    {
        readonly Dictionary<int, EntitySnapshot> _entities;
        public FakeSystem(string id, params EntitySnapshot[] entities)
        {
            SystemId = id;
            _entities = entities.ToDictionary(e => e.Id);
        }
        public string SystemId { get; }
        public string Name => SystemId;
        public DateTime DateTime => default;
        public IReadOnlyCollection<EntitySnapshot> Entities => _entities.Values;
        public EntitySnapshot? GetEntity(int entityId) => _entities.GetValueOrDefault(entityId);
        public int Version => 1;
    }

    sealed class FakeGalaxy : IClientGalaxy
    {
        readonly Dictionary<string, FakeSystem> _systems = new()
        {
            [Sol] = new FakeSystem(Sol,
                Entity(SolStar, BodyKind.Star, 0, 0, null, 7e8),
                Entity(Earth, BodyKind.Planet, 1, 0, SolStar, 6.4e6),
                Entity(Moon, BodyKind.Moon, 1.0026, 0, Earth, 1.7e6),
                Entity(Rock, BodyKind.Asteroid, -2.7, 0.4, SolStar, 5e5),
                Entity(EarthColony, BodyKind.Colony, 1, 0, Earth, 0, new ColonyView(1000, Earth)),
                Entity(SolShip, BodyKind.Ship, 0.3, 1.1, SolStar)),
            [Alpha] = new FakeSystem(Alpha,
                Entity(AlphaStar, BodyKind.Star, 0, 0, null, 7e8),
                Entity(AlphaPlanet, BodyKind.Planet, 5, -3, AlphaStar, 6e6),
                Entity(AlphaShip, BodyKind.Ship, -4, 2, AlphaStar)),
        };

        public TimeState Time => new(default, false, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1));
        public IReadOnlyCollection<SystemSummary> KnownSystems => _systems.Keys.Select(k => new SystemSummary(k, k)).ToList();
        public IClientSystem? GetSystem(string systemId) => _systems.GetValueOrDefault(systemId);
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
