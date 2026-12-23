using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Recycling: a ship at a colony with a shipyard, or components and installations at a factory that builds them, is
/// taken apart by a normal industry job and returns its build mass (components broken down) as scrap that carries the
/// build composition (industry-water slice 3; a Recycler or Refinery then melts it). A scrapped ship's cargo is unloaded, its crew go to the pool.
/// </summary>
[TestFixture]
[NonParallelizable]
public class RecycleTests
{
    const string WarpTech = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _faction = null!;
    Entity _colony = null!;
    string _yardLine = "";
    FactionInfoDB Info => _faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    CargoStorageDB Storage => _colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB));
    IndustryAbilityDB Industry => _colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB));

    [SetUp]
    public void SetUp()
    {
        _yardLine = "";
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), WarpTech);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        foreach (var system in _game.Systems)
            foreach (var entity in system.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
                if (_yardLine == "" && entity.FactionOwnerID == _faction.Id && entity.HasDataBlob<ColonyInfoDB>()
                    && Recycling.ShipyardLine(entity) is { } line)
                    (_colony, _yardLine) = (entity, line);
        Assert.That(_yardLine, Is.Not.Empty, "a player colony with a shipyard");
        // Only the jobs these tests queue run, so warehouse changes are theirs.
        foreach (var line in Industry.ProductionLines.Values)
            line.Jobs.Clear();
    }

    Entity NewShip()
    {
        var slip = Industry.ProductionLines[_yardLine];
        var design = Info.ShipDesigns.Values.First(d => d.MassPerUnit <= slip.MaxVolume && d.CrewReq > 0);
        if (!_colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var ship = ShipFactory.CreateShip(design, _faction, colonyInfoDB.PlanetEntity, "Old Hull");
        if (!ship.HasDataBlob<CargoStorageDB>())
            ship.SetDataBlob(new CargoStorageDB());
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.TransferRangeDv_mps = 1e12;
        Storage.TransferRangeDv_mps = 1e12;
        return ship;
    }

    CommandResult Send(Entity target, GameCommand command) => new CommandTranslator(_game).Translate(_faction, target, command);

    void RunUntil(Func<bool> done, int maxDays = 400)
    {
        for (int day = 0; day < maxDays && !done(); day++)
            new IndustryProcessor().ProcessEntity(_colony, 0);
        Assert.That(done(), Is.True, "finished within " + maxDays + " days");
    }

    long Units(string id) => Info.Data.CargoGoods.GetAny(id) is { } good ? Storage.GetUnitsStored(good, false) : 0;

    /// <summary>The design's build resources with components broken down, independently of the engine helper.</summary>
    Dictionary<string, double> Raw(IConstructableDesign design, double count = 1, Dictionary<string, double>? into = null)
    {
        into ??= new Dictionary<string, double>();
        foreach (var (id, amount) in design.ResourceCosts)
        {
            if (Info.ComponentDesigns.TryGetValue(id, out var part))
                Raw(part, count * amount, into);
            else
                into[id] = into.GetValueOrDefault(id) + count * amount;
        }
        return into;
    }

    /// <summary>
    /// The scrap returned is the design's build mass, rounded down per item, and nothing it was built from comes back directly;
    /// the warehouse scrap pile carries the raw materials in its blend.
    /// </summary>
    void AssertScrap(IConstructableDesign design, IReadOnlyDictionary<string, long> returned, int items)
    {
        var raw = Raw(design);
        Assert.That(raw, Is.Not.Empty);
        double kg = raw.Sum(r => r.Value * (double)Info.Data.CargoGoods.GetAny(r.Key)!.MassPerUnit);
        Assert.That(returned[ScrapRecycling.ScrapId], Is.EqualTo(items * (long)Math.Floor(kg + 1e-9)));
        foreach (var id in raw.Keys)
            Assert.That(returned.GetValueOrDefault(id), Is.EqualTo(0), id + " comes back inside the scrap");
        var scrap = Info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId)!;
        // A manufactured part melts back to its own raw materials (industry plan v3), so look for the main one's main input.
        string main = raw.OrderByDescending(r => r.Value * (double)Info.Data.CargoGoods.GetAny(r.Key)!.MassPerUnit).First().Key;
        if (Info.Data.CargoGoods.GetAny(main) is ProcessedMaterial good && ScrapRecycling.IsPart(good))
            main = good.ResourceCosts.OrderByDescending(r => r.Value).First().Key;
        Assert.That(Blends.Of(Storage, scrap).Keys, Does.Contain(main));
    }

    Dictionary<string, long> Snapshot(IEnumerable<string> ids) => ids.Distinct().ToDictionary(id => id, Units);

    [Test]
    public void ScrappingAShip_ReturnsItsMassAsScrap_UnloadsItsCargo_AndSendsTheCrewToThePool()
    {
        var ship = NewShip();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var fuel = Info.Data.CargoGoods.GetAny("methalox") ?? Info.Data.CargoGoods.GetAny("rp-1");
        bool loaded = fuel != null && shipCargo.TypeStores.ContainsKey(fuel.CargoTypeID) && shipCargo.AddCargoByUnit(fuel, 10) > 0;
        var aboard = shipCargo.TypeStores.Values.SelectMany(s => s.CurrentStoreInUnits.Where(u => u.Value > 0)
            .Select(u => (s.Cargoables[u.Key].UniqueID, u.Value))).GroupBy(p => p.UniqueID).ToDictionary(g => g.Key, g => g.Sum(p => p.Value));
        int crew = ShipCrew.CrewAboard(ship);
        Assert.That(crew, Is.GreaterThan(0), "a crewed ship");
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        int captainId = shipInfoDB.CommanderID;
        int poolBefore = ShipCrew.Available(_colony, int.MaxValue);
        var design = ship.Blob<ShipInfoDB>().Design;
        var ids = Raw(design).Keys.Concat(aboard.Keys).Append(ScrapRecycling.ScrapId).ToList();
        var before = Snapshot(ids);

        var result = Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        var job = Industry.ProductionLines[_yardLine].Jobs.Single();
        Assert.That(job.Recycle!.Kind, Is.EqualTo(RecycleKind.Ship));
        Assert.That(job.ProductionPointsCost, Is.EqualTo((long)Math.Ceiling(design.IndustryPointCosts * 0.5)));
        var view = new GameProjector(_game).ProjectEntity(_colony, _faction.Id).GetView<IndustryView>()!;
        var jobView = view.ProductionLines.Single(l => l.Id == _yardLine).Jobs.Single();
        Assert.That(jobView.IsRecycle, Is.True);
        Assert.That(jobView.Recycle!.ShipEntityId, Is.EqualTo(ship.Id));
        Assert.That(jobView.Recycle.Returns, Is.Not.Empty);
        Assert.That(Send(ship, new RenameCommand(ship.Id, "Still flying")).Accepted, Is.False, "a ship queued for scrapping takes no orders");

        RunUntil(() => !ship.IsValid);

        var returned = ids.ToDictionary(id => id, id => Units(id) - before[id] - aboard.GetValueOrDefault(id));
        AssertScrap(design, returned, 1);
        if (loaded)
            Assert.That(aboard.ContainsKey(fuel!.UniqueID), Is.True, "the fuel aboard was unloaded to the colony");
        Assert.That(ShipCrew.Available(_colony, int.MaxValue), Is.EqualTo(poolBefore + crew), "the crew went to the pool");
        Assert.That(Industry.ProductionLines[_yardLine].Jobs, Is.Empty);
        if (captainId >= 0)
        {
            Assert.That(_colony.Manager!.TryGetGlobalEntityById(captainId, out var captain), Is.True, "the captain is not killed");
            if (!captain.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
            Assert.That(commanderDB.AssignedTo, Is.EqualTo(-1));
        }
    }

    ComponentDesign Recyclable(Func<ComponentDesign, bool> kind)
        => Info.ComponentDesigns.Values.Where(d => d.IsValid && kind(d) && d.ResourceCosts.Count > 0
                && !string.IsNullOrEmpty(d.CargoTypeID) && d.CargoTypeID != "None"
                && Recycling.LineFor(_colony, d) != null)
            .OrderBy(d => d.UniqueID, StringComparer.Ordinal).First();

    [Test]
    public void RecyclingStoredComponents_ReturnTheirMassAsScrap()
    {
        var part = Recyclable(ShipRefitJob.IsShipPart);
        Assert.That(Storage.AddCargoByUnit(new ComponentInstance(part), 1), Is.EqualTo(1));
        Assert.That(Storage.AddCargoByUnit(part, 1), Is.EqualTo(1), "a stack of the design counts too");
        var ids = Raw(part).Keys.Append(ScrapRecycling.ScrapId).ToList();
        var before = Snapshot(ids);

        var result = Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 2));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        string line = Recycling.LineFor(_colony, part)!;
        Assert.That(IndustryTools.IsShipyardLine(Industry.ProductionLines[line]), Is.False, "a factory line");
        RunUntil(() => !Recycling.JobsOf(_colony).Any());

        Assert.That(Recycling.Available(_colony, Storage, part), Is.EqualTo(0), "both taken apart");
        AssertScrap(part, ids.ToDictionary(id => id, id => Units(id) - before[id]), 2);
    }

    [Test]
    public void RecyclingAStoredInstallation_ReturnsItsMassAsScrap()
    {
        var installation = Recyclable(ShipRefitJob.IsColonyInstallation);
        Assert.That(Storage.AddCargoByUnit(installation, 1), Is.EqualTo(1));
        var ids = Raw(installation).Keys.Append(ScrapRecycling.ScrapId).ToList();
        var before = Snapshot(ids);

        var result = Send(_colony, new RecycleComponentCommand(_colony.Id, installation.UniqueID, 1));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        var candidates = new GameProjector(_game).ProjectEntity(_colony, _faction.Id).GetView<IndustryView>()!;
        Assert.That(candidates.ProductionLines.SelectMany(l => l.Jobs).Single().Recycle!.Kind, Is.EqualTo("Component"));
        RunUntil(() => !Recycling.JobsOf(_colony).Any());

        AssertScrap(installation, ids.ToDictionary(id => id, id => Units(id) - before[id]), 1);
    }

    [Test]
    public void Refusals()
    {
        var ship = NewShip();
        string factory = Industry.ProductionLines.First(l => !IndustryTools.IsShipyardLine(l.Value)).Key;
        var part = Recyclable(ShipRefitJob.IsShipPart);

        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id, factory)).RejectionReason, Is.EqualTo(Recycling.NoShipyard));
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, 987_654)).Accepted, Is.False, "unknown ship");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRangeDv_mps = 0;
        Storage.TransferRangeDv_mps = 0;
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).RejectionReason, Is.EqualTo(Recycling.OutOfRange));
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB2.TransferRangeDv_mps = 1e12;
        Storage.TransferRangeDv_mps = 1e12;
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).Accepted, Is.True);
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).RejectionReason, Is.EqualTo(Recycling.AlreadyQueued));
        var job = Recycling.JobsOf(_colony).Single();
        Assert.That(Send(_colony, new EditIndustryJobCommand(_colony.Id, job.LineId, job.Job.JobID, 2, false)).Accepted, Is.False, "not editable");

        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 1)).RejectionReason, Is.EqualTo(Recycling.NotInWarehouse));
        Assert.That(Storage.AddCargoByUnit(part, 1), Is.EqualTo(1));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 2)).RejectionReason, Is.EqualTo(Recycling.NotInWarehouse));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 0)).RejectionReason, Is.EqualTo(Recycling.NothingToRecycle));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 1, _yardLine)).RejectionReason, Is.EqualTo(Recycling.NotThisLine));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, "no-such-part", 1)).RejectionReason, Is.EqualTo(Recycling.UnknownDesign));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 1)).Accepted, Is.True);
    }

    ComponentInstance InstalledPart(Entity ship)
        => (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.First(c => ShipRefitJob.IsShipPart(c.Design));

    CommandResult QueueRefit(Entity ship)
        => Send(_colony, new QueueShipRefitCommand(_colony.Id, _yardLine, ship.Id, new[] { InstalledPart(ship).ID }, Array.Empty<int>(), null));

    [Test]
    public void ARefit_IsRefused_OnAShipQueuedForRecycling()
    {
        var ship = NewShip();
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).Accepted, Is.True);
        Assert.That(QueueRefit(ship).RejectionReason, Is.EqualTo(Recycling.QueuedForRecycling));
        Assert.That(ShipRefitJob.TryFind(ship, out _, out _), Is.False);
        Assert.That(ShipRefitJob.Rejection(_colony, _yardLine, ship, new[] { InstalledPart(ship) }, Array.Empty<ComponentInstance>()),
            Is.EqualTo(Recycling.QueuedForRecycling), "the order's own check refuses it too");
    }

    [Test]
    public void Recycling_IsRefused_OnAShipInRefit()
    {
        var ship = NewShip();
        var refit = QueueRefit(ship);
        Assert.That(refit.Accepted, Is.True, refit.RejectionReason);
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).RejectionReason, Is.EqualTo(Recycling.InRefit));
        Assert.That(Recycling.TryFindShip(ship, out _, out _), Is.False);
    }

    [Test]
    public void QueueingAShipForRecycling_CancelsItsPlottedOrders_AndItTakesNoNewOnes()
    {
        var ship = NewShip();
        // A move plotted but not yet begun (the player's plot runs its first burn at once, which already takes the
        // ship out of transfer range: the case this guards against). Built with the planner, queued as a plot is.
        if (!_colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var planet = colonyColonyInfoDB.PlanetEntity;
        List<EntityAction> actions = new();
        Assert.That(planet.Manager!.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
            .Any(b => b.Id != planet.Id && Pulsar4X.Movement.MovePlanner.TryBuildMoveActions(ship, b, out actions, out _) && actions.Count > 0), Is.True);
        foreach (var action in actions)
        {
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            actionQueueDB.Enqueue(action);
        }
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(shipActionQueueDB.ActionList.Count, Is.GreaterThan(0), "the ship has a plotted move");

        var recycle = Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id));
        Assert.That(recycle.Accepted, Is.True, recycle.RejectionReason);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB2.ActionList.Count, Is.EqualTo(0), "the plotted move is cancelled");
        Assert.That(new CommandTranslator(_game).Translate(_faction, ship, new ChangeAltitudeCommand(ship.Id, 5e7)).RejectionReason,
            Is.EqualTo(Recycling.QueuedForRecycling), "and it takes no new one");
        if (ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.GivenGoal != null)
            Assert.That(goals.GivenGoal.PlayerCancelled || goals.GivenGoal.Status is GameEngine.Engine.Orders.GoalStatus.Completed or GameEngine.Engine.Orders.GoalStatus.Failed, Is.True);
    }

    [Test]
    public void AComponentThatLeavesTheWarehouse_WaitsWithAReason()
    {
        var part = Recyclable(ShipRefitJob.IsShipPart);
        Assert.That(Storage.AddCargoByUnit(part, 1), Is.EqualTo(1));
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 1)).Accepted, Is.True);
        Assert.That(Storage.RemoveCargoByUnit(part, 1), Is.EqualTo(1));
        new IndustryProcessor().ProcessEntity(_colony, 0);
        var job = Recycling.JobsOf(_colony).Single().Job;
        Assert.That(job.WaitReason, Is.EqualTo(Recycling.WaitingFor + part.Name));
        Assert.That(job.ProductionPointsLeft, Is.EqualTo(job.ProductionPointsCost), "no points spent");
    }

    [Test]
    public void RecycleJobs_SurviveSaveAndLoad_AndFinishAfterwards()
    {
        var ship = NewShip();
        var part = Recyclable(ShipRefitJob.IsShipPart);
        Assert.That(Storage.AddCargoByUnit(part, 1), Is.EqualTo(1));
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).Accepted, Is.True);
        Assert.That(Send(_colony, new RecycleComponentCommand(_colony.Id, part.UniqueID, 1)).Accepted, Is.True);
        var returns = Recycling.JobsOf(_colony).Single(j => j.Job.Recycle!.Kind == RecycleKind.Component).Job.Recycle!.Returns;

        string json = Game.Save(_game);
        var loaded = Game.Load(json);

        var colony = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<IndustryAbilityDB>()).Single(e => e.Id == _colony.Id);
        var jobs = Recycling.JobsOf(colony).Select(j => j.Job).ToList();
        Assert.That(jobs, Has.Count.EqualTo(2));
        var shipJob = jobs.Single(j => j.Recycle!.Kind == RecycleKind.Ship);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That((shipJob.Recycle!.ShipEntityId, shipJob.Recycle.DesignId), Is.EqualTo((ship.Id, shipInfoDB.Design.UniqueID)));
        var partJob = jobs.Single(j => j.Recycle!.Kind == RecycleKind.Component);
        Assert.That(partJob.Recycle!.DesignId, Is.EqualTo(part.UniqueID));
        Assert.That(partJob.Recycle.Returns, Is.EqualTo(returns));

        for (int day = 0; day < 400 && Recycling.JobsOf(colony).Any(); day++)
            new IndustryProcessor().ProcessEntity(colony, 0);
        Assert.That(Recycling.JobsOf(colony), Is.Empty, "both finish after the load");
        Assert.That(colony.Manager!.TryGetEntityById(ship.Id, out var gone) && gone.IsValid, Is.False, "the ship is gone");
    }

    [Test]
    public void AFleetHoldingAShipQueuedForRecycling_RefusesFleetOrders_ButNotHousekeeping()
    {
        var ship = NewShip();
        var fleet = Pulsar4X.Fleets.FleetFactory.Create(ship.Manager!, _faction.Id, "Scrap Flotilla");
        if (!fleet.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB));
        fleetDB.AddChild(ship);
        if (!_colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        Assert.That(Send(_colony, new RecycleShipCommand(_colony.Id, ship.Id)).Accepted, Is.True);

        var move = Send(fleet, new MoveToBodyCommand(fleet.Id, body.Id));
        Assert.That(move.Accepted, Is.False);
        Assert.That(move.RejectionReason, Is.EqualTo("Old Hull: " + Recycling.QueuedForRecycling));
        Assert.That(Send(fleet, new RenameCommand(fleet.Id, "Breakers")).Accepted, Is.True, "housekeeping still works");
    }
}
