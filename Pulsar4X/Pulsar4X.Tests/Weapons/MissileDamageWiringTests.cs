using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Missile detonations reach <see cref="Game.Damage"/>: the translation of body, blast, fragments and jets into
    /// damage events, a detonation during a guidance tick damaging a real ship, and the payload template and save shapes.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MissileDamageWiringTests
    {
        static readonly ShipFacing NoseX = new(Vector3.UnitX, ShipFacing.FacingSource.Default);

        static MissileWarheadSpec Frag()
            => MissileWarheadSpec.FromPayload(new OrdnanceExplosivePayload((int)TriggerTypes.Contact, 14, 8, 0.1, 40, 60));

        static MissileDetonationResult Detonation(MissileDetonationTrigger trigger, Vector3 offset, Vector3 relVel, Vector3 facing,
            MissileWarheadSpec warhead, int count = 1)
        {
            return MissileImpactBuilder.Build(new MissileDetonationContext
            {
                MissileEntityId = 9,
                TargetEntityId = 10,
                LaunchedByEntityId = 11,
                MissileCount = count,
                Trigger = trigger,
                DetonationOffset_m = offset,
                MissDistance_m = offset.Length(),
                RelativeVelocity_ms = relVel,
                Facing = facing,
                MissileMass_kg = 250,
                MissileRadius_m = 0.2,
                MissileLength_m = 1.6,
                Warheads = new[] { warhead },
                Seed = MissileImpactBuilder.MakeSeed(9, 1000),
            });
        }

        // ---- translation ----

        [Test]
        public void ContactBurst_GivesBody_Blast_AndEveryFragmentThatReachesTheShip()
        {
            // 11 m off a 10 m target on +X, closing along -X, warhead cone pointing at the target.
            var d = Detonation(MissileDetonationTrigger.Contact, new Vector3(11, 0, 0), new Vector3(-3000, 0, 0), -Vector3.UnitX, Frag());
            var events = DamageMissileImpactSink.ToDamageEvents(d, NoseX, 10);

            var kinetic = events.OfType<KineticHit>().ToList();
            var blasts = events.OfType<BlastHit>().ToList();
            Assert.That(blasts, Has.Count.EqualTo(1));
            Assert.That(blasts[0].YieldJ, Is.EqualTo(8 * MissileImpactBuilder.TntJoulesPerKg));
            Assert.That(blasts[0].StandoffM, Is.EqualTo(1).Within(1e-9));
            Assert.That(blasts[0].Impact.Direction, Is.EqualTo(new Vec3d(-1, 0, 0)));

            var body = kinetic[0];
            Assert.That(body.MassKg, Is.EqualTo(250));
            Assert.That(body.ProjectileRadiusM, Is.EqualTo(0.2));
            Assert.That(body.RelativeVelocityMs, Is.EqualTo(new Vec3d(-3000, 0, 0)));
            Assert.That(body.Impact.EntryM, Is.EqualTo(new Vec3d(11, 0, 0)));
            Assert.That(body.Impact.Direction, Is.EqualTo(new Vec3d(-1, 0, 0)));
            Assert.That(body.SourceId, Is.EqualTo("11"));

            // All 40 fragments of a cone aimed at a target this close hit; they merge into the per-target cap, mass kept.
            Assert.That(kinetic, Has.Count.EqualTo(1 + DamageMissileImpactSink.MaxFragmentHitsPerTarget));
            Assert.That(kinetic.Skip(1).Sum(k => k.MassKg), Is.EqualTo(4).Within(1e-9));
        }

        [Test]
        public void ProximityBurst_ConeAwayFromTheShip_DeliversNothing()
        {
            // 40 m out on +Y, cone pointing further away, no closing speed: no fragment comes back, and the 6 m blast
            // reach does not get to a hull 30 m away.
            var d = Detonation(MissileDetonationTrigger.Proximity, new Vector3(0, 40, 0), Vector3.Zero, Vector3.UnitY, Frag());
            Assert.That(d.Fragments, Is.Not.Empty);
            Assert.That(DamageMissileImpactSink.ToDamageEvents(d, NoseX, 10), Is.Empty);
        }

        [Test]
        public void ProximityBurst_ConeAtTheShip_HitsWithFragmentsButNoBody()
        {
            var d = Detonation(MissileDetonationTrigger.Proximity, new Vector3(0, 40, 0), Vector3.Zero, -Vector3.UnitY, Frag());
            var events = DamageMissileImpactSink.ToDamageEvents(d, NoseX, 10);

            Assert.That(events.OfType<BlastHit>(), Is.Empty);
            Assert.That(events, Is.Not.Empty);
            Assert.That(events, Has.All.InstanceOf<KineticHit>());
            Assert.That(events.Cast<KineticHit>().All(k => k.MassKg == 0.1), Is.True, "fragments only, no body");
            foreach (var hit in events)
                Assert.That(DamageMissileImpactSink.LineHitsSphere(new Vector3(0, 40, 0),
                    new Vector3(hit.Impact.Direction.X, hit.Impact.Direction.Y, 0), 10), Is.True);
        }

        [Test]
        public void ShapedCharge_GivesOneThinJet()
        {
            var shaped = MissileWarheadSpec.FromPayload(new OrdnanceShapedPayload((int)TriggerTypes.Contact, 5, 2, 40, 80, 2));
            var d = Detonation(MissileDetonationTrigger.Proximity, new Vector3(20, 0, 0), new Vector3(-100, 0, 0), -Vector3.UnitX, shaped);
            var events = DamageMissileImpactSink.ToDamageEvents(d, NoseX, 10);

            var jet = d.ShapedJets.Single();
            var hits = events.OfType<KineticHit>().ToList();
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].MassKg, Is.EqualTo(jet.Mass_kg));
            Assert.That(hits[0].ProjectileRadiusM, Is.EqualTo(jet.Radius_m));
            Assert.That(hits[0].RelativeVelocityMs.X, Is.EqualTo(jet.RelativeVelocity_ms.X));
            Assert.That(events.OfType<BlastHit>(), Is.Empty, "2 kg TNT reaches about 3.8 m: the hull is 10 m off");
        }

        [Test]
        public void Salvo_RepeatsEveryHitPerMissile_AndTurnsIntoTheShipFrame()
        {
            var one = Detonation(MissileDetonationTrigger.Contact, new Vector3(11, 0, 0), new Vector3(-3000, 0, 0), -Vector3.UnitX, Frag());
            var three = Detonation(MissileDetonationTrigger.Contact, new Vector3(11, 0, 0), new Vector3(-3000, 0, 0), -Vector3.UnitX, Frag(), 3);
            // Body and blast repeat per missile; the fragments of all three merge into one capped set with 3x the mass.
            var oneEvents = DamageMissileImpactSink.ToDamageEvents(one, NoseX, 10);
            var threeEvents = DamageMissileImpactSink.ToDamageEvents(three, NoseX, 10);
            Assert.That(threeEvents.OfType<BlastHit>().Count(), Is.EqualTo(3));
            Assert.That(threeEvents.OfType<KineticHit>().Count(k => k.MassKg == 250), Is.EqualTo(3));
            var oneFragments = oneEvents.OfType<KineticHit>().Where(k => k.MassKg != 250).ToList();
            var threeFragments = threeEvents.OfType<KineticHit>().Where(k => k.MassKg != 250).ToList();
            Assert.That(threeFragments, Has.Count.EqualTo(DamageMissileImpactSink.MaxFragmentHitsPerTarget));
            Assert.That(threeFragments.Sum(k => k.MassKg), Is.EqualTo(3 * oneFragments.Sum(k => k.MassKg)).Within(1e-9));

            // Nose along world +Y: world -X travel comes in from port, ship-frame +Y.
            var noseY = new ShipFacing(Vector3.UnitY, ShipFacing.FacingSource.Default);
            var body = (KineticHit)DamageMissileImpactSink.ToDamageEvents(one, noseY, 10)[0];
            Assert.That(body.Impact.Direction.X, Is.EqualTo(0).Within(1e-12));
            Assert.That(body.Impact.Direction.Y, Is.EqualTo(1).Within(1e-12));
            Assert.That(body.RelativeVelocityMs.Length, Is.EqualTo(3000).Within(1e-9));
        }

        // ---- a real ship ----

        static (Game game, Entity faction, ShipDesign design, Entity planet) Quickstart()
        {
            ModsState.RefreshModsList("Data");
            var mods = ModsState.AvailableMods;
            var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
            var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
            var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
            Assert.That(created, Is.Not.Null);
            var (game, faction) = (created!.Value.game, created.Value.faction);
            game.Settings.EnforceSingleThread = true;
            game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
            var planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                .First(c => c.FactionOwnerID == faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
            return (game, faction, design, planet);
        }

        [Test]
        public void GuidanceTick_ContactDetonation_DamagesTheShipThroughGameDamage()
        {
            var (game, faction, design, planet) = Quickstart();
            var ship = ShipFactory.CreateShip(design, faction, planet, "Missile Target");
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            float healthBefore = parts.AllComponents.Values.Sum(c => c.HealthPercent);
            DateTime now = ship.StarSysDateTime;
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 targetPos = positionDB.AbsolutePosition;

            // A missile that was 20 km out along +X five seconds ago and is now on the target: the closest-approach
            // check of this tick finds a contact.
            var guidance = new MissileGuidanceDB
            {
                TargetId = ship.Id,
                LaunchedById = -1,
                LaunchTime = now - TimeSpan.FromSeconds(60),
                Phase = MissileGuidancePhase.Terminal,
                BodyRadius_m = 0.2,
                BodyLength_m = 1.6,
                Facing = -Vector3.UnitX,
                HasSample = true,
                LastSampleTime = now - TimeSpan.FromSeconds(5),
                LastMissilePosition_m = targetPos + new Vector3(20_000, 0, 0),
                LastTargetPosition_m = targetPos,
            };
            guidance.Warheads.Add(Frag());
            var missile = Entity.Create();
            missile.FactionOwnerID = faction.Id;
            if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            ship.Manager!.AddEntity(missile, new List<BaseDataBlob>
            {
                (PositionDB)shipPositionDB.Clone(),
                MassVolumeDB.NewFromMassAndVolume(250, 0.2),
                new ProjectileInfoDB(-1, 1),
                new NameDB("Missile", faction.Id, "Missile"),
                guidance,
            });

            var sink = new RecordingSink(new DamageMissileImpactSink(game));
            MissileImpactSinks.Register(game, sink);
            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(sink.Results, Has.Count.EqualTo(1));
            Assert.That(sink.Results[0].Trigger, Is.EqualTo(MissileDetonationTrigger.Contact));
            Assert.That(sink.Results[0].DetonationOffset_m.Length(), Is.EqualTo(sink.Results[0].MissDistance_m).Within(1e-6));
            Assert.That(missile.IsValid, Is.False, "the missile is spent");
            bool damaged = !ship.IsValid || (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Sum(c => c.HealthPercent) < healthBefore;
            Assert.That(damaged, Is.True, "a 4 km/s, 250 kg missile with 8 kg of TNT damages the ship");
        }

        [Test]
        public void UnregisteredGame_SendsDetonationsToGameDamage()
        {
            var (game, _, _, _) = Quickstart();
            Assert.That(MissileImpactSinks.For(game), Is.InstanceOf<DamageMissileImpactSink>());
        }

        sealed class RecordingSink : IMissileImpactSink
        {
            readonly IMissileImpactSink _inner;
            public readonly List<MissileDetonationResult> Results = new();

            public RecordingSink(IMissileImpactSink inner) { _inner = inner; }

            public void OnMissileDetonation(MissileDetonationResult result)
            {
                Results.Add(result);
                _inner.OnMissileDetonation(result);
            }
        }

        // ---- payload template and save ----

        static (Entity faction, FactionDataStore data, FactionTechDB techs) PayloadFaction()
        {
            var store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
            new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            var faction = FactionFactory.CreateBasicFaction(game, "Payloads", "PL", 0);
            faction.FactionOwnerID = faction.Id;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            foreach (var id in OrdnanceTestKit.WarheadTemplates)
                data.Unlock(id);
            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            return (faction, data, factionTechDB);
        }

        static ComponentDesign PayloadDesign(string templateId)
        {
            var (faction, data, techs) = PayloadFaction();
            var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, techs);
            designer.Name = "payload-" + templateId;
            ComponentDesigner.StartResearched = true;
            try { return designer.CreateDesign(faction); }
            finally { ComponentDesigner.StartResearched = false; }
        }

        [Test]
        public void ShapedChargeTemplate_BuildsAShapedPayload_WithItsLinerAndMass()
        {
            var design = PayloadDesign("missile-warhead-shaped");
            Assert.That(design.AttributesByType.ContainsKey(typeof(OrdnanceExplosivePayload)), Is.False);
            var shaped = (OrdnanceShapedPayload)design.AttributesByType[typeof(OrdnanceShapedPayload)];

            // Template defaults: 10 kg explosive, liner radius 10 mm, cone height 10 mm, 3 mm thick copper.
            Assert.That(shaped.LinerRadius_mm, Is.EqualTo(10));
            Assert.That(shaped.LinerDepth_mm, Is.EqualTo(10));
            Assert.That(shaped.LinerThickness_mm, Is.EqualTo(3));
            Assert.That(shaped.TntEquivalentMass, Is.GreaterThan(0));
            double linerKg = 3 * Math.PI * 10 * Math.Sqrt(200) * 8940 / 1e9;
            Assert.That(shaped.Mass, Is.EqualTo(10 + linerKg).Within(1e-6));

            var spec = MissileWarheadSpec.FromPayload(shaped);
            Assert.That(spec.LinerThickness_m, Is.EqualTo(0.003).Within(1e-12));
            Assert.That(MissileImpactBuilder.BuildShapedJet(spec, Vector3.Zero, Vector3.UnitX, Vector3.Zero), Is.Not.Null);
        }

        [Test]
        public void SubmunitionTemplate_BuildsWithAStringDesignId()
        {
            var design = PayloadDesign("missile-warhead-submunitions");
            var sub = (OrdnanceSubmunitionsPayload)design.AttributesByType[typeof(OrdnanceSubmunitionsPayload)];
            Assert.That(sub.DesignId, Is.EqualTo(""));
            Assert.That(sub.Count, Is.EqualTo(4));
            Assert.That(MissileWarheadSpec.FromPayload(sub).Kind, Is.EqualTo(MissileWarheadKind.Submunitions));
        }

        static JsonSerializerSettings SaveSettings() => new()
        {
            TypeNameHandling = TypeNameHandling.Objects,
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            ContractResolver = new NonPublicResolver(),
        };

        [Test]
        public void Payloads_RoundTripThroughTheSaveSettings_AndOldExplosiveSavesStillLoad()
        {
            var shaped = new OrdnanceShapedPayload((int)TriggerTypes.Prox, 5, 2, 40, 80, 2);
            var back = (OrdnanceShapedPayload)JsonConvert.DeserializeObject<IComponentDesignAttribute>(
                JsonConvert.SerializeObject(shaped, typeof(IComponentDesignAttribute), SaveSettings()), SaveSettings())!;
            Assert.That((back.Trigger, back.Mass, back.TntEquivalentMass, back.LinerRadius_mm, back.LinerDepth_mm, back.LinerThickness_mm),
                Is.EqualTo((TriggerTypes.Prox, 5.0, 2.0, 40.0, 80.0, 2.0)));

            string assembly = typeof(OrdnanceExplosivePayload).Assembly.GetName().Name!;
            string old = "{\"$type\":\"Pulsar4X.Weapons.OrdnanceExplosivePayload, " + assembly + "\",\"Trigger\":2,\"Mass\":5.0,"
                         + "\"ExposiveTnTEQMass\":2.0,\"FragMass\":0.1,\"FragCount\":30.0,\"FragCone\":180.0}";
            var explosive = (OrdnanceExplosivePayload)JsonConvert.DeserializeObject<IComponentDesignAttribute>(old, SaveSettings())!;
            Assert.That((explosive.Trigger, explosive.Mass, explosive.TntEquivalentMass, explosive.FragmentMass, explosive.FragmentCount, explosive.FragmentConeAngle),
                Is.EqualTo((TriggerTypes.Prox, 5.0, 2.0, 0.1, 30.0, 180.0)));
        }
    }
}
