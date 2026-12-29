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
/// Ship model prewarm (27 Dec 2026): the ship texture atlas is painted from startup, and a ship's 3D model is fetched ahead of
/// the first 3D draw, on "Zoom to this" and for the designs in the system on screen, so the 3D ship does not pop in late.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ShipModelPrewarm1227Tests
{
    // ---------- Atlas ----------

    [Test]
    public void AtlasWarmUp_StartsPaintingInTheBackground_AndIsIdempotent()
    {
        var atlas = new ShipTextureAtlas((_, _, _) => IntPtr.Zero);
        var sw = Stopwatch.StartNew();
        atlas.WarmUp();
        sw.Stop();
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(500)), "WarmUp does not wait for the painting");

        Assert.That(SpinWait.SpinUntil(() => atlas.Ready, TimeSpan.FromSeconds(60)), Is.True, "the painting finishes on its own");
        var pixels = atlas.Pixels(0);
        atlas.WarmUp();
        atlas.WarmUp();
        Assert.That(atlas.Ready, Is.True);
        Assert.That(atlas.Pixels(0), Is.SameAs(pixels), "warming again does not paint again");
    }

    [Test]
    public void AtlasWarmUp_ManyThreadsAtOnce_PaintOnce()
    {
        var atlas = new ShipTextureAtlas((_, _, _) => IntPtr.Zero);
        Parallel.For(0, 8, _ => atlas.WarmUp());
        Assert.That(SpinWait.SpinUntil(() => atlas.Ready, TimeSpan.FromSeconds(60)), Is.True);
        var pixels = atlas.Pixels(2);
        Parallel.For(0, 8, _ => { atlas.WarmUp(); GC.KeepAlive(atlas.Ready); });
        Assert.That(atlas.Pixels(2), Is.SameAs(pixels));
    }

    // ---------- Model cache ----------

    [Test]
    public void Prefetch_FetchesOncePerDesign_AndTryGetThenReturnsTheCachedModel()
    {
        var cache = new ShipModelCache();
        var client = new CountingClient();
        var designA = new[] { -25.0, -5, 25, 0, -25, 5 };
        var designB = new[] { -10.0, -2, 10, 0, -10, 2 };

        cache.Prefetch(client, 1, designA);
        cache.Prefetch(client, 2, designA); // another ship of the same design
        cache.Prefetch(client, 3, designA);
        cache.Prefetch(client, 4, designB);
        cache.Prefetch(client, 5, null);
        cache.Prefetch(null, 6, new[] { 1.0, 2, 3, 4, 5, 6 });

        Assert.That(SpinWait.SpinUntil(() => cache.TryGet(client, 1, designA) != null && cache.TryGet(client, 4, designB) != null, TimeSpan.FromSeconds(30)), Is.True);
        for (int i = 0; i < 5; i++)
        {
            Assert.That(cache.TryGet(client, 2, designA), Is.SameAs(client.ModelFor(1)));
            Assert.That(cache.TryGet(client, 4, designB), Is.SameAs(client.ModelFor(4)));
        }
        Assert.That(client.Calls, Is.EqualTo(2), "one fetch per unique design outline");
        Assert.That(client.ShipsAsked.OrderBy(x => x), Is.EqualTo(new[] { 1, 4 }));
    }

    [Test]
    public void Prewarm_FetchesEachDesignOnce_OneAtATime()
    {
        var cache = new ShipModelCache();
        var client = new CountingClient { DelayMs = 30 };
        var outlines = Enumerable.Range(0, 6).Select(i => new[] { -10.0 - i, -2, 10 + i, 0, -10.0 - i, 2 }).ToArray();
        var designs = new List<(int, double[])>();
        for (int i = 0; i < outlines.Length; i++)
        {
            designs.Add((100 + i, outlines[i]));
            designs.Add((200 + i, outlines[i])); // a second ship of each design
        }

        Assert.That(cache.Prewarm(client, designs), Is.EqualTo(6));
        Assert.That(cache.Prewarm(client, designs), Is.EqualTo(0), "already queued or fetched");
        Assert.That(cache.WaitForPrewarm(TimeSpan.FromSeconds(60)), Is.True);

        Assert.That(client.Calls, Is.EqualTo(6));
        Assert.That(client.MaxConcurrent, Is.EqualTo(1), "fetched one after another");
        foreach (var o in outlines)
            Assert.That(cache.TryGet(client, 999, o), Is.Not.Null, "ready before any ship is drawn");
        Assert.That(client.Calls, Is.EqualTo(6), "drawing does not fetch again");
    }

    [Test]
    public void Prewarm_SkipsDesignsAlreadyPrefetched_AndCancelDropsWaitingOnes()
    {
        var cache = new ShipModelCache();
        var client = new CountingClient { DelayMs = 200 };
        var a = new[] { -1.0, -1, 1, 0, -1, 1 };
        var b = new[] { -2.0, -1, 2, 0, -2, 1 };
        var c = new[] { -3.0, -1, 3, 0, -3, 1 };

        cache.Prefetch(client, 1, a);
        Assert.That(cache.Prewarm(client, new[] { (1, a), (2, b), (3, c) }), Is.EqualTo(2), "a was already asked for");
        cache.CancelPrewarm(client);
        Assert.That(cache.WaitForPrewarm(TimeSpan.FromSeconds(60)), Is.True);
        // Whatever was already being fetched finishes; what was still waiting is dropped and can be queued again later.
        int fetched = client.Calls;
        Assert.That(fetched, Is.LessThanOrEqualTo(3));
        int requeued = cache.Prewarm(client, new[] { (2, b), (3, c) });
        Assert.That(cache.WaitForPrewarm(TimeSpan.FromSeconds(60)), Is.True);
        Assert.That(client.Calls, Is.EqualTo(3), "every design ends up fetched once (requeued " + requeued + ")");
        Assert.That(cache.TryGet(client, 2, b), Is.Not.Null);
        Assert.That(cache.TryGet(client, 3, c), Is.Not.Null);
    }

    // ---------- Zoom to ----------

    [Test]
    public void ZoomAndPin_ToAShip_StartsFetchingItsModel()
    {
        var state = NewState();
        var ship = state.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(Ship)!;
        var outline = (double[])ship.GetView<ShipView>()!.HullOutlineM!;
        Assert.That(ShipModelCache.Shared.IsAsked(outline), Is.False, "not asked before the zoom");

        MapZoomTo.ZoomAndPin(state, new EntityState(ship, Sol));

        Assert.That(ShipModelCache.Shared.IsAsked(outline), Is.True, "zooming to the ship asks for its model");
        var client = (CountingClient)state.GameClient!;
        Assert.That(SpinWait.SpinUntil(() => ShipModelCache.Shared.TryGet(client, Ship, outline) != null, TimeSpan.FromSeconds(30)), Is.True);
        Assert.That(client.Calls, Is.EqualTo(1));
    }

    [Test]
    public void ZoomAndPin_ToAPlanet_AsksForNoShipModel()
    {
        var state = NewState();
        MapZoomTo.ZoomAndPin(state, new EntityState(state.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(Earth)!, Sol));
        Assert.That(((CountingClient)state.GameClient!).Calls, Is.EqualTo(0));
    }

    const string Sol = "sol";
    const int Star = 1, Earth = 2, Ship = 3;
    static int s_outlineSeed = 1000;

    static GlobalUIState NewState()
    {
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        typeof(GlobalUIState).GetField("_savedCameraStates", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new Dictionary<string, CameraState>());
        typeof(GlobalUIState).GetProperty("GameClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new CountingClient());
        state.Camera = new Camera(() => new Pulsar4X.Orbital.Vector2(1280, 720));
        state.SetActiveSystem(Sol);
        return state;
    }

    static EntitySnapshot Entity(int id, BodyKind kind, double xAu, int? parentId, double radiusM = 0, params IComponentView[] extra)
    {
        const double Au = 1.495978707e11;
        var views = new List<IComponentView> { new PositionView(new Vec3(xAu * Au, 0, 0), new Vec3(0, 0, 0), parentId) };
        if (radiusM > 0)
            views.Add(new MassVolumeView(1, radiusM, 1));
        views.AddRange(extra);
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    static IComponentView ShipLook()
    {
        var ship = (ShipView)RuntimeHelpers.GetUninitializedObject(typeof(ShipView));
        double n = Interlocked.Increment(ref s_outlineSeed);
        typeof(ShipView).GetProperty(nameof(ShipView.HullOutlineM))!.SetValue(ship, new[] { -n, -5, n, 0, -n, 5 });
        return ship;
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
        readonly Dictionary<string, FakeSystem> _systems;
        public FakeGalaxy()
        {
            _systems = new()
            {
                [Sol] = new FakeSystem(Sol,
                    Entity(Star, BodyKind.Star, 0, null, 7e8),
                    Entity(Earth, BodyKind.Planet, 1, Star, 6.4e6, new BodyView("Terrestrial", 9.8, 15, TimeSpan.FromHours(24), 23.4, "", 0, true)),
                    Entity(Ship, BodyKind.Ship, 1.001, Earth, 0, ShipLook())),
            };
        }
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

    sealed class CountingClient : IGameClient
    {
        readonly object _lock = new();
        readonly Dictionary<int, ShipMapModel> _models = new();
        readonly List<int> _asked = new();
        int _calls, _concurrent, _maxConcurrent;

        public int DelayMs { get; init; }
        public int Calls { get { lock (_lock) return _calls; } }
        public int MaxConcurrent { get { lock (_lock) return _maxConcurrent; } }
        public int[] ShipsAsked { get { lock (_lock) return _asked.ToArray(); } }
        public ShipMapModel ModelFor(int shipId) { lock (_lock) return _models[shipId]; }

        public ShipMapModel? GetShipModel(int shipId)
        {
            lock (_lock)
            {
                _calls++;
                _asked.Add(shipId);
                _concurrent++;
                _maxConcurrent = Math.Max(_maxConcurrent, _concurrent);
            }
            if (DelayMs > 0)
                Thread.Sleep(DelayMs);
            var mesh = new Mesh3D(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, 2 }, new float[] { 0, 0, 1 }, new byte[] { ShipMapModel.Hull });
            var model = new ShipMapModel(mesh, mesh, 200, 200, 200);
            lock (_lock)
            {
                _concurrent--;
                _models[shipId] = model;
            }
            return model;
        }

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
        public void Update() { }
        public event Action<GameEventEnvelope>? EventReceived { add { } remove { } }
    }
}
