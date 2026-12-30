using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Discord #game-feedback fixes of 27 Dec 2026: clicking a ship in the list zooms inside full 3D render range,
/// a ship Battery Bank can be installed on a colony, and a refit to engines burning another propellant unloads the old one.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FeedbackTrio1227Tests
{
    const double Au = 1.495978707e11;

    // ---------- Fix 1: ship zoom-to lands inside full 3D ----------

    [Test]
    public void ShipZoomTo_FromTheList_LandsWhereTheShipIsFully3D()
    {
        var state = NewState();
        Assert.That(MapZoomTo.ZoomAndPin(state, Ship, Sol), Is.True);

        var ship = state.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(Ship)!;
        double renderZoom = MapLod.RenderZoom(ship);
        Assert.That(renderZoom, Is.GreaterThan(0));
        double lengthPx = HullLengthM * TrueScaleOutline.PixelsPerMetre(state.Camera.ZoomLevel);
        Assert.That(state.Camera.ZoomLevel, Is.GreaterThanOrEqualTo(1.25 * renderZoom), "inside full 3D, not at the start of the fade");
        Assert.That(lengthPx, Is.GreaterThanOrEqualTo(1.25 * MapLod.ShipModelMinPx), "the hull is past the end of the 2D-to-3D fade");
        double blend = Math.Clamp((lengthPx - MapLod.ShipModelMinPx) / (0.25 * MapLod.ShipModelMinPx), 0, 1);
        Assert.That(blend, Is.EqualTo(1), "fully 3D");

        // The entity card's zoom icon ends the same way.
        var card = NewState();
        MapZoomTo.ZoomAndPin(card, new EntityState(ship, Sol));
        Assert.That(card.Camera.ZoomLevel, Is.EqualTo(state.Camera.ZoomLevel));
    }

    [Test]
    public void PlanetZoomTo_EndsInsideItsTexturedSphereRange()
    {
        var state = NewState();
        Assert.That(MapZoomTo.ZoomAndPin(state, Earth, Sol), Is.True);
        var earth = state.GameClient!.Galaxy.GetSystem(Sol)!.GetEntity(Earth)!;
        Assert.That(state.Camera.ZoomLevel, Is.EqualTo((float)(MapZoomTo.BodyFull3DFactor * MapLod.RenderZoom(earth))).Within(1e-3 * (float)MapLod.RenderZoom(earth)));
        double radiusPx = earth.GetView<MassVolumeView>()!.RadiusMetres / Au * state.Camera.ZoomLevel;
        Assert.That(radiusPx, Is.GreaterThan(MapLod.BodySphereMinPx * 1.25), "comfortably past the disc-to-sphere edge");
        Assert.That(MapLod.ForBody(radiusPx), Is.EqualTo(BodyLod.Sphere));
    }

    const string Sol = "sol";
    const int Star = 1, Earth = 2, Ship = 3;
    const double HullLengthM = 50;

    static GlobalUIState NewState()
    {
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        typeof(GlobalUIState).GetField("_savedCameraStates", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new Dictionary<string, CameraState>());
        typeof(GlobalUIState).GetProperty("GameClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(state, new FakeClient());
        state.Camera = new Camera(() => new Pulsar4X.Orbital.Vector2(1280, 720));
        state.SetActiveSystem(Sol);
        return state;
    }

    static EntitySnapshot Entity(int id, BodyKind kind, double xAu, int? parentId, double radiusM = 0, params IComponentView[] extra)
    {
        var views = new List<IComponentView> { new PositionView(new Vec3(xAu * Au, 0, 0), new Vec3(0, 0, 0), parentId) };
        if (radiusM > 0)
            views.Add(new MassVolumeView(1, radiusM, 1));
        views.AddRange(extra);
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    static IComponentView ShipLook()
    {
        var ship = (ShipView)RuntimeHelpers.GetUninitializedObject(typeof(ShipView));
        typeof(ShipView).GetProperty(nameof(ShipView.HullOutlineM))!.SetValue(ship, new[] { -25.0, -5, 25, 0, -25, 5 });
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
        readonly Dictionary<string, FakeSystem> _systems = new()
        {
            [Sol] = new FakeSystem(Sol,
                Entity(Star, BodyKind.Star, 0, null, 7e8),
                Entity(Earth, BodyKind.Planet, 1, Star, 6.4e6, new BodyView("Terrestrial", 9.8, 15, TimeSpan.FromHours(24), 23.4, "", 0, true)),
                Entity(Ship, BodyKind.Ship, 1.001, Earth, 0, ShipLook())),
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

    // ---------- Fix 2: ship Battery Bank installs on a colony ----------

    [Test]
    public void ShipBatteryBank_CanBeInstalledOnAColony_AndAddsToItsPowerStore()
    {
        var s = GameScene();
        var battery = s.Info.ComponentDesigns.Values.First(d => d.TemplateID == "battery-bank");
        Assert.That(battery.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation), Is.True, "mountable on a colony");
        Assert.That(LocalConstructionJob.IsCrate(battery), Is.True, "a colony installation crate");
        Assert.That(battery.TryGetAttribute<EnergyStoreAtb>(out var store), Is.True);

        var colony = s.Yard;
        var construction = (colony.TryGetDataBlob<LocalConstructionDB>(out var blob_LocalConstructionDB) ? blob_LocalConstructionDB : throw new KeyNotFoundException(nameof(LocalConstructionDB)));
        Assert.That(construction.PointsPerDay, Is.GreaterThan(0), "the colony can install");
        ColonyPowerProcessor.Recalc(colony);
        double before = colony.TryGetDataBlob<ColonyPowerDB>(out var p0) ? p0.StoreMax_kJ : 0;

        var crate = new ComponentInstance(battery);
        Assert.That(s.Storage.AddCargoByUnit(crate, 1), Is.EqualTo(1));
        var queued = new CommandTranslator(s.Game).Translate(s.Faction, colony, new InstallComponentCommand(colony.Id, crate.ID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        for (int day = 0; day < 400 && construction.BuildQueue.Count > 0; day++)
            new LocalConstructionProcessor().ProcessEntity(colony, 86400);
        Assert.That(construction.BuildQueue, Is.Empty, "the battery was mounted");

        var installed = (colony.TryGetDataBlob<ComponentInstancesDB>(out var blob_ComponentInstancesDB) ? blob_ComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Where(c => c.Design.UniqueID == battery.UniqueID).ToList();
        Assert.That(installed, Has.Count.EqualTo(1));
        Assert.That(s.Storage.GetUnitsStored(crate, false), Is.EqualTo(0), "it left the warehouse");

        ColonyPowerProcessor.Recalc(colony);
        double after = (colony.TryGetDataBlob<ColonyPowerDB>(out var blob_ColonyPowerDB) ? blob_ColonyPowerDB : throw new KeyNotFoundException(nameof(ColonyPowerDB))).StoreMax_kJ;
        Assert.That(after - before, Is.EqualTo(store!.MaxStore).Within(1e-6 * store.MaxStore + 1e-6), "the colony grid gained the battery's store");
    }

    // ---------- Fix 3: refit to another engine fuel unloads the old fuel ----------

    [Test]
    public void RefitToEnginesBurningAnotherFuel_UnloadsTheOldFuel_AndTheShipCanRefuelWithTheNew()
    {
        var s = GameScene();
        var engines = s.Info.ComponentDesigns.Values
            .Where(d => d.TryGetAttribute<NewtonionThrustAtb>(out _) && ShipRefitJob.IsShipPart(d))
            .GroupBy(d => d.GetAttribute<NewtonionThrustAtb>().FuelType)
            .ToList();
        Assert.That(engines.Count, Is.GreaterThanOrEqualTo(2), "engines burning at least two propellants");

        var ship = s.Ship;
        var comps = (ship.TryGetDataBlob<ComponentInstancesDB>(out var blob_ComponentInstancesDB) ? blob_ComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB)));
        var oldEngines = comps.AllComponents.Values.Where(c => c.Design.TryGetAttribute<NewtonionThrustAtb>(out _)).ToList();
        Assert.That(oldEngines, Is.Not.Empty, "the ship has engines");
        string oldFuelId = oldEngines[0].Design.GetAttribute<NewtonionThrustAtb>().FuelType;
        var newEngine = engines.First(g => g.Key != oldFuelId).OrderBy(d => d.MassPerUnit).First();
        string newFuelId = newEngine.GetAttribute<NewtonionThrustAtb>().FuelType;

        var cargo = (ship.TryGetDataBlob<CargoStorageDB>(out var blob_CargoStorageDB) ? blob_CargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB)));
        var oldFuel = s.Info.Data.CargoGoods.GetAny(oldFuelId)!;
        var newFuel = s.Info.Data.CargoGoods.GetAny(newFuelId)!;
        long room = cargo.GetFreeUnitSpace(oldFuel);
        Assert.That(room, Is.GreaterThan(0), "the ship has fuel tanks");
        cargo.AddCargoByUnit(oldFuel, room);
        long oldAboard = cargo.GetUnitsStored(oldFuel, false);
        Assert.That(oldAboard, Is.GreaterThan(0));
        long newRoomBefore = cargo.GetFreeUnitSpace(newFuel);
        TestContext.Out.WriteLine($"old {oldFuelId} aboard {oldAboard}, free units of {newFuelId} before refit {newRoomBefore}");
        long colonyOldBefore = s.Storage.GetUnitsStored(oldFuel, false);

        var mounts = new List<int>();
        for (int i = 0; i < oldEngines.Count; i++)
        {
            var part = new ComponentInstance(newEngine);
            Assert.That(s.Storage.AddCargoByUnit(part, 1), Is.EqualTo(1));
            mounts.Add(part.ID);
        }
        var result = new CommandTranslator(s.Game).Translate(s.Faction, s.Yard, new QueueShipRefitCommand(
            s.Yard.Id, s.LineId, ship.Id, oldEngines.Select(e => e.ID).ToArray(), mounts.ToArray()));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        for (int day = 0; day < 400 && ShipRefitJob.JobsOf(s.Yard).Any(); day++)
            new IndustryProcessor().ProcessEntity(s.Yard, 86400);
        Assert.That(ShipRefitJob.JobsOf(s.Yard), Is.Empty, "the refit completed");

        var fuelsNow = comps.AllComponents.Values.Where(c => c.Design.TryGetAttribute<NewtonionThrustAtb>(out _))
            .Select(c => c.Design.GetAttribute<NewtonionThrustAtb>().FuelType).Distinct().ToList();
        Assert.That(fuelsNow, Is.EqualTo(new[] { newFuelId }));
        Assert.That(cargo.GetUnitsStored(oldFuel, false), Is.EqualTo(0), "the old propellant is gone from the tanks");
        Assert.That(s.Storage.GetUnitsStored(oldFuel, false) - colonyOldBefore, Is.EqualTo(oldAboard), "it went back to the yard's stockpile");

        long newRoom = cargo.GetFreeUnitSpace(newFuel);
        Assert.That(newRoom, Is.GreaterThan(newRoomBefore), "more room for the new propellant than before");
        Assert.That(cargo.AddCargoByUnit(newFuel, newRoom), Is.EqualTo(newRoom), "the ship refuels with the new propellant");
        Assert.That(FuelSituation.TryGetFuelMass(ship, out var fuel, out double stored, out _), Is.True);
        Assert.That(fuel.UniqueID, Is.EqualTo(newFuelId));
        Assert.That(stored, Is.GreaterThan(0));
    }

    [Test]
    public void RefitThatKeepsTheEngineFuel_LeavesTheFuelAboard()
    {
        var s = GameScene();
        var ship = s.Ship;
        var comps = (ship.TryGetDataBlob<ComponentInstancesDB>(out var blob_ComponentInstancesDB) ? blob_ComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB)));
        var engine = comps.AllComponents.Values.First(c => c.Design.TryGetAttribute<NewtonionThrustAtb>(out _));
        var oldFuel = s.Info.Data.CargoGoods.GetAny(engine.Design.GetAttribute<NewtonionThrustAtb>().FuelType)!;
        var cargo = (ship.TryGetDataBlob<CargoStorageDB>(out var blob_CargoStorageDB) ? blob_CargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB)));
        cargo.AddCargoByUnit(oldFuel, cargo.GetFreeUnitSpace(oldFuel));
        long aboard = cargo.GetUnitsStored(oldFuel, false);
        Assert.That(aboard, Is.GreaterThan(0));

        var battery = s.Info.ComponentDesigns.Values.First(d => d.TemplateID == "battery-bank");
        var part = new ComponentInstance(battery);
        Assert.That(s.Storage.AddCargoByUnit(part, 1), Is.EqualTo(1));
        var result = new CommandTranslator(s.Game).Translate(s.Faction, s.Yard, new QueueShipRefitCommand(
            s.Yard.Id, s.LineId, ship.Id, Array.Empty<int>(), new[] { part.ID }));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        for (int day = 0; day < 400 && ShipRefitJob.JobsOf(s.Yard).Any(); day++)
            new IndustryProcessor().ProcessEntity(s.Yard, 86400);
        Assert.That(ShipRefitJob.JobsOf(s.Yard), Is.Empty);
        Assert.That(cargo.GetUnitsStored(oldFuel, false), Is.EqualTo(aboard), "same engines, fuel stays");
    }

    sealed record Scene(Game Game, Entity Faction, FactionInfoDB Info, Entity Yard, string LineId, CargoStorageDB Storage, Entity Ship);

    static Scene GameScene()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var info = (faction.TryGetDataBlob<FactionInfoDB>(out var blob_FactionInfoDB) ? blob_FactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB)));

        Entity? yard = null;
        string? lineId = null;
        foreach (var system in game.Systems)
            foreach (var entity in system.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
                if (yard == null && entity.FactionOwnerID == faction.Id && entity.HasDataBlob<LocalConstructionDB>())
                    foreach (var (id, line) in (entity.TryGetDataBlob<IndustryAbilityDB>(out var blob_IndustryAbilityDB) ? blob_IndustryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines)
                        if (lineId == null && IndustryTools.IsShipyardLine(line))
                            (yard, lineId) = (entity, id);
        Assert.That(yard, Is.Not.Null, "no player shipyard");
        var industry = (yard!.TryGetDataBlob<IndustryAbilityDB>(out var blob_ind) ? blob_ind : throw new KeyNotFoundException(nameof(IndustryAbilityDB)));
        foreach (var line in industry.ProductionLines.Values)
            line.Jobs.Clear();

        var slip = industry.ProductionLines[lineId!];
        var design = info.ShipDesigns.Values.First(d => d.MassPerUnit <= slip.MaxVolume
            && d.Components.Any(c => c.design.TryGetAttribute<NewtonionThrustAtb>(out _)));
        var ship = ShipFactory.CreateShip(design, faction, (yard.TryGetDataBlob<ColonyInfoDB>(out var blob_ColonyInfoDB) ? blob_ColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity, "Refit Subject");
        if (!ship.HasDataBlob<CargoStorageDB>())
            ship.SetDataBlob(new CargoStorageDB());
        (ship.TryGetDataBlob<CargoStorageDB>(out var blob_CargoStorageDB) ? blob_CargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TransferRangeDv_mps = 1e12;
        var storage = (yard.TryGetDataBlob<CargoStorageDB>(out var blob_yardCargo) ? blob_yardCargo : throw new KeyNotFoundException(nameof(CargoStorageDB)));
        storage.TransferRangeDv_mps = 1e12;
        return new Scene(game, faction, info, yard, lineId!, storage, ship);
    }
}
