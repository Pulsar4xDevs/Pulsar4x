using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Saving and loading a game in the middle of a fight (the Sol Flashpoint fight at Ceres): the ships that have opened
/// fire carry <see cref="GenericFiringWeaponsDB"/> and <see cref="OrbitUpdateCombatDB"/>, the save must load, the firing
/// blob must point at the ship's live weapon and fire control states, the loaded fight must carry on ticking with the
/// launchers still firing, and the loaded game must save again.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CombatSaveLoadTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";

    sealed class CountingSink : IMissileImpactSink
    {
        readonly IMissileImpactSink _inner;
        public int Detonations;
        public CountingSink(Game game) { _inner = new DamageMissileImpactSink(game); }
        public void OnMissileDetonation(MissileDetonationResult result)
        {
            Detonations++;
            _inner.OnMissileDetonation(result);
        }
    }

    static NewGameResult NewFight()
    {
        var created = GameSetup.NewFromScenario("Data", Unn, 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        // Point defence shoots most of the missiles down; these tests want missiles that get through.
        foreach (var ship in created.System.GetAllEntitiesWithDataBlob<PointDefenceDB>())
            PointDefenceProcessor.SetMode(ship, PointDefenceMode.Off);
        return created;
    }

    static void Step(Game game, DateTime to)
    {
        game.TimePulse.TimeStep(to);
        if (game.TimePulse.LastFault != null)
            Assert.Fail(game.TimePulse.LastFault.ExceptionText);
    }

    /// <summary>Missiles left in the magazines of the ships that are firing.</summary>
    static long MissileStock(StarSystem system)
    {
        long total = 0;
        foreach (var db in system.GetAllDataBlobsOfType<GenericFiringWeaponsDB>())
        {
            var ship = db.OwningEntity!;
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) continue;
            var seen = new HashSet<int>();
            for (int i = 0; i < db.WpnIDs.Length; i++)
            {
                if (!db.WeaponStates[i].TryGetOrdnance(out var od) || !seen.Add(od.ID)) continue;
                if (cargo.TypeStores.TryGetValue(od.CargoTypeID, out var store) && store.CurrentStoreInUnits.TryGetValue(od.ID, out var n))
                    total += n;
            }
        }
        return total;
    }

    sealed record FightState(int Ships, int FiringShips, int CombatMarkers, int MissilesInFlight, long MissileStock, int Detonations);

    static FightState Snapshot(StarSystem system, CountingSink sink) => new(
        system.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>().Count,
        system.GetAllDataBlobsOfType<GenericFiringWeaponsDB>().Count,
        system.GetAllDataBlobsOfType<OrbitUpdateCombatDB>().Count,
        system.GetAllDataBlobsOfType<MissileGuidanceDB>().Count,
        MissileStock(system),
        sink.Detonations);

    /// <summary>Every firing entry points at the ship's own live weapon state, its fire control, and its firing instructions.</summary>
    static int CheckBound(StarSystem system)
    {
        int entries = 0, launchers = 0;
        foreach (var db in system.GetAllDataBlobsOfType<GenericFiringWeaponsDB>())
        {
            var ship = db.OwningEntity!;
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var comps = componentInstancesDB.AllComponents;
            Assert.That(db.WpnIDs.Length, Is.GreaterThan(0), $"{ship.DebuggerDisplay}: firing blob has weapons");
            for (int i = 0; i < db.WpnIDs.Length; i++)
            {
                Assert.That(comps.ContainsKey(db.WpnIDs[i]), Is.True, $"{ship.DebuggerDisplay}: weapon {db.WpnIDs[i]} is on the ship");
                var live = comps[db.WpnIDs[i]].GetAbilityState<WeaponState>();
                Assert.That(db.WeaponStates[i], Is.SameAs(live), $"{ship.DebuggerDisplay}: weapon {i} state is the live one");
                Assert.That(db.FireInstructions[i], Is.SameAs(live.FireWeaponInstructions), $"{ship.DebuggerDisplay}: weapon {i} firing instructions are the live ones");
                Assert.That(db.FireControlStates[i], Is.SameAs(live.ParentState), $"{ship.DebuggerDisplay}: weapon {i} fire control is the live one");
                if (db.WeaponStates[i].TryGetOrdnance(out var ordnance))
                {
                    launchers++;
                    Assert.That(ordnance.CargoTypeID, Is.EqualTo("ordnance-storage"), $"{ship.DebuggerDisplay}: launcher {i} ordnance keeps its cargo type");
                    Assert.That(ordnance.WetMass, Is.GreaterThan(0), $"{ship.DebuggerDisplay}: launcher {i} ordnance keeps its mass");
                    Assert.That(ordnance.UniqueID, Is.Not.Empty, $"{ship.DebuggerDisplay}: launcher {i} ordnance keeps its id");
                }
                entries++;
            }
        }
        Assert.That(launchers, Is.GreaterThan(0), "some firing weapons are missile launchers");
        return entries;
    }

    /// <summary>Saves at <paramref name="saveAt"/> s, loads, and runs the loaded fight on to <paramref name="endAt"/> s.</summary>
    static void SaveLoadAndCarryOn(int saveAt, int endAt, bool launchersStillFiring)
    {
        var created = NewFight();
        var sink = new CountingSink(created.Game);
        MissileImpactSinks.Register(created.Game, sink);
        var start = created.Game.TimePulse.GameGlobalDateTime;
        for (int s = 1; s <= saveAt; s++)
            Step(created.Game, start.AddSeconds(s));
        var beforeSave = Snapshot(created.System, sink);
        Assert.That(beforeSave.FiringShips, Is.GreaterThan(0), "ships are firing when the game is saved");
        Assert.That(beforeSave.CombatMarkers, Is.GreaterThan(0), "ships carry the combat marker when the game is saved");
        Assert.That(beforeSave.MissilesInFlight, Is.GreaterThan(0), "missiles are in flight when the game is saved");
        int boundBefore = CheckBound(created.System);

        string json = Game.Save(created.Game);
        var loaded = Game.Load(json);
        loaded.Settings.EnforceSingleThread = true;
        var loadedSystem = loaded.Systems.Single(s => s.ID == created.System.ID);
        loadedSystem.IncrementExternalObserver(true);
        var loadedSink = new CountingSink(loaded) { Detonations = sink.Detonations };
        MissileImpactSinks.Register(loaded, loadedSink);

        Assert.That(loaded.TimePulse.GameGlobalDateTime, Is.EqualTo(start.AddSeconds(saveAt)), "loaded at the saved time");
        var afterLoad = Snapshot(loadedSystem, loadedSink);
        Assert.That(afterLoad, Is.EqualTo(beforeSave), "the fight is as it was saved");
        int boundAfter = CheckBound(loadedSystem);
        Assert.That(boundAfter, Is.EqualTo(boundBefore), "every firing weapon entry survives the load");

        // A loaded fight with missiles under thrust must save again.
        Assert.That(Game.Load(Game.Save(loaded)), Is.Not.Null, "the loaded fight can be saved and loaded again");

        // The last second a ship was still firing in the loaded fight.
        int lastFiring = 0;
        for (int s = saveAt + 1; s <= endAt; s++)
        {
            Step(loaded, start.AddSeconds(s));
            if (loadedSystem.GetAllDataBlobsOfType<GenericFiringWeaponsDB>().Count > 0)
                lastFiring = s;
        }
        var loadedEnd = Snapshot(loadedSystem, loadedSink);

        TestContext.Out.WriteLine($"saved at {saveAt} s: {beforeSave}");
        TestContext.Out.WriteLine($"end ({endAt} s): loaded {loadedEnd}; missiles fired after load {afterLoad.MissileStock - loadedEnd.MissileStock}; detonations after load {loadedEnd.Detonations - beforeSave.Detonations}; last firing at {lastFiring} s");

        if (launchersStillFiring)
            Assert.That(loadedEnd.MissileStock, Is.LessThan(afterLoad.MissileStock), "launchers keep firing missiles after the load");
        Assert.That(loadedEnd.Detonations, Is.GreaterThan(beforeSave.Detonations), "missiles in flight carry on and detonate after the load");
        // Not "still firing at the end": since the strict list order layout (e584cd857) the fight is shorter, and by 10 s every
        // magazine is empty (all 70 missiles left at 2 s are fired after the load).
        Assert.That(lastFiring, Is.GreaterThan(saveAt), "ships are still firing after the load");
    }

    /// <summary>Saved at 2 s, while launchers are still launching and missiles are in flight.</summary>
    [Test, Timeout(600_000)]
    public void MidCombatSave_WhileMissilesLaunch_Loads_AndTheFightCarriesOn()
    {
        SaveLoadAndCarryOn(2, 30, launchersStillFiring: true);
    }

    /// <summary>Saved at 8 s, with missiles in flight and the launchers' magazines empty.</summary>
    [Test, Timeout(600_000)]
    public void MidCombatSave_WithMissilesInFlight_Loads_AndTheFightCarriesOn()
    {
        SaveLoadAndCarryOn(8, 30, launchersStillFiring: false);
    }
}
