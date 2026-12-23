using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Missile rework: body volume, closest-approach fuzing, guidance phases, facing, and the payload to impact
    /// descriptor mapping.
    /// </summary>
    [TestFixture]
    public class MissileReworkTests
    {
        const double Eps = 1e-9;

        // ---- WetMass volume ----

        [Test]
        public void Volume_IsTheSumOfMissileComponentVolumes_NotTheMass()
        {
            var store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
            new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            var faction = FactionFactory.CreateBasicFaction(game, "Missiles", "MSL", 0);
            faction.FactionOwnerID = faction.Id;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            data.Unlock("missile-srb");
            var blueprint = new ComponentDesignBlueprint { UniqueID = "missile-srb-rework", Name = "srb", TemplateId = "missile-srb" };
            ComponentDesigner.StartResearched = true;
            ComponentDesign booster;
            try { booster = ComponentDesignFromJson.Create(faction, data, blueprint); }
            finally { ComponentDesigner.StartResearched = false; }

            Assume.That((booster.ComponentMountType & ComponentMountType.Missile) == ComponentMountType.Missile);
            Assume.That(booster.VolumePerUnit, Is.GreaterThan(0));

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var missile = new OrdnanceDesign(factionFactionInfoDB, "rework-missile", 20,
                new List<(ComponentDesign, int)> { (booster, 3) });

            double volume = MissileBody.ComputeVolume_m3(missile);
            Assert.That(volume, Is.EqualTo(3 * booster.VolumePerUnit).Within(1e-12));
            Assert.That(volume, Is.Not.EqualTo(missile.WetMass));

            var mv = MassVolumeDB.NewFromMassAndVolume(missile.WetMass, volume);
            Assert.That(mv.Volume_m3, Is.EqualTo(volume).Within(1e-12));
            Assert.That(mv.MassTotal, Is.EqualTo(missile.WetMass));
        }

        [Test]
        public void Volume_WithNoComponentVolume_FallsBackToMassOverDensity()
        {
            var none = new List<(ComponentDesign, int)>();
            Assert.That(MissileBody.ComputeVolume_m3(none, 300), Is.EqualTo(300 / MissileBody.FallbackDensity_kgm3));
        }

        [Test]
        public void BodyCylinder_HasTheVolumeAndSlenderness()
        {
            double v = 0.4;
            double r = MissileBody.BodyRadius_m(v);
            double l = MissileBody.BodyLength_m(v);
            Assert.That(Math.PI * r * r * l, Is.EqualTo(v).Within(1e-12));
            Assert.That(l / (2 * r), Is.EqualTo(MissileBody.LengthToDiameter).Within(1e-12));
        }

        // ---- closest approach ----

        [Test]
        public void ClosestApproach_DirectHit_IsContactAtEntryTime()
        {
            // 1000 m out, closing at 100 m/s head on; contact radius 10 m -> touches at t = 9.9 s.
            var r0 = new Vector3(1000, 0, 0);
            var v = new Vector3(-100, 0, 0);
            var res = MissileClosestApproach.Solve(r0, v, 20, new MissileFuze(10));

            Assert.That(res.Trigger, Is.EqualTo(MissileDetonationTrigger.Contact));
            Assert.That(res.ClosestApproachTime_s, Is.EqualTo(10).Within(Eps));
            Assert.That(res.ClosestApproachDistance_m, Is.EqualTo(0).Within(Eps));
            Assert.That(res.DetonationTime_s, Is.EqualTo(9.9).Within(Eps));
            Assert.That(res.DetonationDistance_m, Is.EqualTo(10).Within(1e-6));
        }

        [Test]
        public void ClosestApproach_NearMissInsideProximity_IsProximity()
        {
            // Passes 30 m abeam: outside contact (10 m), inside the 50 m proximity fuze.
            var r0 = new Vector3(-500, 30, 0);
            var v = new Vector3(100, 0, 0);
            var res = MissileClosestApproach.Solve(r0, v, 10, new MissileFuze(10, 50));

            Assert.That(res.Trigger, Is.EqualTo(MissileDetonationTrigger.Proximity));
            Assert.That(res.ClosestApproachTime_s, Is.EqualTo(5).Within(Eps));
            Assert.That(res.ClosestApproachDistance_m, Is.EqualTo(30).Within(Eps));
            // Enters the 50 m sphere when |x| = 40 m: x = -40 -> t = 4.6 s.
            Assert.That(res.DetonationTime_s, Is.EqualTo(4.6).Within(1e-9));
            Assert.That(res.DetonationDistance_m, Is.EqualTo(50).Within(1e-6));
        }

        [Test]
        public void ClosestApproach_MissOutsideRadii_FiresNothing()
        {
            var r0 = new Vector3(-500, 80, 0);
            var v = new Vector3(100, 0, 0);
            var res = MissileClosestApproach.Solve(r0, v, 10, new MissileFuze(10, 50));

            Assert.That(res.Trigger, Is.EqualTo(MissileDetonationTrigger.None));
            Assert.That(res.Detonates, Is.False);
            Assert.That(res.ClosestApproachDistance_m, Is.EqualTo(80).Within(Eps));
        }

        [Test]
        public void ClosestApproach_ClosestPointAfterTheTick_IsClampedToDt()
        {
            var r0 = new Vector3(-500, 30, 0);
            var v = new Vector3(100, 0, 0);
            var res = MissileClosestApproach.Solve(r0, v, 2, new MissileFuze(10, 50));

            Assert.That(res.ClosestApproachTime_s, Is.EqualTo(2).Within(Eps));
            Assert.That(res.ClosestApproachDistance_m, Is.EqualTo(new Vector3(-300, 30, 0).Length()).Within(Eps));
            Assert.That(res.Detonates, Is.False);
        }

        [Test]
        public void ClosestApproach_RecedingTarget_IsAtTickStart()
        {
            var r0 = new Vector3(200, 0, 0);
            var v = new Vector3(50, 10, 0);
            var res = MissileClosestApproach.Solve(r0, v, 10, new MissileFuze(10, 50));

            Assert.That(res.ClosestApproachTime_s, Is.EqualTo(0));
            Assert.That(res.ClosestApproachDistance_m, Is.EqualTo(200).Within(Eps));
            Assert.That(res.Detonates, Is.False);
        }

        [Test]
        public void ClosestApproach_Timer_FiresAtItsExactTime()
        {
            var r0 = new Vector3(5000, 0, 0);
            var v = new Vector3(-100, 0, 0);
            var res = MissileClosestApproach.Solve(r0, v, 10, new MissileFuze(10, 50, 3.25));

            Assert.That(res.Trigger, Is.EqualTo(MissileDetonationTrigger.Timer));
            Assert.That(res.DetonationTime_s, Is.EqualTo(3.25));
            Assert.That(res.DetonationDistance_m, Is.EqualTo(4675).Within(1e-9));

            var later = MissileClosestApproach.Solve(r0, v, 10, new MissileFuze(10, 50, 12));
            Assert.That(later.Detonates, Is.False, "a timer past the end of the tick waits");
        }

        [Test]
        public void ClosestApproach_TimerBeforeContact_WinsAndContactBeforeTimer_Wins()
        {
            var r0 = new Vector3(1000, 0, 0);
            var v = new Vector3(-100, 0, 0);
            Assert.That(MissileClosestApproach.Solve(r0, v, 20, new MissileFuze(10, 0, 5)).Trigger, Is.EqualTo(MissileDetonationTrigger.Timer));
            Assert.That(MissileClosestApproach.Solve(r0, v, 20, new MissileFuze(10, 0, 15)).Trigger, Is.EqualTo(MissileDetonationTrigger.Contact));
        }

        [Test]
        public void ClosestApproach_ZeroRelativeVelocity_UsesStartDistance()
        {
            var far = MissileClosestApproach.Solve(new Vector3(0, 300, 0), Vector3.Zero, 10, new MissileFuze(10, 50));
            Assert.That(far.ClosestApproachTime_s, Is.EqualTo(0));
            Assert.That(far.ClosestApproachDistance_m, Is.EqualTo(300));
            Assert.That(far.Detonates, Is.False);

            var near = MissileClosestApproach.Solve(new Vector3(0, 8, 0), Vector3.Zero, 10, new MissileFuze(10, 50));
            Assert.That(near.Trigger, Is.EqualTo(MissileDetonationTrigger.Contact));
            Assert.That(near.DetonationTime_s, Is.EqualTo(0));
        }

        // ---- guidance ----

        static MissileGuidanceInput Input(MissileGuidancePhase phase, double dvUsed, bool burning, double range, double closing)
        {
            return new MissileGuidanceInput(phase, dvUsed, 1000, burning, range, closing, 50_000, 60);
        }

        [Test]
        public void Guidance_GoesBoostThenCoastThenTerminal()
        {
            var phase = MissileGuidancePhase.Boost;

            phase = MissileGuidance.NextPhase(Input(phase, 200, true, 2_000_000, 1500));
            Assert.That(phase, Is.EqualTo(MissileGuidancePhase.Boost), "still burning, budget left, far away");

            phase = MissileGuidance.NextPhase(Input(phase, 1000, true, 1_900_000, 2000));
            Assert.That(phase, Is.EqualTo(MissileGuidancePhase.Coast), "boost budget spent");

            phase = MissileGuidance.NextPhase(Input(phase, 1000, false, 500_000, 2000));
            Assert.That(phase, Is.EqualTo(MissileGuidancePhase.Coast), "250 s to go is outside the 60 s terminal window");

            phase = MissileGuidance.NextPhase(Input(phase, 1000, false, 100_000, 2000));
            Assert.That(phase, Is.EqualTo(MissileGuidancePhase.Terminal), "50 s to go");

            phase = MissileGuidance.NextPhase(Input(phase, 1000, false, 900_000, -100));
            Assert.That(phase, Is.EqualTo(MissileGuidancePhase.Terminal), "terminal is final");
        }

        [Test]
        public void Guidance_BoostEndsWhenTheBurnStops_AndTerminalRangeOverridesOpening()
        {
            Assert.That(MissileGuidance.NextPhase(Input(MissileGuidancePhase.Boost, 300, false, 2_000_000, 100)),
                Is.EqualTo(MissileGuidancePhase.Coast));
            Assert.That(MissileGuidance.NextPhase(Input(MissileGuidancePhase.Coast, 1000, false, 40_000, -10)),
                Is.EqualTo(MissileGuidancePhase.Terminal));
            Assert.That(MissileGuidance.TimeToGo_s(1000, 0), Is.EqualTo(double.PositiveInfinity));
            Assert.That(MissileGuidance.ClosingSpeed_ms(new Vector3(1000, 0, 0), new Vector3(-30, 40, 0)), Is.EqualTo(30).Within(Eps));
        }

        [Test]
        public void Facing_FollowsBurnThenRelativeVelocityThenPrevious()
        {
            var burn = new Vector3(0, 3, 4);
            var rel = new Vector3(10, 0, 0);
            Assert.That(MissileGuidance.Facing(burn, rel, Vector3.UnitZ), Is.EqualTo(new Vector3(0, 0.6, 0.8)));
            Assert.That(MissileGuidance.Facing(Vector3.Zero, rel, Vector3.UnitZ), Is.EqualTo(Vector3.UnitX));
            Assert.That(MissileGuidance.Facing(Vector3.Zero, Vector3.Zero, Vector3.UnitZ), Is.EqualTo(Vector3.UnitZ));
            Assert.That(MissileGuidance.Facing(Vector3.Zero, Vector3.Zero, Vector3.Zero), Is.EqualTo(Vector3.UnitX));
        }

        [Test]
        public void InterceptDirection_LeadsACrossingTarget()
        {
            // Target 3000 m ahead on X, crossing at 100 m/s on Y; missile adds 500 m/s.
            var (dir, t) = MissileGuidance.InterceptDirection(new Vector3(3000, 0, 0), new Vector3(0, 100, 0), 500);
            var aimPoint = new Vector3(3000, 100 * t, 0);
            Assert.That(aimPoint.Length(), Is.EqualTo(500 * t).Within(1e-6));
            Assert.That(Vector3.Dot(dir, Vector3.Normalise(aimPoint)), Is.EqualTo(1).Within(1e-12));
            Assert.That(dir.Y, Is.GreaterThan(0));
        }

        // ---- impact descriptors ----

        static MissileWarheadSpec Frag(double fragMass = 0.1, double fragCount = 40, double cone = 60)
        {
            return MissileWarheadSpec.FromPayload(new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 10 + fragMass * fragCount, 8, fragMass, fragCount, cone));
        }

        [Test]
        public void ExplosivePayload_GivesBlastInJoules()
        {
            var blast = MissileImpactBuilder.BuildBlast(8, new Vector3(1, 2, 3));
            Assert.That(blast.Energy_J, Is.EqualTo(8 * 4.184e6));
            Assert.That(blast.Radius_m, Is.EqualTo(MissileImpactBuilder.BlastScaledDistance * 2).Within(Eps));
            Assert.That(blast.Duration_s, Is.EqualTo(blast.Radius_m / MissileImpactBuilder.DetonationProductSpeed_ms).Within(Eps));
            Assert.That(blast.Center_m, Is.EqualTo(new Vector3(1, 2, 3)));
        }

        [Test]
        public void Fragments_AreAllInsideTheCone_AndConserveMass()
        {
            var spec = Frag(0.1, 40, 60);
            var axis = Vector3.Normalise(new Vector3(1, 1, 0));
            var frags = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, axis, Vector3.Zero, 12345);

            Assert.That(frags, Has.Count.EqualTo(40));
            double halfAngle = 30 * Math.PI / 180;
            foreach (var f in frags)
            {
                double angle = Math.Acos(Math.Clamp(Vector3.Dot(f.Direction, axis), -1, 1));
                Assert.That(angle, Is.LessThanOrEqualTo(halfAngle + 1e-12));
                Assert.That(f.Source, Is.EqualTo(MissileKineticSource.Fragment));
                Assert.That(f.RelativeVelocity_ms.Length(), Is.EqualTo(MissileImpactBuilder.FragmentSpeed_ms(4, 8)).Within(1e-6));
            }
            Assert.That(frags.Sum(f => f.Mass_kg * f.Count), Is.EqualTo(4).Within(1e-12));
        }

        [Test]
        public void Fragments_ManyAreGrouped_AndStillConserveMassAndCount()
        {
            var spec = Frag(0.01, 1000.4, 360);
            var frags = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, Vector3.UnitX, new Vector3(0, 0, 10), 7);

            Assert.That(frags, Has.Count.EqualTo(MissileImpactBuilder.MaxFragmentEntries));
            Assert.That(frags.Sum(f => f.Count), Is.EqualTo(1000));
            Assert.That(frags.Sum(f => f.Mass_kg * f.Count), Is.EqualTo(0.01 * 1000.4).Within(1e-12));
        }

        [Test]
        public void Fragments_SameSeedSameOutput_DifferentSeedDifferentOutput()
        {
            var spec = Frag();
            var a = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, Vector3.UnitZ, new Vector3(5, 0, 0), MissileImpactBuilder.MakeSeed(42, 1000));
            var b = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, Vector3.UnitZ, new Vector3(5, 0, 0), MissileImpactBuilder.MakeSeed(42, 1000));
            var c = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, Vector3.UnitZ, new Vector3(5, 0, 0), MissileImpactBuilder.MakeSeed(42, 1001));

            Assert.That(a.Select(f => f.RelativeVelocity_ms), Is.EqualTo(b.Select(f => f.RelativeVelocity_ms)));
            Assert.That(a.Select(f => f.RelativeVelocity_ms), Is.Not.EqualTo(c.Select(f => f.RelativeVelocity_ms)));
            Assert.That(MissileImpactBuilder.MakeSeed(42, 1000), Is.Not.EqualTo(MissileImpactBuilder.MakeSeed(43, 1000)));
        }

        [Test]
        public void ShapedPayload_GivesAFastThinJetAlongTheFacing()
        {
            // Liner 40 mm radius, 80 mm cone height, 2 mm thick; 2 kg TNT eq.
            var spec = MissileWarheadSpec.FromPayload(new OrdnanceShapedPayload((int)TriggerTypes.Contact, 5, 2, 40, 80, 2));
            Assert.That(spec.Kind, Is.EqualTo(MissileWarheadKind.Shaped));
            Assert.That(spec.LinerRadius_m, Is.EqualTo(0.04).Within(Eps));
            Assert.That(spec.LinerHeight_m, Is.EqualTo(0.08).Within(Eps));
            Assert.That(spec.LinerThickness_m, Is.EqualTo(0.002).Within(Eps));

            var rel = new Vector3(-300, 0, 0);
            var jet = MissileImpactBuilder.BuildShapedJet(spec, Vector3.Zero, Vector3.UnitY, rel)!;
            Assert.That(jet, Is.Not.Null);

            double alpha = Math.Atan(0.04 / 0.08);
            double slant = Math.Sqrt(0.04 * 0.04 + 0.08 * 0.08);
            double liner = MissileImpactBuilder.LinerDensity_kgm3 * Math.PI * 0.04 * slant * 0.002;
            double v0 = MissileImpactBuilder.TntGurneyVelocity_ms / Math.Sqrt(liner / 2 + 1.0 / 3.0);
            double vj = Math.Min(v0 / Math.Tan(alpha / 2), MissileImpactBuilder.MaxShapedJetSpeed_ms);

            Assert.That(jet.Source, Is.EqualTo(MissileKineticSource.ShapedJet));
            Assert.That(jet.Mass_kg, Is.EqualTo(liner * Math.Pow(Math.Sin(alpha / 2), 2)).Within(1e-12));
            Assert.That(jet.RelativeVelocity_ms.Y, Is.EqualTo(vj).Within(1e-9));
            Assert.That(jet.RelativeVelocity_ms.X, Is.EqualTo(-300).Within(1e-9));
            Assert.That(vj, Is.GreaterThan(5000), "a jet is fast");
            Assert.That(jet.Radius_m, Is.LessThan(jet.Length_m / 20), "and thin");
            Assert.That(jet.Mass_kg, Is.LessThan(liner));
        }

        [Test]
        public void Build_ContactGivesBodyKinetic_ProximityDoesNot()
        {
            var rel = new Vector3(-2000, 0, 0);
            var ctx = new MissileDetonationContext
            {
                MissileEntityId = 9,
                TargetEntityId = 10,
                Trigger = MissileDetonationTrigger.Contact,
                DetonationTime = new DateTime(2100, 1, 1),
                DetonationPoint_m = new Vector3(5, 6, 7),
                RelativeVelocity_ms = rel,
                Facing = Vector3.UnitY,
                MissileMass_kg = 250,
                MissileRadius_m = 0.2,
                MissileLength_m = 1.6,
                Warheads = new[] { Frag() },
                Seed = MissileImpactBuilder.MakeSeed(9, new DateTime(2100, 1, 1).Ticks),
            };

            var hit = MissileImpactBuilder.Build(ctx);
            Assert.That(hit.Body, Is.Not.Null);
            Assert.That(hit.Body!.Source, Is.EqualTo(MissileKineticSource.Body));
            Assert.That(hit.Body.Mass_kg, Is.EqualTo(250));
            Assert.That(hit.Body.Radius_m, Is.EqualTo(0.2));
            Assert.That(hit.Body.Length_m, Is.EqualTo(1.6));
            Assert.That(hit.Body.RelativeVelocity_ms, Is.EqualTo(rel));
            Assert.That(hit.Body.Direction, Is.EqualTo(new Vector3(-1, 0, 0)));
            Assert.That(hit.Body.ImpactPoint_m, Is.EqualTo(new Vector3(5, 6, 7)));
            Assert.That(hit.Body.KineticEnergyEach_J, Is.EqualTo(0.5 * 250 * 2000 * 2000));
            Assert.That(hit.Blasts, Has.Count.EqualTo(1));
            Assert.That(hit.Fragments, Has.Count.EqualTo(40));

            var prox = MissileImpactBuilder.Build(new MissileDetonationContext
            {
                Trigger = MissileDetonationTrigger.Proximity,
                RelativeVelocity_ms = rel,
                Facing = Vector3.UnitY,
                Warheads = new[] { Frag() },
                Seed = ctx.Seed,
            });
            Assert.That(prox.Body, Is.Null);
            Assert.That(prox.Fragments.Select(f => f.RelativeVelocity_ms), Is.EqualTo(hit.Fragments.Select(f => f.RelativeVelocity_ms)));
        }
    }
}
