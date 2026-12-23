using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Move To Ellie, the Early Tech doom asteroid (a ≈ 2 AU, e ≈ 0.57, crossing Earth's orbit), with the Newtonian starting ship
/// at Earth. From early 2050 to mid 2051 the cheapest window is a transfer of about 176°, where the patched conic's sphere
/// exit did not settle in five passes for some parking-orbit phases: the planner said "transfer did not converge" and the
/// Orders panel showed no Δv (Jon's save, 2051-03-25).
/// </summary>
[TestFixture]
[NonParallelizable]
public class MoveToEllieNewtonianTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _faction = null!;
    Entity _ship = null!;
    Entity _ellie = null!;

    [SetUp]
    public void StartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), EarlyTech);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: paths,
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.Species.First().Id,
            ColonyId: catalog.Colonies.First().Id,
            SystemId: systems.First().Id,
            BodyId: systems.First().StartingBodies.First().Id,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _faction = result.Value.faction;
        _ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == _faction.Id);
        _ellie = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<DoomsdayAsteroidDB>()).Single();
        Assert.That(_ship.GetSOIParentEntity()!.GetDefaultName(), Is.EqualTo("Earth"));
        if (!_ellie.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Eccentricity, Is.GreaterThan(0.3), "Ellie's orbit is eccentric");
    }

    /// <summary>
    /// Every sample from February to April 2051, at odd hours so the parking orbit's phase varies, plans a transfer and the
    /// Orders preview shows its Δv: finite, more than the escape from Earth alone, and within the tank.
    /// </summary>
    [Test]
    public void EarthToEllie_PlansATransferWithADeltaV_ThroughThe180DegreeWindows()
    {
        var from = new DateTime(2051, 2, 1);
        if (!_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double have = newtonThrustAbilityDB.DeltaV;
        for (int i = 0; i < 60; i++)
        {
            var now = from.AddHours(i * 31.37);
            var option = MovePlanner.Evaluate(_ship, _ellie, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);
            string at = $"{now:yyyy-MM-dd HH:mm}: {option.Reason}";
            Assert.That(option.Feasible, Is.True, at);
            Assert.That(option.Interplanetary, Is.True, at);
            Assert.That(option.DeltaV, Is.InRange(3500, have), at);
            Assert.That(option.Reason, Does.Contain("Transfer to Ellie"), at);

            var preview = MovePlanner.Preview(_ship, _ellie, now);
            Assert.That(preview.Feasible, Is.True, preview.Reason);
            Assert.That(preview.DeltaV, Is.EqualTo(option.DeltaV), at);
            Assert.That(preview.Route.Select(l => l.Kind), Is.EqualTo(new[] { "escape", "cruise", "capture" }), at);
        }
    }

    /// <summary>
    /// The planned trip flies: the ship leaves Earth, cruises, enters Ellie's sphere (128 km for a 5.5 km rock) and is caught
    /// in orbit round her, paying about the Δv the plan quoted plus the mid-course burn.
    /// </summary>
    [Test]
    [Category("Slow")]
    [Timeout(900_000)]
    public void EarthToEllie_MoveToFliesAndCaptures()
    {
        int shipId = _ship.Id;
        int ellieId = _ellie.Id;
        string managerId = _ship.Manager!.ManagerID;
        var plan = MovePlanner.Evaluate(_ship, _ellie, _ship.StarSysDateTime).Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(plan.Feasible, Is.True, plan.Reason);
        if (!_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double before = shipNewtonThrustAbilityDB.DeltaV;
        DateTime arrive = _ship.StarSysDateTime.AddSeconds(plan.EtaSeconds);

        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = ellieId };
        AgentProcessor.AssignGoal(_ship, goal);
        Assert.That(goal.Status, Is.Not.EqualTo(GoalStatus.Failed), goal.Message);

        Entity ship = _ship;
        SoiTransferAction? last = null;
        bool leftEarth = false;
        int maxDays = (int)(plan.EtaSeconds / 86400) + 60;
        for (int day = 0; day < maxDays; day++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(1));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
            Assert.That(_game.Systems.Single(s => s.ManagerID == managerId).TryGetEntityById(shipId, out ship), Is.True);
            var action = ship.TryGetDataBlob<ActionQueueDB>(out var queue)
                ? queue.ActionList.OfType<SoiTransferAction>().SingleOrDefault()
                : null;
            if (action != null)
                last = action;
            if (ship.GetSOIParentEntity()?.GetDefaultName() != "Earth")
                leftEarth = true;
            // The transfer leaves the queue in the step it finishes.
            if (action == null && ship.GetSOIParentEntity()?.Id == ellieId)
                break;
            Assert.That(action, Is.Not.Null, $"day {day}: the transfer left the queue away from Ellie. {Describe(ship, last)}");
            Assert.That(action!.Status, Is.Not.EqualTo(ActionStatus.Failed), $"day {day}: {Describe(ship, action)}");
        }

        Assert.That(leftEarth, Is.True, Describe(ship, last));
        Assert.That(ship.GetSOIParentEntity()?.Id, Is.EqualTo(ellieId), Describe(ship, last));
        Assert.That(ship.TryGetDataBlob<OrbitDB>(out var orbit), Is.True, Describe(ship, last));
        Assert.That(orbit!.Eccentricity, Is.LessThan(1), "bound to Ellie. " + Describe(ship, last));
        if (!_ellie.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(orbit.Periapsis, Is.GreaterThan(massVolumeDB.RadiusInM), "above her surface. " + Describe(ship, last));
        Assert.That(orbit.Apoapsis, Is.LessThan(_ellie.GetSOI_m()), "inside her sphere. " + Describe(ship, last));
        Assert.That(_game.TimePulse.GameGlobalDateTime, Is.LessThan(arrive.AddDays(30)), Describe(ship, last));

        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double spent = before - newtonThrustAbilityDB.DeltaV;
        Assert.That(spent, Is.EqualTo(plan.DeltaV + (last?.CorrectionDeltaV ?? 0)).Within(plan.DeltaV * 0.1),
            $"planned {plan.DeltaV:F0} m/s, correction {last?.CorrectionDeltaV ?? 0:F0} m/s. {Describe(ship, last)}");
    }

    string Describe(Entity ship, SoiTransferAction? action)
    {
        string parent = ship.GetSOIParentEntity()?.GetName(_faction.Id) ?? "none";
        string orbit = ship.TryGetDataBlob<OrbitDB>(out var o) ? $"e {o.Eccentricity:G4} peri {o.Periapsis:G6} apo {o.Apoapsis:G6}" : "no orbit";
        string phase = action == null ? "no action" : action.PhaseText + " " + action.Status + " " + action.Details;
        string log = ship.TryGetDataBlob<ShipLogDB>(out var book) ? string.Join(" | ", book.Entries.Select(e => e.Text)) : "";
        return $"{_game.TimePulse.GameGlobalDateTime:yyyy-MM-dd} {parent} {orbit} {phase} log [{log}]";
    }
}
