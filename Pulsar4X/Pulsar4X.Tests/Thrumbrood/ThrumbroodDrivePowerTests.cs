using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Item 72: Thrumbrood power and drives rework — solar wings sized for the ion drive near 1 AU,
/// stage-9 metamorphosis to a plasma drive, fission-scale harvested reactor organ for deep space,
/// proportional growth, and power throttling in both low-thrust spirals and Newtonian intercepts.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodDrivePowerTests
{
    static void Fuel(Entity creature)
    {
        while (ThrumbroodGrowth.Feed(creature, 1_000) >= 1) { }
    }

    static void MoveToDistanceAU(Entity creature, double au)
    {
        var star = creature.Manager!.GetAllEntitiesWithDataBlob<StarInfoDB>().First();
        var pos = creature.GetDataBlob<PositionDB>();
        pos.SetParent(star);
        pos.RelativePosition = new Vector3(au * UniversalConstants.Units.MetersPerAu, 0, 0);
        if (creature.TryGetDataBlob<EnergyGenAbilityDB>(out var energy))
            EnergyGenHotloopProcessor.RefreshSolar(creature, energy);
    }

    [Test]
    public void Stage2Larva_SproutsSolarWingsAndSmallIonDrive_PoweredNear1AU()
    {
        var s = Build();
        var larva = s.Creature(2);
        var db = Db(larva);

        var ion = db.Organs.Single(o => o.Id == ThrumbroodGrowth.IonDrive);
        var wings = db.Organs.Single(o => o.Id == ThrumbroodGrowth.SolarWings);
        Assert.That(ion.Mass_kg, Is.EqualTo(s.Settings.DriveInitialMass_kg).Within(1e-9));
        Assert.That(wings.Mass_kg, Is.EqualTo(s.Settings.NewOrganMass_kg).Within(1e-9));

        MoveToDistanceAU(larva, 1.0);
        Assert.That(ThrumbroodOrgans.PowerThrottle(larva), Is.EqualTo(1.0).Within(1e-6), "1 AU solar skin + wings power the stage-2 ion drive at 100%");

        MoveToDistanceAU(larva, 3.0);
        Assert.That(ThrumbroodOrgans.PowerThrottle(larva), Is.LessThan(0.25), "wing-fed larva is throttled far from the star");
    }

    [Test]
    public void ProportionalGrowth_KeepsWingsMatchedToIonDrive_AndPlasmaDrive()
    {
        var s = Build();
        var stage8 = s.Creature(8);
        MoveToDistanceAU(stage8, 1.0);
        Assert.That(ThrumbroodOrgans.PowerThrottle(stage8), Is.EqualTo(1.0).Within(1e-6), "stage-8 wing-fed creature keeps 100% throttle near 1 AU");
        double ionMass = Db(stage8).Organs.Single(o => o.Id == ThrumbroodGrowth.IonDrive).Mass_kg;
        double solarMass8 = Db(stage8).Organs.Where(o => o.Id == ThrumbroodGrowth.SolarSkin || o.Id == ThrumbroodGrowth.SolarWings).Sum(o => o.Mass_kg);
        Assert.That(solarMass8 / ionMass, Is.GreaterThanOrEqualTo(25.0), "at least ~28 kg solar per kg ion drive");

        var stage12 = s.Creature(12);
        MoveToDistanceAU(stage12, 1.0);
        Assert.That(ThrumbroodOrgans.PowerThrottle(stage12), Is.EqualTo(1.0).Within(1e-6), "stage-12 wing-fed plasma creature keeps 100% throttle near 1 AU");
        MoveToDistanceAU(stage12, 4.0);
        Assert.That(ThrumbroodOrgans.PowerThrottle(stage12), Is.LessThan(0.3), "wing-fed plasma creature is still slow far from the star");
    }

    [Test]
    public void Stage9_MetamorphosesIonDriveIntoPlasmaDrive_HigherThrustPerKW_HigherBiomassBurn()
    {
        var s = Build();
        var creature = s.Creature(8);
        var ionBefore = Db(creature).Organs.Single(o => o.Id == ThrumbroodGrowth.IonDrive);
        double ionMass = ionBefore.Mass_kg;
        var thrustBefore = creature.GetDataBlob<NewtonThrustAbilityDB>();
        double ionThrustPerKW = thrustBefore.ThrustInNewtons / thrustBefore.PowerDraw_kW;
        double ionBurnPerKg = thrustBefore.FuelBurnRate / ionMass;

        // Grow across stage 9 threshold
        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[8] - Db(creature).GrowthMass_kg);
        Assert.That(Db(creature).Stage, Is.EqualTo(9));
        Assert.That(Db(creature).Organs.Any(o => o.Id == ThrumbroodGrowth.IonDrive), Is.False, "ion-drive is replaced");
        Assert.That(creature.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.Any(c => c.Design.TemplateName == ThrumbroodGrowth.IonDrive), Is.False, "old ion-drive component is uninstalled");

        var plasma = Db(creature).Organs.Single(o => o.Id == ThrumbroodGrowth.PlasmaDrive);
        Assert.That(plasma.Mass_kg, Is.GreaterThanOrEqualTo(ionMass), "living drive mass carried over");
        var part = Part(creature, ThrumbroodGrowth.PlasmaDrive)!;
        var atb = part.Design.GetAttribute<NewtonionThrustAtb>();
        Assert.That(atb.ExhaustVelocity, Is.EqualTo(s.Settings.PlasmaExhaustVelocity_ms).Within(1e-6));

        var thrustAfter = creature.GetDataBlob<NewtonThrustAbilityDB>();
        double plasmaThrustPerKW = thrustAfter.ThrustInNewtons / thrustAfter.PowerDraw_kW;
        double plasmaBurnPerKg = thrustAfter.FuelBurnRate / plasma.Mass_kg;
        Assert.That(plasmaThrustPerKW / ionThrustPerKW, Is.InRange(1.8, 2.5), "plasma gives ~2x thrust per kW");
        Assert.That(plasmaBurnPerKg / ionBurnPerKg, Is.GreaterThan(2.0), "plasma burns >2x biomass per kg");
    }

    [Test]
    public void HarvestedReactorOrgan_PowersDeepSpaceHunter_AtFullThrottleInDarkness()
    {
        var s = Build();
        s.BroodDB.CanGrowReactor = true;
        var hunter = s.Creature(12);
        Assert.That(Db(hunter).Organs.Any(o => o.Id == ThrumbroodGrowth.ReactorOrgan), Is.True);

        // Move to 30 AU (essentially pitch dark for solar)
        MoveToDistanceAU(hunter, 30.0);
        // Without biomass in the hold, the tank-fed reactor organ has no fuel -> low solar-only throttle
        Assert.That(ThrumbroodOrgans.PowerThrottle(hunter), Is.LessThan(0.05), "no biomass in hold -> reactor offline");

        // Feed biomass into the hold -> reactor comes online and powers the plasma drive at 100% even at 30 AU
        Fuel(hunter);
        Assert.That(ThrumbroodOrgans.PowerThrottle(hunter), Is.EqualTo(1.0).Within(1e-6), "reactor-fed hunter runs at 100% in deep space");
    }

    [Test]
    public void ReactorOrgan_PreventsStarvation_WhenSolarOrgansAreLost()
    {
        var s = Build();
        s.BroodDB.CanGrowReactor = true;
        var hunter = s.Creature(6);
        foreach (var id in new[] { ThrumbroodGrowth.SolarSkin, ThrumbroodGrowth.SolarWings, "energy-store" })
        {
            var o = Db(hunter).Organs.FirstOrDefault(x => x.Id == id);
            if (o != null) o.Lost = true;
        }
        // Keep lost mass share below KillLostOrganShare by giving reactor + other organs mass
        Db(hunter).Organs.Single(o => o.Id == ThrumbroodGrowth.ReactorOrgan).Mass_kg = 50_000;
        Assert.That(ThrumbroodBody.IsDead(hunter, Db(hunter), checkStarving: true), Is.False, "living reactor organ prevents starvation");
    }

    [Test]
    public void Intercept_RefusesWithoutPower_AndThrottlesNewtonianBurnWhenShort()
    {
        var s = Build();
        var creature = s.Creature(4);
        Fuel(creature);

        // Strip solar output to 0 -> Intercept should refuse with "no power for drive"
        var energy = creature.GetDataBlob<EnergyGenAbilityDB>();
        energy.MaxOutputFromSolar = 0;
        var dummyTarget = s.Creature(2);
        ThrumbroodAI.Intercept(creature, Db(creature), dummyTarget);
        Assert.That(Db(creature).MoveNote, Is.EqualTo("no power for drive"));

        // Now verify NewtonianMovementProcessor throttles burn rate when power is at 50%
        var thrust = creature.GetDataBlob<NewtonThrustAbilityDB>();
        energy.MaxOutputFromSolar = thrust.PowerDraw_kW * 0.5;
        Assert.That(ThrumbroodOrgans.PowerThrottle(creature), Is.EqualTo(0.5).Within(1e-6));

        var at = s.System.StarSysDateTime;
        var moveDb = new NewtonMoveDB(s.Body, new Vector3(10_000_000, 0, 0))
        {
            CurrentVector_ms = new Vector3(0, 7_500, 0),
            LastProcessDateTime = at,
            ManuverDeltaV = new Vector3(0, 100, 0),
        };
        creature.SetDataBlob(moveDb);
        double dvBefore = moveDb.ManuverDeltaV.Length();
        var proc = new NewtonionMovementProcessor();
        proc.ProcessManager(s.System, 10);
        double dvSpentHalf = dvBefore - moveDb.ManuverDeltaV.Length();

        // Compare with 100% power over the next 10 s
        energy.MaxOutputFromSolar = thrust.PowerDraw_kW;
        moveDb.LastProcessDateTime = at;
        double dvBeforeFull = moveDb.ManuverDeltaV.Length();
        proc.ProcessManager(s.System, 10);
        double dvSpentFull = dvBeforeFull - moveDb.ManuverDeltaV.Length();

        Assert.That(dvSpentHalf, Is.GreaterThan(0), "creature still thrusts at 50% power");
        Assert.That(dvSpentHalf / dvSpentFull, Is.EqualTo(0.5).Within(0.05), "50% power gives 50% thrust / Δv rate");
    }
}
