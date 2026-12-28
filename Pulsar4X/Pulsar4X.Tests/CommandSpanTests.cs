using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    public class CommandSpanTests
    {
        private static readonly Game Game = InitializeGame();
        private StarSystem _sys = null!;
        private DateTime _epoch;

        static Game InitializeGame()
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings(), store);
            game.Settings.EnforceSingleThread = true;
            return game;
        }

        [SetUp]
        public void SetUp()
        {
            foreach (var sys in Game.Systems)
                sys.SetActivityStateInternal(SystemActivityState.Stasis);
            _sys = new StarSystem();
            _sys.Initialize(Game, "Sol", -1);
            _epoch = _sys.StarSysDateTime;
        }

        // Reach now comes from the command level (docs/plans/bridge-levels-review.md): a captain is Ship (this body), and a Flag
        // Bridge with a Flag Officer gives Well, System or Sector. These tests were rewritten from the old bridge-span rules.

        [Test]
        public void Of_NoFlagBridge_IsBody()
        {
            var ship = BareShip();
            Assert.AreEqual(CommandSpanKind.Body, CommandSpan.Of(ship));
            var faction = FactionFactory.CreateFaction(Game, "span-" + Guid.NewGuid().ToString("N"));
            var fleet = FleetFactory.Create(_sys, faction.Id, "empty");
            Assert.AreEqual(CommandSpanKind.Body, CommandSpan.Of(fleet));
        }

        [Test]
        public void Of_FlagBridge_IsItsRating()
        {
            var ship = BareShip();
            BridgeTestKit.AttachFlagBridge(ship, FlagReach.Well, officerRank: 0);
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Of(ship));
            BridgeTestKit.AttachFlagBridge(ship, FlagReach.System, officerRank: 0);
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Of(ship));
            BridgeTestKit.AttachFlagBridge(ship, FlagReach.Sector, officerRank: 0);
            Assert.AreEqual(CommandSpanKind.Neighbor, CommandSpan.Of(ship), "Sector surveys the system and one jump");
        }

        [Test]
        public void Of_Fleet_UsesFlagshipNotOtherChild()
        {
            var faction = SpanFaction();
            var flag = BareShip();
            var other = BareShip();
            flag.FactionOwnerID = faction.Id;
            other.FactionOwnerID = faction.Id;
            BridgeTestKit.AttachFlagBridge(flag, FlagReach.Well);
            BridgeTestKit.AttachFlagBridge(other, FlagReach.System);
            var fleet = FleetFactory.Create(_sys, faction.Id, "flotilla");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fdb)) throw new KeyNotFoundException(nameof(FleetDB));
            fdb.AddChild(flag);
            fdb.AddChild(other);
            fdb.FlagShipID = flag.Id;
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Of(fleet));
        }

        [Test]
        public void CreateShip_FromBridgeDesigns_ShipBridgeAndFlagDeck()
        {
            var faction = FactionFactory.CreateFaction(Game, "span-bp-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = info.Data;
            if (data.LockedComponentTemplates.ContainsKey("ship-command"))
                data.Unlock("ship-command");
            if (data.LockedArmor.ContainsKey("plastic-armor"))
                data.Unlock("plastic-armor");
            foreach (var uniqueId in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                data.Unlock(uniqueId);
            foreach (var id in data.LockedTechs.Keys.ToList())
                data.Unlock(id);

            var plain = ComponentDesignFromJson.Create(faction, data, Blueprint(
                "test-ship-bridge", "Ship Command Bridge", flagDeck: 0));
            var combined = ComponentDesignFromJson.Create(faction, data, Blueprint(
                "test-fleet-command", "Fleet Command Bridge", flagDeck: 2));
            var cic = ComponentDesignFromJson.Create(faction, data, Blueprint(
                "test-cic", "Fleet CIC", flagDeck: 2, seat1: OfficerSeatRole.None));

            Assert.That(OfficerSeatsDB.HasCaptainSeat(plain), Is.True);
            Assert.That(CommandGate.IsFlagBridge(plain), Is.False, "Flag Deck None is a plain Command Room");
            Assert.That(OfficerSeatsDB.HasCaptainSeat(combined) && CommandGate.IsFlagBridge(combined), Is.True, "a rated Flag Deck is both");
            Assert.That(ShipCrew.IsBridge(cic), Is.True, "a CIC is a Command Room");
            Assert.That(OfficerSeatsDB.HasCaptainSeat(cic), Is.False, "but no captain runs the ship from it");
            Assert.That(CommandGate.IsFlagBridge(cic), Is.True);

            var sol = TestingUtilities.BasicSol(_sys);
            var plainShip = SpawnWith(faction, info, new[] { plain }, sol, "plain");
            var combinedShip = SpawnWith(faction, info, new[] { combined }, sol, "combined");
            var cicShip = SpawnWith(faction, info, new[] { plain, cic }, sol, "cic");

            Assert.AreEqual(CommandSpanKind.Body, CommandSpan.Of(plainShip));
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Of(combinedShip));
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Of(cicShip));
            if (!combinedShip.TryGetDataBlob<FlagBridgeDB>(out var flagBridgeDB)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
            Assert.That(flagBridgeDB.Rated, Is.EqualTo(FlagReach.System));
            Assert.That(plainShip.HasDataBlob<FlagBridgeDB>(), Is.False);
        }

        [Test]
        public void Expand_BodyWellSystem_OnPlanetTree()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var mars = AddBody(sol, "Mars", 0.64174e24, 3_396_200, 1.524);
            var phobos = AddMoon(mars, "Phobos", 1.07e16, 11_100, 9_376_000);
            bool yes(Entity _) => true;

            var body = CommandSpan.Expand(mars, CommandSpanKind.Body, yes);
            Assert.AreEqual(1, body.Count);
            Assert.AreEqual(mars.Id, body[0].Id);

            var well = CommandSpan.Expand(mars, CommandSpanKind.Well, yes);
            Assert.That(well.Select(e => e.Id), Does.Contain(mars.Id));
            Assert.That(well.Select(e => e.Id), Does.Contain(phobos.Id));
            Assert.That(well.Select(e => e.Id), Does.Not.Contain(sol.Id));

            var system = CommandSpan.Expand(mars, CommandSpanKind.System, yes);
            Assert.AreEqual(mars.Id, system[0].Id);
            Assert.That(system.Select(e => e.Id), Does.Contain(phobos.Id));
            Assert.That(system.Select(e => e.Id), Does.Not.Contain(sol.Id));
        }

        [Test]
        public void Expand_System_Moon_ExcludesParentAndSiblings()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var mercury = AddBody(sol, "Mercury", 0.330e24, 2_440_000, 0.387);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, 1.0);
            var luna = AddMoon(earth, "Luna", 7.346e22, 1_737_000, 384_400_000);
            bool yes(Entity _) => true;

            var system = CommandSpan.Expand(luna, CommandSpanKind.System, yes);
            Assert.AreEqual(1, system.Count);
            Assert.AreEqual(luna.Id, system[0].Id);
            Assert.That(system.Select(e => e.Id), Does.Not.Contain(mercury.Id));
            Assert.That(system.Select(e => e.Id), Does.Not.Contain(earth.Id));
            Assert.That(system.Select(e => e.Id), Does.Not.Contain(sol.Id));
        }

        [Test]
        public void Expand_System_Star_IncludesNestedMoons_WellDoesNot()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, 1.0);
            var luna = AddMoon(earth, "Luna", 7.346e22, 1_737_000, 384_400_000);
            bool yes(Entity _) => true;

            var well = CommandSpan.Expand(sol, CommandSpanKind.Well, yes);
            Assert.That(well.Select(e => e.Id), Does.Contain(earth.Id));
            Assert.That(well.Select(e => e.Id), Does.Not.Contain(luna.Id));

            var system = CommandSpan.Expand(sol, CommandSpanKind.System, yes);
            Assert.AreEqual(sol.Id, system[0].Id);
            Assert.That(system.Select(e => e.Id), Does.Contain(earth.Id));
            Assert.That(system.Select(e => e.Id), Does.Contain(luna.Id));
        }

        [Test]
        public void Fix_NamesTheFlagBridgeAndRank()
        {
            var faction = SpanFaction();
            var captained = BareShip();
            captained.FactionOwnerID = faction.Id;
            BridgeTestKit.SeatCaptain(captained);
            Assert.That(CommandSpan.Fix(captained, CommandSpanKind.Body), Is.Null, "a captain already covers this body");
            Assert.That(CommandSpan.Fix(captained, CommandSpanKind.Well), Does.Contain("Command Room with a Flag Deck rated Well"));
            Assert.That(CommandSpan.Fix(captained, CommandSpanKind.System), Does.Contain("rank 6+"));

            var chairless = BareShip();
            Assert.That(CommandSpan.Fix(chairless, CommandSpanKind.Well), Does.StartWith("Seat a captain first"));

            var flagship = BareShip();
            flagship.FactionOwnerID = faction.Id;
            BridgeTestKit.SeatCaptain(flagship);
            BridgeTestKit.AttachFlagBridge(flagship, FlagReach.System, officerRank: 3);
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(flagship));
            Assert.That(CommandSpan.Fix(flagship, CommandSpanKind.System),
                Is.EqualTo("Reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."));
        }

        [Test]
        public void Describe_NamesWhoRunsTheUnitAndTheLimit()
        {
            var ship = BareShip();
            Assert.That(CommandSpan.Describe(ship), Is.EqualTo("Helm. Empty chair: plot actions."));
            BridgeTestKit.SeatCaptain(ship);
            Assert.That(CommandSpan.Describe(ship), Is.EqualTo("Ship. The captain runs this ship."));
            BridgeTestKit.AttachFlagBridge(ship, FlagReach.System, officerRank: 4);
            Assert.That(CommandSpan.Describe(ship), Does.StartWith("Well. Flag Officer"));
            Assert.That(CommandSpan.Describe(ship), Does.EndWith("limited by Flag Officer rank 4; needs rank 6 for System."));
        }

        [Test]
        public void Effective_ShipInFleet_IsCappedByTheFlagship()
        {
            var faction = SpanFaction();
            var flag = SeatedShip(faction, FlagReach.Well, rank: 6);
            var wide = SeatedShip(faction, FlagReach.System, rank: 6);
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(wide), "alone, nothing caps it");

            var fleet = FleetFactory.Create(_sys, faction.Id, "flotilla");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fdb)) throw new KeyNotFoundException(nameof(FleetDB));
            fdb.AddChild(flag);
            fdb.AddChild(wide);
            fdb.FlagShipID = flag.Id;

            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(wide));
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(flag));
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(fleet));
        }

        [Test]
        public void Effective_ParentCeiling_CapsFlagshipAndSubFleet()
        {
            var faction = SpanFaction();
            var parentFlag = SeatedShip(faction, FlagReach.Well, rank: 6);
            var parent = FleetFactory.Create(_sys, faction.Id, "parent");
            if (!parent.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(parentFlag);
            if (!parent.TryGetDataBlob<FleetDB>(out var parentFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            parentFleetDB.FlagShipID = parentFlag.Id;

            var childFlag = SeatedShip(faction, FlagReach.System, rank: 6);
            var child = FleetFactory.Create(_sys, faction.Id, "child");
            if (!child.TryGetDataBlob<FleetDB>(out var childFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            childFleetDB.AddChild(childFlag);
            if (!child.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = childFlag.Id;

            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(child));
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(childFlag));

            if (!child.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.SetParent(parent);

            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(child), "the sub-fleet is capped");
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(childFlag), "so is its flagship");
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(parent));
        }

        [Test]
        public void Effective_ParentCeiling_LowRankOfTheParentFlagOfficerCaps()
        {
            var faction = SpanFaction();
            var parentFlag = SeatedShip(faction, FlagReach.System, rank: 1);
            var parent = FleetFactory.Create(_sys, faction.Id, "parent");
            if (!parent.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(parentFlag);
            if (!parent.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = parentFlag.Id;

            var ship = SeatedShip(faction, FlagReach.System, rank: 6);
            if (!parent.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.AddChild(ship);

            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(ship));
            Assert.That(CommandSpan.Describe(ship), Does.Contain("limited by the fleet above"));
        }

        [Test]
        public void Effective_FleetWithoutFlag_CapsAtShip_NeverBelow()
        {
            var faction = SpanFaction();
            var flagship = BareShip();
            flagship.FactionOwnerID = faction.Id; // a Ship Bridge with an empty chair: Helm
            var fleet = FleetFactory.Create(_sys, faction.Id, "helm");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetFleetDB.AddChild(flagship);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.FlagShipID = flagship.Id;
            var wide = SeatedShip(faction, FlagReach.System, rank: 6);
            var captain = BareShip();
            captain.FactionOwnerID = faction.Id;
            BridgeTestKit.SeatCaptain(captain);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.AddChild(wide);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.AddChild(captain);

            Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.Helm));
            Assert.That(CommandGate.LevelOf(wide), Is.EqualTo(CommandLevel.Ship), "the fleet caps reach at Ship");
            Assert.That(CommandGate.LevelOf(captain), Is.EqualTo(CommandLevel.Ship), "but never takes a captain below Ship");
        }

        [Test]
        public void Effective_FlagshipLessFleet_ImposesNoCeiling_ButItsAncestorsStillCap()
        {
            var faction = SpanFaction();
            var topFlag = SeatedShip(faction, FlagReach.Well, rank: 6);
            var top = FleetFactory.Create(_sys, faction.Id, "top");
            if (!top.TryGetDataBlob<FleetDB>(out var topFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            topFleetDB.AddChild(topFlag);
            if (!top.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.FlagShipID = topFlag.Id;

            var middle = FleetFactory.Create(_sys, faction.Id, "middle");
            var leafFlag = SeatedShip(faction, FlagReach.System, rank: 6);
            var leaf = FleetFactory.Create(_sys, faction.Id, "leaf");
            if (!leaf.TryGetDataBlob<FleetDB>(out var leafFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            leafFleetDB.AddChild(leafFlag);
            if (!leaf.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = leafFlag.Id;

            if (!leaf.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.SetParent(middle);
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(leaf), "a flagship-less parent alone caps nothing");
            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(leafFlag));

            if (!middle.TryGetDataBlob<FleetDB>(out var middleFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            middleFleetDB.SetParent(top);
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(leaf), "the grandparent still caps");
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(leafFlag));
        }

        [Test]
        public void Effective_ShipDirectlyInAFlagshipLessFleet_IsNotCapped()
        {
            var faction = SpanFaction();
            var ship = SeatedShip(faction, FlagReach.System, rank: 6);
            var fleet = FleetFactory.Create(_sys, faction.Id, "empty-chair");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(ship);

            Assert.AreEqual(CommandSpanKind.System, CommandSpan.Effective(ship));
        }

        [Test]
        public void Effective_CycleInTheFleetTree_Terminates()
        {
            var faction = SpanFaction();
            var aFlag = SeatedShip(faction, FlagReach.Well, rank: 6);
            var a = FleetFactory.Create(_sys, faction.Id, "a");
            if (!a.TryGetDataBlob<FleetDB>(out var aFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            aFleetDB.AddChild(aFlag);
            if (!a.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.FlagShipID = aFlag.Id;
            var bFlag = SeatedShip(faction, FlagReach.System, rank: 6);
            var b = FleetFactory.Create(_sys, faction.Id, "b");
            if (!b.TryGetDataBlob<FleetDB>(out var bFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            bFleetDB.AddChild(bFlag);
            if (!b.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = bFlag.Id;

            if (!a.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.SetParent(b);
            if (!b.TryGetDataBlob<FleetDB>(out var fleetDB4)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB4.SetParent(a);

            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(a));
            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(bFlag));
        }

        [Test]
        public void Effective_Colony_KeepsItsAdminOffice()
        {
            var colony = Entity.Create();
            _sys.AddEntity(colony, new BaseDataBlob[] { new NameDB("c") });
            var admin = new AdminSpaceDB();
            admin.CommanderSeats.Add(new AdminSpaceAbilityState(AdminLevel.Planet, "admin"));
            colony.SetDataBlob(admin);

            Assert.AreEqual(CommandSpanKind.Well, CommandSpan.Effective(colony));
            Assert.AreEqual(CommandLevel.Sector, CommandGate.ParentCeiling(colony));
        }

        Entity SpanFaction() => FactionFactory.CreateFaction(Game, "span-" + Guid.NewGuid().ToString("N"));

        /// <summary>A captained ship with its own Flag Bridge and a Flag Officer of <paramref name="rank"/>.</summary>
        Entity SeatedShip(Entity faction, FlagReach flag, int rank)
        {
            var ship = BareShip();
            ship.FactionOwnerID = faction.Id;
            BridgeTestKit.SeatCaptain(ship);
            BridgeTestKit.AttachFlagBridge(ship, flag, rank);
            return ship;
        }

        static ComponentDesignBlueprint Blueprint(string id, string name, int flagDeck, OfficerSeatRole seat1 = OfficerSeatRole.Captain)
        {
            return new ComponentDesignBlueprint
            {
                UniqueID = id,
                Name = name,
                TemplateId = "ship-command",
                Properties = new List<ComponentDesignBlueprint.Property>
                {
                    new() { Key = "Flag Deck", Value = new JValue(flagDeck) },
                    new() { Key = "Seat 1", Value = new JValue((int)seat1) },
                },
            };
        }

        Entity SpawnWith(Entity faction, FactionInfoDB info, Pulsar4X.Components.ComponentDesign[] parts, Entity parent, string name)
        {
            var armor = info.Data.Armor["plastic-armor"];
            var list = parts.Select(p => (p, 1)).ToList();
            var design = new ShipDesign(info, name, list, (armor, 1f));
            design.Initialise(info);
            return ShipFactory.CreateShip(design, faction, parent, name);
        }

        Entity BareShip()
        {
            var ship = Entity.Create();
            _sys.AddEntity(ship, new BaseDataBlob[] { new ShipInfoDB(), new NameDB("s") });
            return ship;
        }

        Entity AddBody(Entity parent, string name, double mass, double radius_m, double smaAu)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB.MassDry;
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, smaAu, 0, 0, 0, 0, 0, _epoch);
            var ent = Entity.Create();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                new PositionDB(),
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB(name),
            });
            OrbitProcessor.ProcessEntity(ent, _epoch);
            return ent;
        }

        Entity AddMoon(Entity parent, string name, double mass, double radius_m, double sma_m)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = parentMassVolumeDB.MassDry;
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, Distance.MToAU(sma_m), 0, 0, 0, 0, 0, _epoch);
            var ent = Entity.Create();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                new PositionDB(),
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB(name),
            });
            OrbitProcessor.ProcessEntity(ent, _epoch);
            return ent;
        }
    }
}
