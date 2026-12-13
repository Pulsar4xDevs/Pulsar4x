using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The APHE warhead (a penetrator carrying its filler as <see cref="KineticHit.InternalBurst"/>) and the HESH warhead
    /// (a contact <see cref="BlastHit"/>): from the template to the damage events, and their saves.
    /// </summary>
    [TestFixture]
    public class ApHeHeshWarheadTests
    {
        static readonly JsonSerializerSettings Settings = new() { ContractResolver = new NonPublicResolver() };
        static readonly ShipFacing NoseX = new(Vector3.UnitX, ShipFacing.FacingSource.Default);

        static ComponentDesign Aphe(OrdnanceTestKit kit) => kit.Part("missile-payload", d =>
        {
            d.ComponentDesignProperties["Payload Type"].SetValueFromInput((int)PayloadTypes.APHE);
            d.ComponentDesignProperties["Explosive Mass"].SetValueFromInput(4);
            d.ComponentDesignProperties["Penetrator Mass"].SetValueFromInput(30);
            d.ComponentDesignProperties["Penetrator Radius"].SetValueFromInput(50);
            d.ComponentDesignProperties["Fuze Delay"].SetValueFromInput(2);
            d.ComponentDesignProperties["Internal Frag Count"].SetValueFromInput(200);
            d.ComponentDesignProperties["Internal Frag Mass"].SetValueFromInput(0.05);
        });

        static ComponentDesign Hesh(OrdnanceTestKit kit) => kit.Part("missile-payload", d =>
        {
            d.ComponentDesignProperties["Payload Type"].SetValueFromInput((int)PayloadTypes.HESH);
            d.ComponentDesignProperties["Explosive Mass"].SetValueFromInput(8);
            d.ComponentDesignProperties["Pad Radius"].SetValueFromInput(200);
        });

        static OrdnancePayloadAtb Payload(ComponentDesign part) => part.AttributesByType.Values.OfType<OrdnancePayloadAtb>().Single();

        /// <summary>A missile of 100 kg meeting a 10 m target 10 m off its centre on -X, closing at 3 km/s along +X.</summary>
        static MissileDetonationResult Detonate(MissileWarheadSpec spec, MissileDetonationTrigger trigger) => MissileImpactBuilder.Build(new MissileDetonationContext
        {
            LaunchedByEntityId = 11,
            Trigger = trigger,
            DetonationOffset_m = new Vector3(-10, 0, 0),
            MissDistance_m = 10,
            RelativeVelocity_ms = new Vector3(3000, 0, 0),
            Facing = Vector3.UnitX,
            MissileMass_kg = 100,
            MissileRadius_m = 0.2,
            MissileLength_m = 1.6,
            Warheads = new[] { spec },
            Seed = 5,
        });

        // ---- APHE ----

        [Test]
        public void Aphe_FromTheTemplate_IsAPenetratorWithItsFiller_OnTheDepthTrigger()
        {
            var kit = OrdnanceTestKit.Bare();
            var payload = (OrdnanceApHePayload)Payload(Aphe(kit));
            Assert.That(payload.Trigger, Is.EqualTo(TriggerTypes.Depth), "APHE fuzes on contact plus its delay");
            Assert.That(payload.PenetratorMass, Is.EqualTo(30));
            Assert.That(payload.PenetratorRadius_mm, Is.EqualTo(50));
            Assert.That(payload.FuzeDelay_ms, Is.EqualTo(2));
            Assert.That(payload.FragmentCount, Is.EqualTo(200));
            Assert.That(payload.FragmentMass, Is.EqualTo(0.05).Within(1e-12));
            Assert.That(payload.TntEquivalentMass, Is.GreaterThan(0));
            Assert.That(payload.Mass, Is.EqualTo(34).Within(1e-9), "penetrator plus filler");

            var spec = MissileWarheadSpec.FromPayload(payload);
            Assert.That(spec.Kind, Is.EqualTo(MissileWarheadKind.ArmourPiercing));
            Assert.That(spec.PenetratorMass_kg, Is.EqualTo(30));
            Assert.That(spec.PenetratorRadius_m, Is.EqualTo(0.05).Within(1e-12));
            Assert.That(spec.FuzeDelay_s, Is.EqualTo(0.002).Within(1e-12));
            Assert.That(spec.TntEquivalent_kg, Is.EqualTo(payload.TntEquivalentMass));

            var guidance = new MissileGuidanceDB();
            guidance.Warheads.Add(spec);
            MissileProcessor.ArmFuzes(guidance, 100, 1000);
            Assert.That(guidance.ProximityRadius_m, Is.EqualTo(0), "no proximity fuze");
            Assert.That(guidance.FuzeTimer_s, Is.EqualTo(double.PositiveInfinity), "no timer");
        }

        [Test]
        public void Aphe_OnContact_IsOnePenetratorHit_CarryingItsBurst_AndNoSeparateBlast()
        {
            var spec = MissileWarheadSpec.FromPayload(new OrdnanceApHePayload((int)TriggerTypes.Depth, 34, 30, 50, 4, 2, 200, 0.05));
            var result = Detonate(spec, MissileDetonationTrigger.Contact);

            Assert.That(result.Blasts, Is.Empty, "the filler goes off inside, with the penetrator");
            Assert.That(result.Body!.Mass_kg, Is.EqualTo(70), "the body strikes without the penetrator");
            var penetrator = result.Penetrators.Single();
            Assert.That(penetrator.Source, Is.EqualTo(MissileKineticSource.Penetrator));
            Assert.That(penetrator.Mass_kg, Is.EqualTo(30));

            var events = DamageMissileImpactSink.ToDamageEvents(result, NoseX, 10);
            Assert.That(events.OfType<BlastHit>(), Is.Empty);
            var kinetic = events.OfType<KineticHit>().ToList();
            Assert.That(kinetic, Has.Count.EqualTo(2), "body and penetrator");
            Assert.That(kinetic[0].InternalBurst, Is.Null, "the body carries nothing");
            Assert.That(kinetic[0].RequiredCap, Is.EqualTo(DamageCaps.Kinetic));

            var hit = kinetic[1];
            Assert.That(hit.MassKg, Is.EqualTo(30));
            Assert.That(hit.ProjectileRadiusM, Is.EqualTo(0.05).Within(1e-12));
            Assert.That(hit.ProjectileMaterialKey, Is.Null, "steel: the engine's default projectile");
            Assert.That(hit.RequiredCap, Is.EqualTo(DamageCaps.Kinetic | DamageCaps.Blast), "an engine without blasts would drop the burst");
            var burst = hit.InternalBurst!;
            Assert.That(burst.YieldJ, Is.EqualTo(4 * MissileImpactBuilder.TntJoulesPerKg).Within(1e-3));
            Assert.That(burst.FuzeDelayS, Is.EqualTo(0.002).Within(1e-12));
            Assert.That(burst.FragmentCount, Is.EqualTo(200));
            Assert.That(burst.FragmentMassKg, Is.EqualTo(0.05).Within(1e-12));
            Assert.That(burst.FragmentSpeedMs, Is.EqualTo(MissileImpactBuilder.FragmentSpeed_ms(10, 4)).Within(1e-9));
            Assert.That(burst.EnergyJ, Is.GreaterThan(burst.YieldJ));
        }

        [Test]
        public void Aphe_FragmentsAreCappedAtThePenetratorMass_AndAProximityBurstDeliversNoPenetrator()
        {
            var greedy = MissileWarheadSpec.FromPayload(new OrdnanceApHePayload((int)TriggerTypes.Depth, 14, 10, 30, 4, 1, 100, 1));
            var burst = MissileImpactBuilder.BuildPenetrator(greedy, Vector3.Zero, Vector3.UnitX, new Vector3(1000, 0, 0))!.InternalBurst!;
            Assert.That(burst.FragmentCount * burst.FragmentMass_kg, Is.EqualTo(10).Within(1e-9));

            var prox = Detonate(greedy, MissileDetonationTrigger.Proximity);
            Assert.That(prox.Penetrators, Is.Empty);
            Assert.That(prox.Blasts, Is.Empty);
            Assert.That(prox.Body, Is.Null);
        }

        // ---- HESH ----

        [Test]
        public void Hesh_FromTheTemplate_IsAContactSquashHead()
        {
            var kit = OrdnanceTestKit.Bare();
            var payload = (OrdnanceHeshPayload)Payload(Hesh(kit));
            Assert.That(payload.Trigger, Is.EqualTo(TriggerTypes.Contact));
            Assert.That(payload.PadRadius_mm, Is.EqualTo(200));
            Assert.That(payload.Mass, Is.EqualTo(8));

            var spec = MissileWarheadSpec.FromPayload(payload);
            Assert.That(spec.Kind, Is.EqualTo(MissileWarheadKind.Squash));
            Assert.That(spec.PadRadius_m, Is.EqualTo(0.2).Within(1e-12));
            Assert.That(spec.TntEquivalent_kg, Is.EqualTo(payload.TntEquivalentMass));
        }

        [Test]
        public void Hesh_OnContact_IsAContactBlastAtZeroStandoff_ElseAPlainBlast()
        {
            var spec = MissileWarheadSpec.FromPayload(new OrdnanceHeshPayload((int)TriggerTypes.Contact, 8, 8, 200));
            var blast = DamageMissileImpactSink.ToDamageEvents(Detonate(spec, MissileDetonationTrigger.Contact), NoseX, 9).OfType<BlastHit>().Single();
            Assert.That(blast.StandoffM, Is.EqualTo(0), "flat on the hull");
            Assert.That(blast.IsContact, Is.True);
            Assert.That(blast.PadRadiusM, Is.EqualTo(0.2).Within(1e-12));
            Assert.That(blast.YieldJ, Is.EqualTo(8 * MissileImpactBuilder.TntJoulesPerKg).Within(1e-3));
            Assert.That(blast.RequiredCap, Is.EqualTo(DamageCaps.Blast));

            var prox = DamageMissileImpactSink.ToDamageEvents(Detonate(spec, MissileDetonationTrigger.Proximity), NoseX, 9).OfType<BlastHit>().Single();
            Assert.That(prox.IsContact, Is.False);
            Assert.That(prox.PadRadiusM, Is.EqualTo(0));
            Assert.That(prox.StandoffM, Is.EqualTo(1).Within(1e-9));
        }

        [Test]
        public void TheContract_NewMembersDefault_SoOldConstructorsBuildPlainHits()
        {
            var impact = new ImpactGeometry(null, new Vec3d(10, 0, 0), new Vec3d(-1, 0, 0));
            var kinetic = new KineticHit(impact, 1, new Vec3d(-1000, 0, 0));
            var blast = new BlastHit(impact, 1e6, 0);
            Assert.That(kinetic.InternalBurst, Is.Null);
            Assert.That(blast.IsContact, Is.False);
            Assert.That(blast.PadRadiusM, Is.EqualTo(0));
            Assert.That(kinetic with { InternalBurst = new InternalBurstSpec(1e6, 0.001) }, Is.Not.EqualTo(kinetic));
        }

        // ---- saves ----

        [Test]
        public void NewPayloadsAndSpecs_RoundTrip_AndOldSpecsLoadWithoutThem()
        {
            var aphe = new OrdnanceApHePayload((int)TriggerTypes.Depth, 34, 30, 50, 4, 2, 200, 0.05);
            var apheBack = JsonConvert.DeserializeObject<OrdnanceApHePayload>(JsonConvert.SerializeObject(aphe, Settings), Settings)!;
            Assert.That(apheBack.Trigger, Is.EqualTo(TriggerTypes.Depth));
            Assert.That(apheBack.Mass, Is.EqualTo(34));
            Assert.That(apheBack.PenetratorMass, Is.EqualTo(30));
            Assert.That(apheBack.PenetratorRadius_mm, Is.EqualTo(50));
            Assert.That(apheBack.TntEquivalentMass, Is.EqualTo(4));
            Assert.That(apheBack.FuzeDelay_ms, Is.EqualTo(2));
            Assert.That(apheBack.FragmentCount, Is.EqualTo(200));
            Assert.That(apheBack.FragmentMass, Is.EqualTo(0.05));

            var hesh = new OrdnanceHeshPayload((int)TriggerTypes.Contact, 8, 8, 200);
            var heshBack = JsonConvert.DeserializeObject<OrdnanceHeshPayload>(JsonConvert.SerializeObject(hesh, Settings), Settings)!;
            Assert.That(heshBack.Trigger, Is.EqualTo(TriggerTypes.Contact));
            Assert.That(heshBack.TntEquivalentMass, Is.EqualTo(8));
            Assert.That(heshBack.PadRadius_mm, Is.EqualTo(200));

            var spec = MissileWarheadSpec.FromPayload(aphe);
            var specBack = JsonConvert.DeserializeObject<MissileWarheadSpec>(JsonConvert.SerializeObject(spec, Settings), Settings)!;
            Assert.That(specBack.Kind, Is.EqualTo(MissileWarheadKind.ArmourPiercing));
            Assert.That(specBack.PenetratorMass_kg, Is.EqualTo(30));
            Assert.That(specBack.PenetratorRadius_m, Is.EqualTo(0.05));
            Assert.That(specBack.FuzeDelay_s, Is.EqualTo(0.002));
            Assert.That(MissileWarheadSpec.FromPayload(hesh).PadRadius_m, Is.EqualTo(0.2));

            // A missile saved in flight before these fields existed.
            var old = JObject.Parse(JsonConvert.SerializeObject(MissileWarheadSpec.FromPayload(new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 11, 10, 0.1, 10, 180)), Settings));
            foreach (var name in new[] { "PenetratorMass_kg", "PenetratorRadius_m", "FuzeDelay_s", "PadRadius_m" })
                Assert.That(old.Remove(name), Is.True, name);
            var oldBack = JsonConvert.DeserializeObject<MissileWarheadSpec>(old.ToString(), Settings)!;
            Assert.That(oldBack.Kind, Is.EqualTo(MissileWarheadKind.Explosive));
            Assert.That(oldBack.PenetratorMass_kg, Is.EqualTo(0));
            Assert.That(oldBack.PadRadius_m, Is.EqualTo(0));

            // Guidance saved before the target class was stored flies as a ship missile.
            var guidance = JObject.Parse(JsonConvert.SerializeObject(new MissileGuidanceDB { TargetClass = MissileTargetClass.Missile }, Settings));
            Assert.That(guidance.Remove("TargetClass"), Is.True);
            Assert.That(JsonConvert.DeserializeObject<MissileGuidanceDB>(guidance.ToString(), Settings)!.TargetClass, Is.EqualTo(MissileTargetClass.Ship));
        }
    }
}
