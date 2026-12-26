using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// The missile launcher rework: drive techs, the Drive Type / Launch Velocity template, calibre and length as the only
/// fit limits, the launch speed a missile really gets, and the scenarios' launchers still loading their missiles.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MissileLauncherReworkTests
{
    // ---- techs ----

    [Test]
    public void TheThreeDriveTechs_LoadWithTheirFormulas_AndPrerequisites()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);

        var air = store.Techs["tech-compressed-air"];
        Assert.That(air.Category, Is.EqualTo("tech-category-missiles-kinetic-weapons"));
        Assert.That(air.MaxLevel, Is.EqualTo(8));
        Assert.That(air.CostFormula, Is.EqualTo("(1 + [Level]) * 400"));
        Assert.That(air.DataFormula, Is.EqualTo("0.25 + [Level] * 0.15"));

        var coil = store.Techs["tech-coil-launchers"];
        Assert.That(coil.Category, Is.EqualTo("tech-category-missiles-kinetic-weapons"));
        Assert.That(coil.MaxLevel, Is.EqualTo(10));
        var rail = store.Techs["tech-rail-launchers"];
        Assert.That(rail.Category, Is.EqualTo("tech-category-missiles-kinetic-weapons"));
        Assert.That(rail.MaxLevel, Is.EqualTo(10));

        Assert.That(store.Techs["tech-capacitors"].Unlocks[2], Does.Contain("tech-coil-launchers"), "Capacitors 2 opens Coil");
        Assert.That(coil.Unlocks[3], Does.Contain("tech-rail-launchers"), "Coil 3 opens Rail");
    }

    [Test]
    public void TheDriveTechData_RunsFromItsWrittenEnds()
    {
        var kit = OrdnanceTestKit.Bare();
        double At(string id, int level)
        {
            var data = kit.Info.Data;
            data.Unlock(id);
            while (data.Techs[id].Level < level)
                data.IncrementTechLevel(id);
            return Convert.ToDouble(data.Techs[id].TechDataFormula());
        }
        Assert.That(At("tech-compressed-air", 1), Is.EqualTo(0.40).Within(1e-9));
        Assert.That(At("tech-coil-launchers", 1), Is.EqualTo(2.7).Within(1e-9));
        Assert.That(At("tech-rail-launchers", 1), Is.EqualTo(10.5).Within(1e-9));
        Assert.That(At("tech-compressed-air", 8), Is.EqualTo(1.45).Within(1e-9));
        Assert.That(At("tech-coil-launchers", 10), Is.EqualTo(9.0).Within(1e-9));
        Assert.That(At("tech-rail-launchers", 10), Is.EqualTo(33.0).Within(1e-9));
    }

    // ---- the template ----

    sealed class TemplateRig
    {
        readonly OrdnanceTestKit _kit = OrdnanceTestKit.Bare();
        FactionDataStore Data => _kit.Info.Data;

        public TemplateRig() => Data.Unlock("missile-launcher");

        public void SetLevel(string id, int level)
        {
            Data.Unlock(id);
            while (Data.Techs[id].Level < level)
                Data.IncrementTechLevel(id);
        }

        public ComponentDesigner Designer(LauncherDriveTypes drive, double calibre, double length, double? velocity = null)
        {
            if (!_kit.Faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = new ComponentDesigner(Data.ComponentTemplates["missile-launcher"], Data, factionTechDB);
            designer.ComponentDesignProperties["Drive Type"].SetValueFromInput((int)drive, clampToTrack: false);
            designer.ComponentDesignProperties["Max Calibre"].SetValueFromInput(calibre);
            designer.ComponentDesignProperties["Max Length"].SetValueFromInput(length);
            if (velocity != null)
                designer.ComponentDesignProperties["Launch Velocity"].SetValueFromInput(velocity.Value);
            designer.EvalAll();
            return designer;
        }
    }

    static double P(ComponentDesigner d, string name) => d.ComponentDesignProperties[name].Value;

    static TemplateRig RigAt(int air, int coil, int rail)
    {
        var rig = new TemplateRig();
        rig.SetLevel("tech-compressed-air", air);
        rig.SetLevel("tech-coil-launchers", coil);
        rig.SetLevel("tech-rail-launchers", rail);
        return rig;
    }

    [Test]
    public void EveryDriveType_EvaluatesAcrossTheCalibreAndLengthRange_AndCostsRiseWithLaunchVelocity()
    {
        var rig = RigAt(1, 1, 1);
        foreach (var drive in new[] { LauncherDriveTypes.CompressedAir, LauncherDriveTypes.Coil, LauncherDriveTypes.Rail })
        foreach (double calibre in new[] { 10.0, 250, 2500 })
        foreach (double length in new[] { 1.0, 10, 100 })
        {
            string at = $"{drive} {calibre} mm {length} m";
            double limit = P(rig.Designer(drive, calibre, length), "Velocity Limit");
            Assert.That(double.IsFinite(limit) && limit > 1, Is.True, at + " velocity limit " + limit);

            ComponentDesigner? previous = null;
            foreach (double fraction in new[] { 0.1, 0.5, 1.0 })
            {
                var d = rig.Designer(drive, calibre, length, Math.Max(1, Math.Floor(limit * fraction)));
                foreach (var name in new[] { "Launch Force", "Kick Energy", "Shot Energy", "Drive Mass", "Recharge Power", "Reload Time", "Tube Mass" })
                    Assert.That(double.IsFinite(P(d, name)) && P(d, name) > 0, Is.True, $"{at} {name} {P(d, name)}");
                Assert.That(d.MassValue, Is.GreaterThan(0), at);
                Assert.That(d.VolumeM3Value, Is.GreaterThan(0), at);
                var atb = d.GetAttribute<MissileLauncherAtb>();
                Assert.That(atb.DriveType, Is.EqualTo(drive), at);
                Assert.That(atb.LaunchVelocity, Is.EqualTo(P(d, "Launch Velocity")).Within(1e-9), at);
                Assert.That(atb.MaxCalibre, Is.EqualTo(calibre), at);
                Assert.That(atb.MaxLength, Is.EqualTo(length), at);
                Assert.That(d.GetAttribute<GenericWeaponAtb>().InternalMagSize, Is.EqualTo((int)Math.Ceiling(P(d, "Reload Time"))), at);
                if (previous != null && P(d, "Launch Velocity") > P(previous, "Launch Velocity"))
                {
                    Assert.That(P(d, "Kick Energy"), Is.GreaterThan(P(previous, "Kick Energy")), at);
                    Assert.That(P(d, "Drive Mass"), Is.GreaterThan(P(previous, "Drive Mass")), at);
                    Assert.That(P(d, "Recharge Power"), Is.GreaterThan(P(previous, "Recharge Power")), at);
                    Assert.That(d.MassValue, Is.GreaterThanOrEqualTo(previous.MassValue), at);
                }
                previous = d;
            }
        }
    }

    [Test]
    public void TheStructuralLimit_InTheTemplate_IsTheEngines()
    {
        var d = RigAt(1, 0, 0).Designer(LauncherDriveTypes.CompressedAir, 250, 1);
        Assert.That(P(d, "Structural Limit"), Is.EqualTo(MissileLauncherAtb.StructuralLimit_ms2));
    }

    [Test]
    public void TheVelocityLimit_RisesWithTech_AndRailBeatsCoilBeatsCompressedAir()
    {
        // 1 m calibre, 4 m tube: the reference missile fills the tube and the drive, not the structure, sets the limit.
        double Limit(int air, int coil, int rail, LauncherDriveTypes drive)
            => P(RigAt(air, coil, rail).Designer(drive, 1000, 4), "Velocity Limit");

        double air1 = Limit(1, 1, 1, LauncherDriveTypes.CompressedAir), air8 = Limit(8, 1, 1, LauncherDriveTypes.CompressedAir);
        double coil1 = Limit(1, 1, 1, LauncherDriveTypes.Coil), coil10 = Limit(1, 10, 1, LauncherDriveTypes.Coil);
        double rail1 = Limit(1, 1, 1, LauncherDriveTypes.Rail), rail10 = Limit(1, 1, 10, LauncherDriveTypes.Rail);
        TestContext.Out.WriteLine($"air {air1:F0}-{air8:F0}, coil {coil1:F0}-{coil10:F0}, rail {rail1:F0}-{rail10:F0} m/s");

        Assert.That(air8, Is.GreaterThan(air1));
        Assert.That(coil10, Is.GreaterThan(coil1));
        Assert.That(rail10, Is.GreaterThan(rail1));
        Assert.That(rail1, Is.GreaterThan(coil1));
        Assert.That(coil1, Is.GreaterThan(air1));
        Assert.That(air1, Is.InRange(20, 30));
        Assert.That(coil1, Is.InRange(55, 70));
        Assert.That(rail1, Is.InRange(110, 130));
        // A longer tube pushes for longer.
        Assert.That(P(RigAt(1, 1, 1).Designer(LauncherDriveTypes.Rail, 250, 10), "Velocity Limit"), Is.GreaterThan(rail1 * 2));
    }

    [Test]
    public void TheDriveTypeDropdown_OffersOnlyResearchedDrives()
    {
        int Options(int coil, int rail)
        {
            var d = RigAt(1, coil, rail).Designer(LauncherDriveTypes.CompressedAir, 250, 1);
            var property = d.ComponentDesignProperties["Drive Type"];
            property.SetMax();
            return (int)property.MaxValue;
        }
        Assert.That(Options(0, 0), Is.EqualTo(1), "Compressed Air");
        Assert.That(Options(1, 0), Is.EqualTo(2), "and Coil");
        Assert.That(Options(3, 1), Is.EqualTo(3), "and Rail");
    }

    // ---- fit and launch speed ----

    static (OrdnanceTestKit kit, OrdnanceDesign missile) KitMissile(OrdnanceTestKit? kit = null, double fuel = 2)
    {
        kit ??= OrdnanceTestKit.Bare();
        var missile = kit.Missile("fit-" + Guid.NewGuid().ToString("N"), fuel, (kit.Srb(), 1), (kit.Explosive(), 1));
        return (kit, missile);
    }

    [Test]
    public void CanLoadOrdnance_ChecksCalibreAndLength_AndNotMass()
    {
        var (kit, missile) = KitMissile();
        double cal = missile.BodyDiameter_m * 1000, len = missile.BodyLength_m;
        Assert.That(cal, Is.GreaterThan(0));
        Assert.That(len, Is.EqualTo(missile.Body.Length_m).Within(1e-12), "its sections end to end");

        Assert.That(new MissileLauncherAtb(30, 0, cal * 1.01, len * 1.01, 1000, 20).CanLoadOrdnance(missile), Is.True);
        Assert.That(new MissileLauncherAtb(30, 0, cal, len, 1000, 20).CanLoadOrdnance(missile), Is.True, "exactly the tube");
        Assert.That(new MissileLauncherAtb(30, 0, cal * 0.99, len * 1.01, 1000, 20).CanLoadOrdnance(missile), Is.False, "too wide");
        Assert.That(new MissileLauncherAtb(30, 0, cal * 1.01, len * 0.99, 1000, 20).CanLoadOrdnance(missile), Is.False, "too long");
        Assert.That(new MissileLauncherAtb().CanLoadOrdnance(missile), Is.True, "a launcher from before the rework has no limits");

        // Far more fuel: much heavier and longer (the tank fills the calibre), no wider. Mass is still no limit.
        var (_, heavy) = KitMissile(kit, 500);
        Assert.That(heavy.WetMass, Is.GreaterThan(missile.WetMass * 5));
        Assert.That(heavy.BodyDiameter_m, Is.EqualTo(missile.BodyDiameter_m));
        Assert.That(heavy.BodyLength_m, Is.GreaterThan(len));
        Assert.That(new MissileLauncherAtb(30, 0, cal * 1.01, len * 1.01, 1000, 20).CanLoadOrdnance(heavy), Is.False, "too long");
        Assert.That(new MissileLauncherAtb(30, 0, cal * 1.01, heavy.BodyLength_m * 1.01, 1, 20).CanLoadOrdnance(heavy), Is.True);
    }

    [Test]
    public void LaunchSpeed_IsTheLaunchVelocity_UntilTheMissileIsTooHeavyForTheDrive()
    {
        var atb = new MissileLauncherAtb(50, 0, 250, 2, 20000, 20);
        Assert.That(atb.LaunchSpeedFor(10), Is.EqualTo(50), "light: the set velocity");
        // 2000 kg: sqrt(2 x 20000 N x 2 m / 2000 kg) = 6.3 m/s.
        Assert.That(atb.LaunchSpeedFor(2000), Is.EqualTo(Math.Sqrt(2 * 20000 * 2 / 2000.0)).Within(1e-9));
        // Very light: held to the structural limit, sqrt(2 x 10000 x 2) = 200 > 50, so still 50.
        Assert.That(atb.LaunchSpeedFor(0.001), Is.EqualTo(50));
        var legacy = new MissileLauncherAtb { LaunchForce = 500 };
        Assert.That(legacy.LaunchSpeedFor(100), Is.EqualTo(5), "a launcher from before the rework: force / mass");
    }

    [Test]
    public void LaunchMissile_GivesTheMissileTheLaunchersRealVelocity_AndAMissileThatDoesNotFitStaysAboard()
    {
        var kit = OrdnanceTestKit.Quickstart();
        kit.Info.Data.Unlock("missile-launcher");
        kit.Info.Data.Unlock("ordnance-cargo-hold");
        var (_, missile) = KitMissile(kit);
        var launcherDesign = kit.Part("missile-launcher", d =>
        {
            d.ComponentDesignProperties["Max Calibre"].SetValueFromInput(Math.Ceiling(missile.BodyDiameter_m * 1000) + 1);
            d.ComponentDesignProperties["Max Length"].SetValueFromInput(Math.Ceiling(missile.BodyLength_m) + 1);
            d.ComponentDesignProperties["Launch Velocity"].SetValueFromInput(20);
        });
        var rack = kit.Part("ordnance-cargo-hold", _ => { });
        var parts = kit.ShipDesign.Components.ToList();
        parts.Add((launcherDesign, 1));
        parts.Add((rack, 1));
        var design = new ShipDesign(kit.Info, "Launch Test", parts, kit.ShipDesign.Armor, "launch-test-" + Guid.NewGuid().ToString("N"));
        var shooter = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Shooter");
        var target = kit.Ship(kit.Enemy(), "Target");
        CargoTransferProcessor.AddStartingCount(shooter, missile, 3);
        if (!shooter.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assume.That(cargo.GetUnitsStored(missile, false), Is.EqualTo(3));

        var atb = launcherDesign.GetAttribute<MissileLauncherAtb>();
        Assert.That(atb.LaunchVelocity, Is.EqualTo(20));
        Assert.That(atb.CanLoadOrdnance(missile), Is.True);
        double expected = atb.LaunchSpeedFor(missile.WetMass);
        Assert.That(expected, Is.EqualTo(20), "a light missile gets the set velocity");

        var at = shooter.Manager!.StarSysDateTime;
        var parentVelocity = MoveMath.GetRelativeFutureVelocity(shooter, at);
        MissileProcessor.LaunchMissile(shooter, target, atb, missile, 1);

        var guidance = shooter.Manager.GetAllDataBlobsOfType<MissileGuidanceDB>().Single(g => g.LaunchedById == shooter.Id);
        if (!guidance.OwningEntity!.TryGetDataBlob<NewtonMoveDB>(out var move)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
        Assert.That((move.CurrentVector_ms - parentVelocity).Length(), Is.EqualTo(expected).Within(1e-6));
        Assert.That(cargo.GetUnitsStored(missile, false), Is.EqualTo(2));

        var narrow = new MissileLauncherAtb(20, 0, missile.BodyDiameter_m * 500, 100, 1000, 20);
        MissileProcessor.LaunchMissile(shooter, target, narrow, missile, 1);
        Assert.That(cargo.GetUnitsStored(missile, false), Is.EqualTo(2), "a missile too wide for the tube is not launched");
        Assert.That(narrow.CanLoadOrdnance(missile), Is.False);
    }

    // ---- scenarios ----

    [Test]
    public void WarpTechStart_FactionsStartWithCompressedAirLevel1_AndItsLauncherDesignsLoad()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var game = kit.Game;
        var owners = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Select(c => c.FactionOwnerID).Distinct().ToList();
        Assert.That(owners, Is.Not.Empty);
        foreach (var id in owners)
        {
            if (!game.Factions[id].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            if (!game.Factions[id].TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = nameDB.DefaultName;
            Assert.That(data.Techs.TryGetValue("tech-compressed-air", out var tech), Is.True, name);
            Assert.That(tech!.Level, Is.EqualTo(1), name);
        }

        // The scenario's launcher design (old "Max Mass" key retired) and a launcher JSON that still sets Max Mass.
        kit.Info.Data.Unlock("missile-launcher");
        var tube = ComponentDesignFromJson.Create(kit.Faction, kit.Info.Data, game.StartingGameData.ComponentDesigns["default-design-missle-tube-500"]);
        var old = ComponentDesignFromJson.Create(kit.Faction, kit.Info.Data, new ComponentDesignBlueprint
        {
            UniqueID = "old-launcher-" + Guid.NewGuid().ToString("N"),
            Name = "Old Launcher",
            TemplateId = "missile-launcher",
            Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = "Max Mass", Value = new JValue(2000) } },
        });
        foreach (var design in new[] { tube, old })
        {
            var atb = design.GetAttribute<MissileLauncherAtb>();
            Assert.That(atb.DriveType, Is.EqualTo(LauncherDriveTypes.CompressedAir), design.Name);
            Assert.That(atb.LaunchVelocity, Is.InRange(20, 30), design.Name);
            Assert.That(atb.MaxCalibre, Is.EqualTo(250), design.Name);
            Assert.That(atb.MaxLength, Is.EqualTo(1), design.Name);
            var (_, missile) = KitMissile(kit);
            Assert.That(atb.CanLoadOrdnance(missile), Is.True, design.Name + " takes a small missile");
        }
    }

    [Test]
    public void ExpanseFlashpoint_EveryLauncherHoldsItsMissile_AndTheSidesHaveCompressedAir()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var game = created.Game;
        int launchers = 0;
        foreach (var side in ExpanseFlashpointStart.Sides)
        {
            var faction = game.Factions.Values.Single(f => f.TryGetDataBlob<NameDB>(out var n) && n.DefaultName == side.Name && f.HasDataBlob<FactionInfoDB>());
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.Data.Techs["tech-compressed-air"].Level, Is.GreaterThanOrEqualTo(1), side.Name);

            foreach (var ship in created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == faction.Id))
            {
                if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                foreach (var part in componentInstancesDB.AllComponents.Values.Where(c => c.Design.HasAttribute<MissileLauncherAtb>()))
            {
                var atb = part.Design.GetAttribute<MissileLauncherAtb>();
                string at = $"{side.Name} {part.Design.Name}";
                Assert.That(atb.LaunchVelocity, Is.GreaterThan(0), at);
                var kind = ExpanseFlashpointStart.Loadouts[part.Design.UniqueID];
                var missile = info.MissileDesigns[ExpanseFlashpointStart.OrdnanceId(side, kind)];
                TestContext.Out.WriteLine($"{at}: {atb.DriveType} {atb.MaxCalibre} mm x {atb.MaxLength} m, {atb.LaunchVelocity:F0} m/s, mass {part.Design.MassPerUnit} kg; {missile.Name} {missile.BodyDiameter_m * 1000:F0} mm x {missile.BodyLength_m:F2} m, {missile.WetMass:F0} kg, leaves at {atb.LaunchSpeedFor(missile.WetMass):F1} m/s");
                Assert.That(atb.CanLoadOrdnance(missile), Is.True, at + " takes its " + missile.Name);
                Assert.That(part.GetAbilityState<WeaponState>().TryGetOrdnance(out var loaded) && loaded == missile, Is.True, at + " is loaded");
                launchers++;
            }
            }
        }
        Assert.That(launchers, Is.GreaterThan(0));
    }
}
