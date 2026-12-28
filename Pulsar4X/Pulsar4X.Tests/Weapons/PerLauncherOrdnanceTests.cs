using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The missile a launcher holds is per launcher (<see cref="WeaponState.AssignedOrdnance"/>), not on the shared
    /// design attribute: two launchers of one design, on one ship or on two, can hold different missiles.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class PerLauncherOrdnanceTests
    {
        sealed record Rig(OrdnanceTestKit Kit, ComponentDesign LauncherDesign, OrdnanceDesign Dart, OrdnanceDesign Lance,
            Entity First, Entity Second, Entity Target);

        /// <summary>Two ships of a design with two launchers and an ordnance hold, each holding three Darts and three Lances.</summary>
        static Rig MakeRig()
        {
            var kit = OrdnanceTestKit.Quickstart();
            kit.Info.Data.Unlock("missile-launcher");
            kit.Info.Data.Unlock("ordnance-cargo-hold");
            var dart = kit.Missile("dart", 20, (kit.Srb(), 1), (kit.Explosive(), 1));
            var lance = kit.Missile("lance", 40, (kit.Srb(), 1), (kit.Explosive(), 1));
            var launcherDesign = kit.Part("missile-launcher", d =>
            {
                double calibre = Math.Max(dart.BodyDiameter_m, lance.BodyDiameter_m);
                double length = Math.Max(dart.BodyLength_m, lance.BodyLength_m);
                d.ComponentDesignProperties["Max Calibre"].SetValueFromInput(Math.Ceiling(calibre * 1000) + 1);
                d.ComponentDesignProperties["Max Length"].SetValueFromInput(Math.Ceiling(length) + 1);
                d.ComponentDesignProperties["Launch Velocity"].SetValueFromInput(20);
            });
            var parts = kit.ShipDesign.Components.ToList();
            parts.Add((launcherDesign, 2));
            parts.Add((kit.Part("ordnance-cargo-hold", _ => { }), 1));
            var design = new ShipDesign(kit.Info, "Two Tubes", parts, kit.ShipDesign.Armor, "two-tubes-" + Guid.NewGuid().ToString("N"));
            var first = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "First");
            var second = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Second");
            foreach (var ship in new[] { first, second })
            {
                CargoTransferProcessor.AddStartingCount(ship, dart, 3);
                CargoTransferProcessor.AddStartingCount(ship, lance, 3);
            }
            return new Rig(kit, launcherDesign, dart, lance, first, second, kit.Ship(kit.Enemy(), "Target"));
        }

        static List<WeaponState> Tubes(Entity ship, ComponentDesign launcherDesign) =>
            (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values
                .Where(c => c.Design.UniqueID == launcherDesign.UniqueID)
                .OrderBy(c => c.UniqueID)
                .Select(c => c.GetAbilityState<WeaponState>())
                .ToList();

        static long Stored(Entity ship, OrdnanceDesign design) => (ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(design, false);

        [Test]
        public void TwoLaunchersOfOneDesign_OnOneShipAndOnTwo_HoldDifferentMissiles_AndEachFiresItsOwn()
        {
            var rig = MakeRig();
            var first = Tubes(rig.First, rig.LauncherDesign);
            var second = Tubes(rig.Second, rig.LauncherDesign);
            Assume.That(first.Count, Is.EqualTo(2));
            Assume.That(second.Count, Is.EqualTo(2));
            Assert.That(first[0].FireWeaponInstructions, Is.SameAs(first[1].FireWeaponInstructions), "both tubes share the design's attribute");

            Assert.That(first[0].AssignOrdnance(rig.Dart), Is.True);
            Assert.That(first[1].AssignOrdnance(rig.Lance), Is.True);
            Assert.That(second[0].AssignOrdnance(rig.Lance), Is.True);
            Assert.That(second[1].TryGetOrdnance(out _), Is.False, "loading the other ship's tubes leaves this one empty");

            Assert.That(first[0].AssignedOrdnance, Is.SameAs(rig.Dart), "loading the second tube leaves the first as it was");
            Assert.That(first[1].AssignedOrdnance, Is.SameAs(rig.Lance));
            Assert.That(second[0].AssignedOrdnance, Is.SameAs(rig.Lance));

            var atb = rig.LauncherDesign.GetAttribute<MissileLauncherAtb>();
            atb.FireWeapon(rig.First, rig.Target, 1, first[0]);
            Assert.That(Stored(rig.First, rig.Dart), Is.EqualTo(2), "the Dart tube fires a Dart");
            Assert.That(Stored(rig.First, rig.Lance), Is.EqualTo(3));

            atb.FireWeapon(rig.First, rig.Target, 1, first[1]);
            Assert.That(Stored(rig.First, rig.Dart), Is.EqualTo(2));
            Assert.That(Stored(rig.First, rig.Lance), Is.EqualTo(2), "the Lance tube fires a Lance");

            atb.FireWeapon(rig.Second, rig.Target, 1, second[0]);
            atb.FireWeapon(rig.Second, rig.Target, 1, second[1]);
            Assert.That(Stored(rig.Second, rig.Lance), Is.EqualTo(2), "the second ship's loaded tube fires a Lance");
            Assert.That(Stored(rig.Second, rig.Dart), Is.EqualTo(3), "its empty tube fires nothing");
        }

        [Test]
        public void SaveAndLoad_KeepsEachLaunchersMissile()
        {
            var rig = MakeRig();
            var first = Tubes(rig.First, rig.LauncherDesign);
            var second = Tubes(rig.Second, rig.LauncherDesign);
            Assert.That(first[0].AssignOrdnance(rig.Dart), Is.True);
            Assert.That(first[1].AssignOrdnance(rig.Lance), Is.True);
            Assert.That(second[0].AssignOrdnance(rig.Lance), Is.True);

            var loaded = Game.Load(Game.Save(rig.Kit.Game));
            Entity Find(Entity ship) => loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ComponentInstancesDB>()).Single(e => e.Id == ship.Id);
            var loadedFirst = Tubes(Find(rig.First), rig.LauncherDesign);
            var loadedSecond = Tubes(Find(rig.Second), rig.LauncherDesign);

            string? Loaded(WeaponState state) => state.TryGetOrdnance(out var od) ? od.UniqueID : null;
            Assert.That(loadedFirst.Select(Loaded), Is.EqualTo(new[] { rig.Dart.UniqueID, rig.Lance.UniqueID }));
            Assert.That(loadedSecond.Select(Loaded), Is.EqualTo(new string?[] { rig.Lance.UniqueID, null }));

            // The loaded tubes hold the loaded game's designs, so a launch draws from the loaded ship's hold.
            if (!loaded.GlobalManager.GetGlobalEntityById(rig.Kit.Faction.Id).TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(loadedFirst[0].AssignedOrdnance, Is.SameAs(info.MissileDesigns[rig.Dart.UniqueID]));
            Assert.That(loadedFirst[1].AssignedOrdnance, Is.SameAs(info.MissileDesigns[rig.Lance.UniqueID]));
        }
    }
}
