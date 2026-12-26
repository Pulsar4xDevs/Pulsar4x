using System;
using System.Collections.Generic;
using System.Linq;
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
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Builds missile parts from the basemod templates (<c>missile-srb</c>, <c>missile-liquid-engine</c>, the <c>missile-warhead-*</c> warheads and the
    /// <c>missile-electronics-suite</c> that carries the fuze) and ordnance designs from them, for one faction; and a quickstart game with a missile in flight, for the MIRV and BPL tests.
    /// </summary>
    internal sealed class OrdnanceTestKit
    {
        public readonly Game Game;
        public readonly Entity Faction;
        public readonly FactionInfoDB Info;
        readonly FactionDataStore _data;
        readonly FactionTechDB _techs;
        int _n;

        /// <summary>The six warhead templates the old <c>missile-payload</c> was split into.</summary>
        public static readonly string[] WarheadTemplates =
        {
            "missile-warhead-he", "missile-warhead-shaped", "missile-warhead-laser",
            "missile-warhead-submunitions", "missile-warhead-aphe", "missile-warhead-hesh",
        };

        OrdnanceTestKit(Game game, Entity faction)
        {
            Game = game;
            Faction = faction;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Info = factionInfoDB;
            _data = Info.Data;
            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            _techs = factionTechDB;
            foreach (var id in WarheadTemplates)
                _data.Unlock(id);
            _data.Unlock("missile-srb");
            _data.Unlock("missile-liquid-engine");
            _data.Unlock("missile-electronics-suite");
        }

        /// <summary>A one-system game with a bare faction: enough for designs.</summary>
        public static OrdnanceTestKit Bare()
        {
            var store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
            new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            var faction = FactionFactory.CreateBasicFaction(game, "Ordnance", "ORD", 0);
            faction.FactionOwnerID = faction.Id;
            return new OrdnanceTestKit(game, faction);
        }

        public ShipDesign ShipDesign = null!;
        public Entity Planet = null!;

        /// <summary>The warp-tech quickstart (seed 12345), single threaded, simple damage engine.</summary>
        public static OrdnanceTestKit Quickstart()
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
            var kit = new OrdnanceTestKit(game, faction);
            kit.ShipDesign = kit.Info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
            kit.Planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                .First(c => c.FactionOwnerID == faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
            return kit;
        }

        /// <summary>A second faction this kit's faction is hostile to.</summary>
        public Entity Enemy(string name = "Enemy")
        {
            var enemy = FactionFactory.CreateBasicFaction(Game, name, name.Substring(0, 2).ToUpperInvariant(), 0);
            enemy.FactionOwnerID = enemy.Id;
            Info.Stances[enemy.Id] = Pulsar4X.Api.FactionStance.Hostile;
            return enemy;
        }

        /// <summary>
        /// A ship of the quickstart design at the colony planet, owned by <paramref name="owner"/>. Built for this kit's
        /// faction (a bare faction has no fuel unlocked) and then handed over: targeting reads only the owner id.
        /// </summary>
        public Entity Ship(Entity owner, string name)
        {
            var ship = ShipFactory.CreateShip(ShipDesign, Faction, Planet, name);
            ship.FactionOwnerID = owner.Id;
            return ship;
        }

        public ComponentDesign Part(string templateId, Action<ComponentDesigner> set)
        {
            var designer = new ComponentDesigner(_data.ComponentTemplates[templateId], _data, _techs);
            set(designer);
            designer.Name = templateId + "-" + (++_n);
            ComponentDesigner.StartResearched = true;
            try { return designer.CreateDesign(Faction); }
            finally { ComponentDesigner.StartResearched = false; }
        }

        /// <summary>A 5 kg solid rocket booster (template default), 4 km/s exhaust.</summary>
        public ComponentDesign Srb() => Part("missile-srb", _ => { });

        /// <summary>A 5 kg expendable liquid engine (template default): throttleable and restartable, 4.8 km/s exhaust.</summary>
        public ComponentDesign LiquidEngine() => Part("missile-liquid-engine", _ => { });

        /// <summary>10 kg of explosive and ten 0.1 kg steel balls: 11 kg, 11 / 1500 m^3. Contact unless an electronics suite sets a fuze.</summary>
        public ComponentDesign Explosive() => Part("missile-warhead-he", _ => { });

        /// <summary>An electronics suite (dumbfire) whose fuze is <paramref name="trigger"/>, with a proximity standoff of <paramref name="standoff_m"/>.</summary>
        public ComponentDesign Fuze(TriggerTypes trigger, double standoff_m = 50, MissileTargetClass targetClass = MissileTargetClass.Ship)
            => Part("missile-electronics-suite", d =>
            {
                d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)trigger);
                d.ComponentDesignProperties["Proximity Standoff"].SetValueFromInput(standoff_m);
                d.ComponentDesignProperties["Target Class"].SetValueFromInput((int)targetClass);
            });

        /// <summary>A submunition bay: structure a tenth of the capacity, volume the capacity at 500 kg/m^3.</summary>
        public ComponentDesign Bay(string childId, int count, double capacity_kg, double retargetRadius_m = 50_000) => Part("missile-warhead-submunitions", d =>
        {
            d.ComponentDesignProperties["Submunition Count"].SetValueFromInput(count);
            d.ComponentDesignProperties["Bay Capacity"].SetValueFromInput(capacity_kg);
            d.ComponentDesignProperties["Retarget Radius"].SetValueFromInput(retargetRadius_m);
            d.ComponentDesignProperties["Submunition Type"].SetValueFromString(childId);
        });

        /// <summary>A bomb-pumped laser with the template defaults (1 kt, 8 rods, 5 km standoff, 50 km reach).</summary>
        public ComponentDesign Laser() => Part("missile-warhead-laser", _ => { });

        public OrdnanceDesign Missile(string name, double fuel_kg, params (ComponentDesign design, int count)[] parts)
            => new(Info, name, fuel_kg, parts.ToList(), null, true);

        public OrdnanceDesign Missile(string id, string name, double fuel_kg, params (ComponentDesign design, int count)[] parts)
            => new(Info, name, fuel_kg, parts.ToList(), id, true);

        /// <summary>
        /// A missile entity of <paramref name="design"/> in flight at <paramref name="target"/>: it was
        /// <paramref name="startOffset_m"/> from the target five seconds ago and is on the target now, flying straight,
        /// so the next guidance tick runs the fuze check over that line. Fuzes armed from the design's warheads.
        /// </summary>
        public Entity MissileInFlight(OrdnanceDesign design, Entity target, Vector3 startOffset_m, int nestingLevel = 0)
        {
            DateTime now = target.StarSysDateTime;
            if (!target.TryGetDataBlob<PositionDB>(out var targetPos)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 velocity = -startOffset_m / 5;
            var guidance = new MissileGuidanceDB
            {
                TargetId = target.Id,
                LaunchedById = -1,
                LaunchTime = now - TimeSpan.FromSeconds(60),
                Phase = MissileGuidancePhase.Terminal,
                BodyRadius_m = MissileBody.BodyRadius_m(MissileBody.ComputeVolume_m3(design)),
                BodyLength_m = MissileBody.BodyLength_m(MissileBody.ComputeVolume_m3(design)),
                Facing = Vector3.Normalise(velocity),
                HasSample = true,
                LastSampleTime = now - TimeSpan.FromSeconds(5),
                LastMissilePosition_m = targetPos.AbsolutePosition + startOffset_m,
                LastTargetPosition_m = targetPos.AbsolutePosition,
                NestingLevel = nestingLevel,
                TargetClass = design.TargetClass,
                DesignId = design.UniqueID ?? "",
            };
            guidance.Warheads.AddRange(MissileWarheadSpec.FromComponents(design.Components));
            MissileProcessor.ArmFuzes(guidance, double.PositiveInfinity, velocity.Length());

            var missile = Entity.Create();
            missile.FactionOwnerID = Faction.Id;
            var position = (PositionDB)targetPos.Clone();
            target.Manager!.AddEntity(missile, new List<BaseDataBlob>
            {
                position,
                MassVolumeDB.NewFromMassAndVolume(design.WetMass, MissileBody.ComputeVolume_m3(design)),
                new ProjectileInfoDB(-1, 1),
                new NameDB("Missile", Faction.Id, design.Name),
                new NewtonMoveDB(position.Parent!, velocity),
                guidance,
                new Pulsar4X.Sensors.SensorProfileDB(),
            });
            // As a launched missile (MissileProcessor.CreateMissile): seen by the sunlight off its body.
            if (!missile.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Sensors.SensorProfileDB));
            Pulsar4X.Sensors.SensorProfileTools.UpdateReflectionProfile(sensorProfileDB,
                Pulsar4X.Sensors.SensorProfileTools.Illuminators(target.Manager), now);
            return missile;
        }
    }

    /// <summary>Records every detonation and passes it on.</summary>
    internal sealed class RecordingImpactSink : IMissileImpactSink
    {
        readonly IMissileImpactSink _inner;
        public readonly List<MissileDetonationResult> Results = new();

        public RecordingImpactSink(IMissileImpactSink inner) { _inner = inner; }

        public void OnMissileDetonation(MissileDetonationResult result)
        {
            Results.Add(result);
            _inner.OnMissileDetonation(result);
        }
    }
}
