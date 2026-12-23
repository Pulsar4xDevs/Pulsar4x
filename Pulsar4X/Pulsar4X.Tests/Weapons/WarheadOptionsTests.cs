using System.Linq;
using System.Collections.Generic;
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
    /// The missile fuze on the electronics suite (trigger and proximity standoff, the warhead's own on older designs, and
    /// the 50 m fallback for old saves), the shaped charge's copper liner and EFP option, and the suite's target class.
    /// </summary>
    [TestFixture]
    public class WarheadOptionsTests
    {
        static readonly JsonSerializerSettings Settings = new() { ContractResolver = new NonPublicResolver() };

        static ComponentDesign Shaped(OrdnanceTestKit kit, LinerShapes shape) => kit.Part("missile-warhead-shaped", d =>
        {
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

        /// <summary>The single warhead of a missile made of <paramref name="parts"/>, fuzed as it would fly.</summary>
        static MissileWarheadSpec Flying(params ComponentDesign[] parts)
            => MissileWarheadSpec.FromComponents(parts.Select(p => (p, 1)).ToList()).Single();

        // ---- proximity standoff ----

        [Test]
        public void ProximityStandoff_FromTheElectronicsSuite_ArmsTheFuzeAtThatRange()
        {
            var kit = OrdnanceTestKit.Bare();
            var fuze = kit.Fuze(TriggerTypes.Prox, 20);
            Assert.That(fuze.GetAttribute<ElectronicsSuite>().Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(fuze.GetAttribute<ElectronicsSuite>().ProximityStandoff_m, Is.EqualTo(20));

            var he = kit.Explosive();
            Assert.That(Payload(he).Trigger, Is.EqualTo(TriggerTypes.Contact), "a warhead alone is contact fuzed");
            var spec = Flying(he, fuze);
            Assert.That(spec.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(spec.Standoff_m, Is.EqualTo(20));
            Assert.That(ArmedProximity(spec), Is.EqualTo(20));

            var shaped = Flying(Shaped(kit, LinerShapes.Cone), kit.Fuze(TriggerTypes.Prox));
            Assert.That(ArmedProximity(shaped), Is.EqualTo(50), "suite default");

            Assert.That(ArmedProximity(Flying(he, kit.Fuze(TriggerTypes.Contact, 20))), Is.EqualTo(0), "a contact suite arms no proximity fuze");
            Assert.That(ArmedProximity(Flying(he)), Is.EqualTo(0), "no suite: the warhead's own contact trigger");
        }

        [Test]
        public void ElectronicsFuze_LeavesTheWarheadIntrinsicRangesAlone()
        {
            var kit = OrdnanceTestKit.Bare();
            var prox = kit.Fuze(TriggerTypes.Prox, 20);

            var laser = Flying(kit.Laser(), prox);
            Assert.That(laser.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(ArmedProximity(laser), Is.EqualTo(5000), "the laser fires at its own Detonation Standoff");
            Assert.That(Flying(kit.Laser(), kit.Fuze(TriggerTypes.Contact)).Trigger, Is.EqualTo(TriggerTypes.Prox), "a laser never waits for contact");
            Assert.That(Flying(kit.Laser(), kit.Fuze(TriggerTypes.Timer)).Trigger, Is.EqualTo(TriggerTypes.Timer));

            var bay = Flying(kit.Bay("some-missile", 2, 1000), kit.Fuze(TriggerTypes.Contact));
            Assert.That(ArmedProximity(bay), Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultReleaseRange_m), "the bay releases at its Release Range");

            var aphe = Flying(kit.Part("missile-warhead-aphe", _ => { }), prox);
            Assert.That(aphe.Trigger, Is.EqualTo(TriggerTypes.Depth), "APHE keeps contact plus its fuze delay");
            Assert.That(aphe.FuzeDelay_s, Is.EqualTo(0.001).Within(1e-12));
            Assert.That(ArmedProximity(aphe), Is.EqualTo(0));

            var hesh = Flying(kit.Part("missile-warhead-hesh", _ => { }), prox);
            Assert.That(hesh.Trigger, Is.EqualTo(TriggerTypes.Contact));
            Assert.That(ArmedProximity(hesh), Is.EqualTo(0));
        }

        [Test]
        public void OlderDesign_WithNoElectronicsFuze_FliesWithTheWarheadsOwnTrigger()
        {
            // A warhead built before the fuze moved (trigger and standoff on the payload) with an old suite (no trigger).
            var oldWarhead = new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 11, 10, 0.1, 10, 180, 25);
            var oldSuite = JsonConvert.DeserializeObject<ElectronicsSuite>(
                JsonConvert.SerializeObject(new ElectronicsSuite((int)GuidanceTypes.Passive, (int)MissileTargetClass.Ship), Settings), Settings)!;
            var json = JObject.Parse(JsonConvert.SerializeObject(oldSuite, Settings));
            json.Remove("Trigger");
            json.Remove("ProximityStandoff_m");
            oldSuite = JsonConvert.DeserializeObject<ElectronicsSuite>(json.ToString(), Settings)!;
            Assert.That(oldSuite.Trigger, Is.Null);

            var spec = MissileWarheadSpec.FromPayload(oldWarhead, oldSuite);
            Assert.That(spec.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(ArmedProximity(spec), Is.EqualTo(25));

            // A new suite's fuze drives the old warhead.
            var newSuite = new ElectronicsSuite((int)GuidanceTypes.Passive, (int)MissileTargetClass.Ship, (int)TriggerTypes.Prox, 12);
            Assert.That(ArmedProximity(MissileWarheadSpec.FromPayload(oldWarhead, newSuite)), Is.EqualTo(12));
            var suiteBack = JsonConvert.DeserializeObject<ElectronicsSuite>(JsonConvert.SerializeObject(newSuite, Settings), Settings)!;
            Assert.That(suiteBack.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That(suiteBack.ProximityStandoff_m, Is.EqualTo(12));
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
            var frag = new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 11, 10, 0.1, 10, 180, 25);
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
                    Warheads = new[] { Spec(Shaped(kit, shape)), Spec(kit.Explosive()) },
                    Seed = 7,
                });
                var kinetic = DamageMissileImpactSink.ToDamageEvents(result, facing, 10).OfType<KineticHit>().ToList();
                Assert.That(kinetic.Count(k => k.ProjectileMaterialKey == MissileImpactBuilder.LinerMaterialKey), Is.EqualTo(1), shape.ToString());
                Assert.That(kinetic.Where(k => k.ProjectileMaterialKey == null), Is.Not.Empty, "fragments keep the engine's default");
            }
        }

        // ---- HE fragments: round steel balls ----

        [Test]
        public void HeFragments_AreRoundSteelBalls_SizedFromTheirMass()
        {
            var kit = OrdnanceTestKit.Bare();
            var he = kit.Part("missile-warhead-he", d =>
            {
                d.ComponentDesignProperties["Frag Mass"].SetValueFromInput(0.02);
                d.ComponentDesignProperties["Frag Count"].SetValueFromInput(40);
            });
            var spec = Spec(he);
            double rho = MissileImpactBuilder.FragmentDensity_kgm3;
            double expected = System.Math.Cbrt(3 * 0.02 / (4 * System.Math.PI * rho));
            Assert.That(MissileImpactBuilder.FragmentRadius_m(0.02), Is.EqualTo(expected).Within(1e-15));
            Assert.That(expected * 2000, Is.EqualTo(16.95).Within(0.01), "a 20 g steel ball is about 17 mm across");

            var fragments = MissileImpactBuilder.BuildFragments(spec, Vector3.Zero, Vector3.UnitX, Vector3.Zero, 3);
            Assert.That(fragments.Sum(f => f.Mass_kg * f.Count), Is.EqualTo(0.8).Within(1e-12));
            foreach (var f in fragments)
            {
                Assert.That(f.Radius_m, Is.EqualTo(expected).Within(1e-15));
                Assert.That(f.Length_m, Is.EqualTo(2 * f.Radius_m).Within(1e-15), "a ball, not a rod: as long as it is wide");
                Assert.That(4.0 / 3 * System.Math.PI * System.Math.Pow(f.Radius_m, 3) * rho, Is.EqualTo(f.Mass_kg).Within(1e-12), "a sphere of its mass");
            }

            // Hits merged for the damage engine stay balls of their (larger) mass.
            var merged = DamageMissileImpactSink.MergeFragmentHits(fragments.Select(f => (f, f.Count)).ToList(), 4);
            Assert.That(merged, Has.Count.EqualTo(4));
            foreach (var m in merged)
            {
                Assert.That(m.Radius_m, Is.EqualTo(MissileImpactBuilder.FragmentRadius_m(m.Mass_kg)).Within(1e-15));
                Assert.That(m.Length_m, Is.EqualTo(2 * m.Radius_m).Within(1e-15));
            }

            // The template shows the ball's diameter from the same formula.
            if (!kit.Faction.TryGetDataBlob<Pulsar4X.Factions.FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionTechDB));
            var designer = new ComponentDesigner(kit.Info.Data.ComponentTemplates["missile-warhead-he"], kit.Info.Data,
                factionTechDB);
            designer.ComponentDesignProperties["Frag Mass"].SetValueFromInput(0.02);
            Assert.That(designer.ComponentDesignProperties["Frag Diameter"].Value, Is.EqualTo(expected * 2000).Within(1e-3));
        }

        // ---- target class ----

        [Test]
        public void TargetClass_FromTheElectronicsSuite_DecidesWhatTheMissileMayBeLaunchedAt()
        {
            var kit = OrdnanceTestKit.Quickstart();
            kit.Info.Data.Unlock("missile-electronics-suite");
            var seeker = kit.Part("missile-electronics-suite", d => d.ComponentDesignProperties["Target Class"].SetValueFromInput((int)MissileTargetClass.Missile));
            Assert.That(seeker.GetAttribute<ElectronicsSuite>().TargetClass, Is.EqualTo(MissileTargetClass.Missile));

            var interceptor = kit.Missile("interceptor", 10, (kit.Srb(), 1), (kit.Explosive(), 1), (seeker, 1));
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
