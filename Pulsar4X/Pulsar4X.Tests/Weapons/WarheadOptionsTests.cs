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
    /// Per-warhead proximity standoff (and its 50 m fallback for old designs and saves), the shaped charge's copper
    /// liner and EFP option, and the electronics suite's target class.
    /// </summary>
    [TestFixture]
    public class WarheadOptionsTests
    {
        static readonly JsonSerializerSettings Settings = new() { ContractResolver = new NonPublicResolver() };

        static ComponentDesign ProxFrag(OrdnanceTestKit kit, double standoff_m) => kit.Part("missile-payload", d =>
        {
            d.ComponentDesignProperties["Payload Type"].SetValueFromInput((int)PayloadTypes.Explosive);
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Proximity Standoff"].SetValueFromInput(standoff_m);
        });

        static ComponentDesign Shaped(OrdnanceTestKit kit, LinerShapes shape) => kit.Part("missile-payload", d =>
        {
            d.ComponentDesignProperties["Payload Type"].SetValueFromInput((int)PayloadTypes.Shaped);
            d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
            d.ComponentDesignProperties["Liner Shape"].SetValueFromInput((int)shape);
            d.ComponentDesignProperties["Explosive Mass"].SetValueFromInput(20);
            d.ComponentDesignProperties["Liner Radius"].SetValueFromInput(60);
            d.ComponentDesignProperties["Liner Cone Height"].SetValueFromInput(30);
            d.ComponentDesignProperties["Liner Thickness"].SetValueFromInput(3);
        });

        static OrdnancePayloadAtb Payload(ComponentDesign part) => part.AttributesByType.Values.OfType<OrdnancePayloadAtb>().Single();

        static MissileWarheadSpec Spec(ComponentDesign part) => MissileWarheadSpec.FromPayload(Payload(part));

        static double ArmedProximity(MissileWarheadSpec spec)
        {
            var guidance = new MissileGuidanceDB();
            guidance.Warheads.Add(spec);
            MissileProcessor.ArmFuzes(guidance, double.PositiveInfinity, 1000);
            return guidance.ProximityRadius_m;
        }

        // ---- proximity standoff ----

        [Test]
        public void ProximityStandoff_FromTheTemplate_ArmsTheFuzeAtThatRange()
        {
            var kit = OrdnanceTestKit.Bare();
            var payload = (OrdnanceExplosivePayload)Payload(ProxFrag(kit, 20));
            Assert.That(payload.ProximityStandoff_m, Is.EqualTo(20));

            var spec = MissileWarheadSpec.FromPayload(payload);
            Assert.That(spec.Standoff_m, Is.EqualTo(20));
            Assert.That(ArmedProximity(spec), Is.EqualTo(20));

            var shaped = (OrdnanceShapedPayload)Payload(Shaped(kit, LinerShapes.Cone));
            Assert.That(shaped.ProximityStandoff_m, Is.EqualTo(50), "template default");
            Assert.That(ArmedProximity(MissileWarheadSpec.FromPayload(shaped)), Is.EqualTo(50));
        }

        [Test]
        public void ProximityStandoff_Missing_FallsBackTo50m()
        {
            // A payload built by an old mod (six template arguments) has no standoff.
            var oldMod = new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 11, 10, 0.1, 10, 180);
            Assert.That(oldMod.ProximityStandoff_m, Is.EqualTo(0));
            Assert.That(ArmedProximity(MissileWarheadSpec.FromPayload(oldMod)), Is.EqualTo(MissileGuidanceDB.DefaultProximityRadius_m));

            // A missile saved in flight before the field existed: Standoff_m reads as 0.
            var json = JObject.Parse(JsonConvert.SerializeObject(MissileWarheadSpec.FromPayload(oldMod), Settings));
            json.Remove("Standoff_m");
            var loaded = JsonConvert.DeserializeObject<MissileWarheadSpec>(json.ToString(), Settings)!;
            Assert.That(ArmedProximity(loaded), Is.EqualTo(MissileGuidanceDB.DefaultProximityRadius_m));
        }

        [Test]
        public void OldSavedPayloads_LoadWithDefaults_AndNewOnesRoundTrip()
        {
            var kit = OrdnanceTestKit.Bare();
            var frag = (OrdnanceExplosivePayload)Payload(ProxFrag(kit, 25));
            var efp = (OrdnanceShapedPayload)Payload(Shaped(kit, LinerShapes.EFP));

            var fragBack = JsonConvert.DeserializeObject<OrdnanceExplosivePayload>(JsonConvert.SerializeObject(frag, Settings), Settings)!;
            Assert.That(fragBack.ProximityStandoff_m, Is.EqualTo(25));
            Assert.That(fragBack.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(fragBack.Mass, Is.EqualTo(frag.Mass));
            Assert.That(fragBack.FragmentCount, Is.EqualTo(frag.FragmentCount));
            var efpBack = JsonConvert.DeserializeObject<OrdnanceShapedPayload>(JsonConvert.SerializeObject(efp, Settings), Settings)!;
            Assert.That(efpBack.LinerShape, Is.EqualTo(LinerShapes.EFP));
            Assert.That(efpBack.LinerRadius_mm, Is.EqualTo(efp.LinerRadius_mm));

            var oldFrag = JObject.Parse(JsonConvert.SerializeObject(frag, Settings));
            oldFrag.Remove("ProximityStandoff_m");
            Assert.That(JsonConvert.DeserializeObject<OrdnanceExplosivePayload>(oldFrag.ToString(), Settings)!.ProximityStandoff_m, Is.EqualTo(0));

            var oldShaped = JObject.Parse(JsonConvert.SerializeObject(efp, Settings));
            oldShaped.Remove("LinerShape");
            oldShaped.Remove("ProximityStandoff_m");
            var shapedBack = JsonConvert.DeserializeObject<OrdnanceShapedPayload>(oldShaped.ToString(), Settings)!;
            Assert.That(shapedBack.LinerShape, Is.EqualTo(LinerShapes.Cone));
            Assert.That(shapedBack.TntEquivalentMass, Is.EqualTo(efp.TntEquivalentMass));

            var suite = new ElectronicsSuite((int)GuidanceTypes.Passive, (int)MissileTargetClass.Missile);
            var oldSuite = JObject.Parse(JsonConvert.SerializeObject(suite, Settings));
            oldSuite.Remove("TargetClass");
            var suiteBack = JsonConvert.DeserializeObject<ElectronicsSuite>(oldSuite.ToString(), Settings)!;
            Assert.That(suiteBack.TargetClass, Is.EqualTo(MissileTargetClass.Ship));
            Assert.That(suiteBack.GuidenceType, Is.EqualTo(GuidanceTypes.Passive));
        }

        // ---- shaped charges ----

        [Test]
        public void EfpLiner_MakesACompactSlowSlug_ConeKeepsTheJet()
        {
            var kit = OrdnanceTestKit.Bare();
            var cone = Spec(Shaped(kit, LinerShapes.Cone));
            var efp = Spec(Shaped(kit, LinerShapes.EFP));
            Assert.That(efp.LinerShape, Is.EqualTo(LinerShapes.EFP));

            var jet = MissileImpactBuilder.BuildShapedJet(cone, Vector3.Zero, Vector3.UnitX, Vector3.Zero)!;
            var slug = MissileImpactBuilder.BuildShapedJet(efp, Vector3.Zero, Vector3.UnitX, Vector3.Zero)!;
            Assert.That(jet.Source, Is.EqualTo(MissileKineticSource.ShapedJet));
            Assert.That(slug.Source, Is.EqualTo(MissileKineticSource.EfpSlug));

            double r = efp.LinerRadius_m, h = efp.LinerHeight_m, t = efp.LinerThickness_m;
            double linerMass = MissileImpactBuilder.LinerDensity_kgm3 * System.Math.PI * r * System.Math.Sqrt(r * r + h * h) * t;
            Assert.That(slug.Mass_kg, Is.EqualTo(linerMass * MissileImpactBuilder.EfpSlugMassFraction).Within(1e-9));
            Assert.That(slug.RelativeVelocity_ms.Length(), Is.InRange(2000, MissileImpactBuilder.MaxEfpSlugSpeed_ms));
            Assert.That(slug.Length_m, Is.EqualTo(2 * slug.Radius_m).Within(1e-12), "compact: as long as it is wide");
            Assert.That(slug.Mass_kg, Is.GreaterThan(jet.Mass_kg));
            Assert.That(jet.RelativeVelocity_ms.Length(), Is.GreaterThan(slug.RelativeVelocity_ms.Length()));
        }

        [Test]
        public void ShapedChargeHits_CarryTheCopperLiner_FragmentsDoNot()
        {
            var kit = OrdnanceTestKit.Bare();
            var facing = new ShipFacing(Vector3.UnitX, ShipFacing.FacingSource.Default);
            foreach (var shape in new[] { LinerShapes.Cone, LinerShapes.EFP })
            {
                var result = MissileImpactBuilder.Build(new MissileDetonationContext
                {
                    Trigger = MissileDetonationTrigger.Proximity,
                    DetonationOffset_m = new Vector3(-20, 0, 0),
                    RelativeVelocity_ms = new Vector3(500, 0, 0),
                    Facing = Vector3.UnitX,
                    Warheads = new[] { Spec(Shaped(kit, shape)), Spec(ProxFrag(kit, 20)) },
                    Seed = 7,
                });
                var kinetic = DamageMissileImpactSink.ToDamageEvents(result, facing, 10).OfType<KineticHit>().ToList();
                Assert.That(kinetic.Count(k => k.ProjectileMaterialKey == MissileImpactBuilder.LinerMaterialKey), Is.EqualTo(1), shape.ToString());
                Assert.That(kinetic.Where(k => k.ProjectileMaterialKey == null), Is.Not.Empty, "fragments keep the engine's default");
            }
        }

        // ---- target class ----

        [Test]
        public void TargetClass_FromTheElectronicsSuite_DecidesWhatTheMissileMayBeLaunchedAt()
        {
            var kit = OrdnanceTestKit.Quickstart();
            kit.Info.Data.Unlock("missile-electronics-suite");
            var seeker = kit.Part("missile-electronics-suite", d => d.ComponentDesignProperties["Target Class"].SetValueFromInput((int)MissileTargetClass.Missile));
            Assert.That(seeker.GetAttribute<ElectronicsSuite>().TargetClass, Is.EqualTo(MissileTargetClass.Missile));

            var interceptor = kit.Missile("interceptor", 10, (kit.Srb(), 1), (ProxFrag(kit, 15), 1), (seeker, 1));
            var shipMissile = kit.Missile("ship-killer", 10, (kit.Srb(), 1), (kit.Explosive(), 1));
            Assert.That(interceptor.TargetClass, Is.EqualTo(MissileTargetClass.Missile));
            Assert.That(shipMissile.TargetClass, Is.EqualTo(MissileTargetClass.Ship), "no suite: ship");

            var ship = kit.Ship(kit.Enemy(), "Target");
            var incoming = kit.MissileInFlight(shipMissile, ship, new Vector3(50_000, 0, 0));
            Assert.That(interceptor.CanTarget(incoming), Is.True);
            Assert.That(interceptor.CanTarget(ship), Is.False);
            Assert.That(shipMissile.CanTarget(ship), Is.True);
            Assert.That(shipMissile.CanTarget(incoming), Is.False);
        }
    }
}
