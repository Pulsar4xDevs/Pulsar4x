using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Energy;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    /// <summary>The ship-design write surface: save (create/update), delete, obsolete. The
    /// interactive designer runs client-side; the server resolves the referenced component/armor
    /// ids, recalculates and validates on save.</summary>
    [TestFixture]
    public class ApiShipDesignTests : ApiTestBase
    {
        private FactionInfoDB Info(PlayerSession session)
            => _game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

        /// <summary>Unlock the full catalogue (incl. armor) and register one component design the
        /// ship can be built from; returns (componentDesignId, armorId).</summary>
        private (string ComponentId, string ArmorId) SetUpDesignData(PlayerSession session)
        {
            var info = Info(session);
            var data = info.Data;
            foreach (var id in data.LockedComponentTemplates.Keys.ToList())
                data.Unlock(id);
            foreach (var uniqueId in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                data.Unlock(uniqueId);
            foreach (var id in data.LockedTechs.Keys.ToList())
                data.Unlock(id);
            foreach (var id in data.Techs.Keys.ToList())
                data.IncrementTechLevel(id);
            foreach (var id in data.LockedArmor.Keys.ToList())
                data.Unlock(id);

            Assert.That(data.Armor, Is.Not.Empty, "expected armor blueprints in the mod data");
            string armorId = data.Armor.ContainsKey("plastic-armor") ? "plastic-armor" : data.Armor.Keys.First();

            // Register a component design through the same seam the client uses.
            foreach (var templateId in data.ComponentTemplates.Keys.ToList())
            {
                var result = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                    session.FactionId, templateId, "Ship Part", Array.Empty<DesignerInput>()));
                if (!result.Accepted) continue;

                var component = info.ComponentDesigns.Values.First(d => d.Name == "Ship Part");
                return (component.UniqueID, armorId);
            }

            Assert.Inconclusive("no component template in the test mod data evaluates cleanly");
            return ("", "");
        }

        [Test]
        public void SaveShipDesign_creates_and_then_updates_in_place()
        {
            var session = Connect();
            var (componentId, armorId) = SetUpDesignData(session);
            var info = Info(session);

            var create = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Test Class",
                new[] { new ShipComponentCount(componentId, 2) }, armorId, 3, IsObsolete: false));
            Assert.That(create.Accepted, Is.True, create.RejectionReason);

            var design = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Test Class");
            Assert.That(design, Is.Not.Null, "expected the design registered on the faction");
            Assert.That(design!.MassPerUnit, Is.GreaterThan(0), "expected recalculated mass");
            Assert.That(design.IsValid, Is.False, "a single non-propulsion component can't make a valid ship");
            Assert.That(info.IndustryDesigns.ContainsKey(design.UniqueID), Is.True,
                "a registered design is constructible by industry");
            Assert.That(design.DesignVersion, Is.EqualTo(0));
            Assert.That(ShipDesignEdit.IsPrototype(design), Is.True,
                "never built (DesignVersion 0), so the design is a prototype and is edited in place");

            var update = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, design.UniqueID, "Test Class II",
                new[] { new ShipComponentCount(componentId, 4) }, armorId, 5, IsObsolete: false, ArmorTopBottom: 2));
            Assert.That(update.Accepted, Is.True, update.RejectionReason);

            Assert.That(info.ShipDesigns.Values.Count(d => d.Name.StartsWith("Test Class")), Is.EqualTo(1),
                "updating must edit the design in place, not duplicate it");
            var updated = info.ShipDesigns[design.UniqueID];
            Assert.That(updated.Name, Is.EqualTo("Test Class II"));
            Assert.That(updated.Components.Single().count, Is.EqualTo(4));
            Assert.That((updated.Armor.thickness, updated.ArmorTopBottomMm), Is.EqualTo((5f, 2f)));
            Assert.That(updated.MassPerUnit, Is.GreaterThan(design.MassPerUnit / 2), "mass recalculated from new counts");
        }

        [Test]
        public void DeleteShipDesign_removes_it_and_obsolete_marks_it()
        {
            var session = Connect();
            var (componentId, armorId) = SetUpDesignData(session);
            var info = Info(session);

            _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Keeper", new[] { new ShipComponentCount(componentId, 1) }, armorId, 3, false));
            _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Goner", new[] { new ShipComponentCount(componentId, 1) }, armorId, 3, false));

            var keeper = info.ShipDesigns.Values.First(d => d.Name == "Keeper");
            var goner = info.ShipDesigns.Values.First(d => d.Name == "Goner");

            var delete = _server.SubmitCommand(session, new DeleteShipDesignCommand(session.FactionId, goner.UniqueID));
            Assert.That(delete.Accepted, Is.True, delete.RejectionReason);
            Assert.That(info.ShipDesigns.ContainsKey(goner.UniqueID), Is.False);

            var obsolete = _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, keeper.UniqueID));
            Assert.That(obsolete.Accepted, Is.True, obsolete.RejectionReason);
            Assert.That(info.ShipDesigns[keeper.UniqueID].IsObsolete, Is.True);
        }

        [Test]
        public void SaveShipDesign_rejects_bad_references()
        {
            var session = Connect();
            var (componentId, armorId) = SetUpDesignData(session);

            var noName = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, " ", Array.Empty<ShipComponentCount>(), armorId, 3, false));
            Assert.That(noName.Accepted, Is.False);

            var badArmor = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Name", Array.Empty<ShipComponentCount>(), "no-such-armor", 3, false));
            Assert.That(badArmor.Accepted, Is.False);

            var badComponent = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Name", new[] { new ShipComponentCount("no-such-component", 1) }, armorId, 3, false));
            Assert.That(badComponent.Accepted, Is.False);

            var badDesignId = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, "no-such-design", "Name", new[] { new ShipComponentCount(componentId, 1) }, armorId, 3, false));
            Assert.That(badDesignId.Accepted, Is.False);
        }

        [Test]
        public void SaveShipDesign_persists_tanker_role_onto_spawned_hull()
        {
            var session = Connect();
            var (componentId, armorId) = SetUpDesignData(session);
            var info = Info(session);

            var create = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Tank Class",
                new[] { new ShipComponentCount(componentId, 1) }, armorId, 3,
                IsObsolete: false, Tanker: true));
            Assert.That(create.Accepted, Is.True, create.RejectionReason);

            var design = info.ShipDesigns.Values.First(d => d.Name == "Tank Class");
            Assert.That(design.Tanker, Is.True);
            Assert.That(new ShipInfoDB(design).Tanker, Is.True,
                "spawn copies the class Tanker flag onto ShipInfoDB");

            var update = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, design.UniqueID, "Tank Class",
                new[] { new ShipComponentCount(componentId, 1) }, armorId, 3,
                IsObsolete: false, Tanker: false));
            Assert.That(update.Accepted, Is.True, update.RejectionReason);
            Assert.That(info.ShipDesigns[design.UniqueID].Tanker, Is.False);
        }

        /// <summary>Newtonian MoveTo does not need a warp drive, so a hull with thrust, a reactor,
        /// and a battery is a valid design. Dropping every engine leaves a satellite or station, also valid;
        /// dropping the reactor is invalid.</summary>
        [Test]
        public void SaveShipDesign_accepts_a_newtonian_design_with_no_warp_drive()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);

            string engineId = CreatePart(session, "conventional-engine", "Newton Engine");
            string reactorId = CreatePart(session, "reactor", "Newton Reactor");
            string batteryId = CreatePart(session, "battery-bank", "Newton Battery");

            var engine = info.ComponentDesigns[engineId];
            var reactor = info.ComponentDesigns[reactorId];
            var battery = info.ComponentDesigns[batteryId];
            Assert.That(engine.HasAttribute<WarpDriveAtb>(), Is.False);
            Assert.That(reactor.HasAttribute<WarpDriveAtb>(), Is.False);
            Assert.That(battery.HasAttribute<WarpDriveAtb>(), Is.False);
            Assert.That(engine.HasAttribute<NewtonionThrustAtb>(), Is.True);
            Assert.That(reactor.HasAttribute<EnergyGenerationAtb>(), Is.True);
            Assert.That(battery.HasAttribute<EnergyStoreAtb>(), Is.True);

            var save = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Newton Hull",
                new[]
                {
                    new ShipComponentCount(engineId, 1),
                    new ShipComponentCount(reactorId, 1),
                    new ShipComponentCount(batteryId, 1),
                },
                armorId, 1, IsObsolete: false));
            Assert.That(save.Accepted, Is.True, save.RejectionReason);

            var design = info.ShipDesigns.Values.Single(d => d.Name == "Newton Hull");
            Assert.That(design.IsValid, Is.True, "a newtonian hull with power is valid without a warp drive");
            Assert.That(design.TryGetComponentsByAttribute<WarpDriveAtb>(out _), Is.False);
            Assert.That(design.TryGetComponentsByAttribute<NewtonionThrustAtb>(out _), Is.True);

            var noEngines = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "No Engines",
                new[]
                {
                    new ShipComponentCount(reactorId, 1),
                    new ShipComponentCount(batteryId, 1),
                },
                armorId, 1, IsObsolete: false));
            Assert.That(noEngines.Accepted, Is.True, noEngines.RejectionReason);
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "No Engines").IsValid, Is.True,
                "a design with no engines is a satellite or station");

            var noPower = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "No Power",
                new[]
                {
                    new ShipComponentCount(engineId, 1),
                    new ShipComponentCount(batteryId, 1),
                },
                armorId, 1, IsObsolete: false));
            Assert.That(noPower.Accepted, Is.True, noPower.RejectionReason);
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "No Power").IsValid, Is.False,
                "energy generation is still required");
        }

        [TestCase(1, 100, 20, false, true, false)]
        [TestCase(0, 100, 20, false, false, false)]
        [TestCase(1, 0, 20, false, false, false)]
        [TestCase(1, 100, 0, false, false, false)]
        [TestCase(1, 100, 20, true, true, false)]
        [TestCase(1, 100, 20, false, false, true)]
        [TestCase(1, 100, 20, true, true, true)]
        [TestCase(2, double.MaxValue, 20, false, false, false)]
        public void Solar_ship_save_and_shipyard_choices_use_positive_solar_capability(
            int panelCount, double area, double efficiency, bool includeReactor, bool expectedValid, bool malformedCompanion)
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            string engine = CreatePart(session, "conventional-engine", "Solar Ship Engine");
            string battery = CreatePart(session, "battery-bank", "Solar Ship Battery");
            string solar = CreatePart(session, "solarArray", "Solar Ship Panel");
            Info(session).ComponentDesigns[solar].AttributesByType[typeof(EnergySolarGenerationAtb)] =
                new EnergySolarGenerationAtb(550, 300, efficiency, efficiency * 0.5, area);
            var parts = new List<ShipComponentCount> { new(engine, 1), new(battery, 1), new(solar, panelCount) };
            if (malformedCompanion)
            {
                string bad = CreatePart(session, "solarArray", "Malformed Solar Companion");
                Info(session).ComponentDesigns[bad].AttributesByType[typeof(EnergySolarGenerationAtb)] =
                    new EnergySolarGenerationAtb(550, 300, 20, 10, double.NaN);
                parts.Add(new ShipComponentCount(bad, 1));
            }
            if (includeReactor)
                parts.Add(new ShipComponentCount(CreatePart(session, "reactor", "Mixed Solar Reactor"), 1));
            var save = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null,
                "Solar Hull", parts, armorId, 1, false));
            Assert.That(save.Accepted, Is.True, save.RejectionReason);
            var info = Info(session);
            var design = info.ShipDesigns.Values.Single(d => d.Name == "Solar Hull");
            Assert.That(design.IsValid, Is.EqualTo(expectedValid));

            var faction = _game.Factions[session.FactionId];
            var species = SpeciesFactory.CreateSpeciesHuman(faction, _game.GlobalManager);
            var planet = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<Pulsar4X.Names.NameDB>());
            var colony = ColonyFactory.CreateColony(faction, species, planet, initialPopulation: 9_000_000);
            colony.SetDataBlob(new IndustryAbilityDB("solar-yard", new IndustryAbilityDB.ProductionLine
            {
                Name = "Solar Test Yard", MaxVolume = double.MaxValue,
                IndustryTypeRates = { ["ship-assembly"] = 10 },
            }));
            var choices = _projector.ProjectEntity(colony, session.FactionId).GetView<IndustryView>()!
                .ProductionLines.Single().Constructibles;
            Assert.That(choices.Any(d => d.DesignId == design.UniqueID), Is.EqualTo(expectedValid));
            if (expectedValid)
            {
                var queue = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id,
                    "solar-yard", design.UniqueID, 1, false, false));
                Assert.That(queue.Accepted, Is.True, queue.RejectionReason);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SaveShipDesign_pushes_fresh_shipyard_choices_without_a_tick(bool overSlip)
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var faction = _game.Factions[session.FactionId];
            var species = SpeciesFactory.CreateSpeciesHuman(faction, _game.GlobalManager);
            var planet = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<Pulsar4X.Names.NameDB>());
            var colony = ColonyFactory.CreateColony(faction, species, planet, initialPopulation: 9_000_000);
            colony.SetDataBlob(new IndustryAbilityDB("test-yard", new IndustryAbilityDB.ProductionLine
            {
                Name = "Test Yard",
                MaxVolume = overSlip ? 0 : double.MaxValue,
                IndustryTypeRates = { ["ship-assembly"] = 10 },
            }));
            string engineId = CreatePart(session, "conventional-engine", "Yard Engine");
            string reactorId = CreatePart(session, "reactor", "Yard Reactor");
            string batteryId = CreatePart(session, "battery-bank", "Yard Battery");
            var parts = new[]
            {
                new ShipComponentCount(engineId, 1),
                new ShipComponentCount(reactorId, 1),
                new ShipComponentCount(batteryId, 1),
            };
            var received = new List<GameEventEnvelope>();
            using var subscription = _server.Subscribe(session, received.Add);
            received.Clear();
            var before = _game.TimePulse.GameGlobalDateTime;

            var save = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Fresh Yard Hull", parts, armorId, 1, false));
            Assert.That(save.Accepted, Is.True, save.RejectionReason);
            var design = Info(session).ShipDesigns.Values.Single(d => d.Name == "Fresh Yard Hull");
            var pushed = received.LastOrDefault(e => e.Entity?.Id == colony.Id)?.Entity;
            Assert.That(pushed, Is.Not.Null, "saving a faction design must refresh the colony's cached industry view");
            var item = pushed!.GetView<IndustryView>()!.ProductionLines.Single().Constructibles
                .Single(d => d.DesignId == design.UniqueID);
            Assert.That(item.Name, Is.EqualTo("Fresh Yard Hull"));
            Assert.That(item.OverSlip, Is.EqualTo(overSlip), "slip limits must still apply");

            received.Clear();
            var update = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, design.UniqueID, "Renamed Yard Hull", parts, armorId, 1, false));
            Assert.That(update.Accepted, Is.True, update.RejectionReason);
            pushed = received.LastOrDefault(e => e.Entity?.Id == colony.Id)?.Entity;
            Assert.That(pushed, Is.Not.Null);
            Assert.That(pushed!.GetView<IndustryView>()!.ProductionLines.Single().Constructibles
                .Single(d => d.DesignId == design.UniqueID).Name, Is.EqualTo("Renamed Yard Hull"));

            received.Clear();
            var invalid = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, design.UniqueID, "No Power Yard Hull",
                new[] { parts[0], parts[2] }, armorId, 1, false));
            Assert.That(invalid.Accepted, Is.True, invalid.RejectionReason);
            pushed = received.LastOrDefault(e => e.Entity?.Id == colony.Id)?.Entity;
            Assert.That(pushed, Is.Not.Null);
            Assert.That(pushed!.GetView<IndustryView>()!.ProductionLines.Single().Constructibles
                .Any(d => d.DesignId == design.UniqueID), Is.False, "invalid designs must stay excluded");
            Assert.That(_game.TimePulse.GameGlobalDateTime, Is.EqualTo(before), "no tick or reload is needed");
        }

        /// <summary>The designer's Copy Design saves its draft with no design id. That must create a
        /// separate design and leave the source untouched.</summary>
        [Test]
        public void SaveShipDesign_with_no_id_copies_without_touching_the_source()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Copy Engine");
            string reactorId = CreatePart(session, "reactor", "Copy Reactor");

            var original = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Source Hull",
                new[] { new ShipComponentCount(engineId, 1) }, armorId, 1, IsObsolete: false));
            Assert.That(original.Accepted, Is.True, original.RejectionReason);
            var source = info.ShipDesigns.Values.Single(d => d.Name == "Source Hull");
            int before = info.ShipDesigns.Count;

            var copy = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Source Hull copy",
                new[] { new ShipComponentCount(engineId, 1), new ShipComponentCount(reactorId, 1) },
                armorId, 2, IsObsolete: false));
            Assert.That(copy.Accepted, Is.True, copy.RejectionReason);

            Assert.That(info.ShipDesigns.Count, Is.EqualTo(before + 1));
            var copied = info.ShipDesigns.Values.Single(d => d.Name == "Source Hull copy");
            Assert.That(copied.UniqueID, Is.Not.EqualTo(source.UniqueID));
            Assert.That(info.ShipDesigns[source.UniqueID].Name, Is.EqualTo("Source Hull"));
            Assert.That(info.ShipDesigns[source.UniqueID].Components.Count, Is.EqualTo(1));
            Assert.That(info.ShipDesigns[source.UniqueID].Armor.thickness, Is.EqualTo(1f));
            Assert.That(copied.Components.Count, Is.EqualTo(2));
        }

        /// <summary>Designer drag-and-drop reorder: the order is the design's front-to-back layout, so a
        /// reordered save must keep it on the server and when the design is opened again (Clone).</summary>
        [Test]
        public void SaveShipDesign_keeps_a_drag_and_drop_reordered_component_list()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Order Engine");
            string reactorId = CreatePart(session, "reactor", "Order Reactor");

            var create = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, "Ordered Hull",
                new[] { new ShipComponentCount(engineId, 1), new ShipComponentCount(reactorId, 2), new ShipComponentCount(engineId, 3) },
                armorId, 1, IsObsolete: false));
            Assert.That(create.Accepted, Is.True, create.RejectionReason);
            var saved = info.ShipDesigns.Values.Single(d => d.Name == "Ordered Hull");

            // What the designer does: open the design (a clone), drag the last row onto the first, save by id.
            var editing = saved.Clone(info).Components;
            Assert.That(Pulsar4X.Client.ShipDesignUi.MoveItem(editing, 2, 0), Is.True);
            var update = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, saved.UniqueID, "Ordered Hull",
                editing.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList(),
                armorId, 1, IsObsolete: false));
            Assert.That(update.Accepted, Is.True, update.RejectionReason);

            var expected = new[] { (engineId, 3), (engineId, 1), (reactorId, 2) };
            Assert.That(info.ShipDesigns[saved.UniqueID].Components.Select(c => (c.design.UniqueID, c.count)),
                Is.EqualTo(expected), "server keeps the dropped order");
            Assert.That(info.ShipDesigns[saved.UniqueID].Clone(info).Components.Select(c => (c.design.UniqueID, c.count)),
                Is.EqualTo(expected), "reopening the design in the designer shows the same order");
        }

        // ----- copy on save (Jon, 11 Dec 2026): a prototype design is one never built (DesignVersion 0, the
        // designer's "P"). A design that has been built is kept, and an edit becomes a new design. -----

        private ShipDesign SaveNew(PlayerSession session, string name, IReadOnlyList<ShipComponentCount> parts, string armorId,
            float thickness = 1, bool tanker = false, int builtVersion = 0)
        {
            var result = _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, null, name, parts, armorId, thickness, IsObsolete: false, Tanker: tanker));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            var design = Info(session).ShipDesigns.Values.Single(d => d.Name == name);
            Assert.That(design.DesignVersion, Is.EqualTo(0), "a new design starts as a prototype");
            // What building ships from it does (ShipFactory sets 1 on the first build).
            design.DesignVersion = builtVersion;
            return design;
        }

        private CommandResult SaveOver(PlayerSession session, ShipDesign design, string name, IReadOnlyList<ShipComponentCount> parts,
            string armorId, float thickness, bool obsolete = false, bool tanker = false)
            => _server.SubmitCommand(session, new SaveShipDesignCommand(
                session.FactionId, design.UniqueID, name, parts, armorId, thickness, obsolete, tanker));

        private static (string Name, (string, int)[] Parts, List<(ComponentDesign, int)> List, string Armor, float Thickness,
            bool Obsolete, bool Tanker, bool Valid, long Mass, int Version) Snapshot(ShipDesign d)
            => (d.Name, d.Components.Select(c => (c.design.UniqueID, c.count)).ToArray(), d.Components,
                d.Armor.type.UniqueID, d.Armor.thickness, d.IsObsolete, d.Tanker, d.IsValid, d.MassPerUnit, d.DesignVersion);

        private static void AssertUnchanged(ShipDesign d, (string Name, (string, int)[] Parts, List<(ComponentDesign, int)> List,
            string Armor, float Thickness, bool Obsolete, bool Tanker, bool Valid, long Mass, int Version) before)
        {
            Assert.That(d.DesignVersion, Is.EqualTo(before.Version));
            Assert.That(d.Name, Is.EqualTo(before.Name));
            Assert.That(d.Components.Select(c => (c.design.UniqueID, c.count)), Is.EqualTo(before.Parts));
            Assert.That(d.Components, Is.SameAs(before.List), "the original keeps its own component list");
            Assert.That(d.Armor.type.UniqueID, Is.EqualTo(before.Armor));
            Assert.That(d.Armor.thickness, Is.EqualTo(before.Thickness));
            Assert.That(d.IsObsolete, Is.EqualTo(before.Obsolete));
            Assert.That(d.Tanker, Is.EqualTo(before.Tanker));
            Assert.That(d.IsValid, Is.EqualTo(before.Valid));
            Assert.That(d.MassPerUnit, Is.EqualTo(before.Mass));
        }

        [TestCase(1)]
        [TestCase(3)]
        public void SaveShipDesign_editing_a_built_design_makes_a_copy_and_keeps_the_original(int version)
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Kept Engine");
            string reactorId = CreatePart(session, "reactor", "Kept Reactor");
            string batteryId = CreatePart(session, "battery-bank", "Kept Battery");
            var original = SaveNew(session, "Kept Hull",
                new[] { new ShipComponentCount(engineId, 1), new ShipComponentCount(reactorId, 1), new ShipComponentCount(batteryId, 1) },
                armorId, builtVersion: version);
            Assert.That(ShipDesignEdit.IsPrototype(original), Is.False);
            Assert.That(original.IsValid, Is.True);
            var before = Snapshot(original);
            int count = info.ShipDesigns.Count;

            var save = SaveOver(session, original, "Kept Hull Mk2",
                new[] { new ShipComponentCount(reactorId, 1), new ShipComponentCount(engineId, 2) }, armorId, 2, tanker: true);
            Assert.That(save.Accepted, Is.True, save.RejectionReason);

            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count + 1), "the edit is a new design");
            Assert.That(info.ShipDesigns[original.UniqueID], Is.SameAs(original));
            AssertUnchanged(original, before);
            var copy = info.ShipDesigns.Values.Single(d => d.Name == "Kept Hull Mk2");
            Assert.That(copy.UniqueID, Is.Not.EqualTo(original.UniqueID));
            Assert.That(copy.DesignVersion, Is.EqualTo(0), "the copy is a new prototype, not built");
            Assert.That(original.DesignVersion, Is.EqualTo(version));
            Assert.That(copy.Components.Select(c => (c.design.UniqueID, c.count)), Is.EqualTo(new[] { (reactorId, 1), (engineId, 2) }));
            Assert.That(copy.Armor.thickness, Is.EqualTo(2f));
            Assert.That(copy.Tanker, Is.True);
            Assert.That(copy.IsObsolete, Is.False);
            Assert.That(copy.IsValid, Is.False, "validity is computed for the copy: no battery");
            Assert.That(info.IndustryDesigns.ContainsKey(copy.UniqueID), Is.True, "the copy is registered like any new design");
        }

        [Test]
        public void SaveShipDesign_editing_a_never_built_design_stays_in_place_rename_included()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Proto Engine");
            var design = SaveNew(session, "Proto Hull", new[] { new ShipComponentCount(engineId, 1) }, armorId);
            Assert.That(ShipDesignEdit.IsPrototype(design), Is.True);
            int count = info.ShipDesigns.Count;

            var rename = SaveOver(session, design, "Proto Hull B", new[] { new ShipComponentCount(engineId, 3) }, armorId, 2, tanker: true);
            Assert.That(rename.Accepted, Is.True, rename.RejectionReason);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count), "a prototype is edited in place, rename included");
            Assert.That(info.ShipDesigns[design.UniqueID], Is.SameAs(design));
            Assert.That(design.Name, Is.EqualTo("Proto Hull B"));
            Assert.That(design.Components.Single().count, Is.EqualTo(3));
            Assert.That(design.Armor.thickness, Is.EqualTo(2f));
            Assert.That(design.Tanker, Is.True);
            Assert.That(design.DesignVersion, Is.EqualTo(0));
        }

        /// <summary>End to end: building a ship from a prototype design sets its version to 1, and a later edit of
        /// that design saves a copy.</summary>
        [Test]
        public void SaveShipDesign_after_a_ship_is_built_from_the_design_an_edit_makes_a_copy()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Built Engine");
            var design = SaveNew(session, "Built Hull", new[] { new ShipComponentCount(engineId, 1) }, armorId);
            int count = info.ShipDesigns.Count;

            var planet = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.HasDataBlob<MassVolumeDB>());
            ShipFactory.CreateShip(design, _game.Factions[session.FactionId], planet, "Built Hull I");
            Assert.That(design.DesignVersion, Is.EqualTo(1), "the first build sets version 1");
            Assert.That(ShipDesignEdit.IsPrototype(design), Is.False);

            var save = SaveOver(session, design, "Built Hull", new[] { new ShipComponentCount(engineId, 2) }, armorId, 1);
            Assert.That(save.Accepted, Is.True, save.RejectionReason);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count + 1));
            Assert.That(design.Components.Single().count, Is.EqualTo(1), "the built design is kept");
            var copy = info.ShipDesigns.Values.Single(d => d.Name == "Built Hull copy");
            Assert.That(copy.Components.Single().count, Is.EqualTo(2));
            Assert.That(copy.DesignVersion, Is.EqualTo(0));
        }

        [Test]
        public void SaveShipDesign_copy_names_are_unique()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Name Engine");
            var original = SaveNew(session, "Named Hull", new[] { new ShipComponentCount(engineId, 1) }, armorId, builtVersion: 1);
            SaveNew(session, "Other Hull", new[] { new ShipComponentCount(engineId, 1) }, armorId);
            int count = info.ShipDesigns.Count;

            Assert.That(SaveOver(session, original, "Named Hull Mk2", new[] { new ShipComponentCount(engineId, 1) }, armorId, 1).Accepted);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count + 1), "a rename of a built design is a copy");
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "Named Hull Mk2").UniqueID, Is.Not.EqualTo(original.UniqueID),
                "the copy takes the typed name");

            Assert.That(SaveOver(session, original, "Named Hull", new[] { new ShipComponentCount(engineId, 2) }, armorId, 1).Accepted);
            Assert.That(SaveOver(session, original, "Named Hull", new[] { new ShipComponentCount(engineId, 3) }, armorId, 1).Accepted);
            Assert.That(SaveOver(session, original, "Other Hull", new[] { new ShipComponentCount(engineId, 4) }, armorId, 1).Accepted);

            Assert.That(info.ShipDesigns[original.UniqueID].Name, Is.EqualTo("Named Hull"));
            Assert.That(info.ShipDesigns[original.UniqueID].Components.Single().count, Is.EqualTo(1));
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "Named Hull copy").Components.Single().count, Is.EqualTo(2));
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "Named Hull copy 2").Components.Single().count, Is.EqualTo(3));
            Assert.That(info.ShipDesigns.Values.Single(d => d.Name == "Other Hull copy").Components.Single().count, Is.EqualTo(4));
            Assert.That(info.ShipDesigns.Values.GroupBy(d => d.Name).All(g => g.Count() == 1), Is.True, "no two designs share a name");
        }

        [Test]
        public void SaveShipDesign_obsolete_only_or_no_change_stays_in_place()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Flag Engine");
            var parts = new[] { new ShipComponentCount(engineId, 1) };
            var design = SaveNew(session, "Flag Hull", parts, armorId, 1, tanker: true, builtVersion: 2);
            int count = info.ShipDesigns.Count;

            var same = SaveOver(session, design, "Flag Hull", parts, armorId, 1, tanker: true);
            Assert.That(same.Accepted, Is.True, same.RejectionReason);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count), "no change: no duplicate");
            Assert.That(design.DesignVersion, Is.EqualTo(2));

            var obsolete = SaveOver(session, design, "Flag Hull", parts, armorId, 1, obsolete: true, tanker: true);
            Assert.That(obsolete.Accepted, Is.True, obsolete.RejectionReason);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count), "obsolete is a flag, set in place");
            Assert.That(info.ShipDesigns[design.UniqueID].IsObsolete, Is.True);

            var tanker = SaveOver(session, design, "Flag Hull", parts, armorId, 1, obsolete: true, tanker: false);
            Assert.That(tanker.Accepted, Is.True, tanker.RejectionReason);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count + 1), "the tanker role is a design change");
            Assert.That(info.ShipDesigns[design.UniqueID].Tanker, Is.True);
            var copy = info.ShipDesigns.Values.Single(d => d.Name == "Flag Hull copy");
            Assert.That(copy.Tanker, Is.False);
            Assert.That(copy.IsObsolete, Is.True, "the copy takes the editor's obsolete flag");
        }

        [Test]
        public void SaveShipDesign_copy_path_still_rejects_bad_references()
        {
            var session = Connect();
            var (_, armorId) = SetUpDesignData(session);
            var info = Info(session);
            string engineId = CreatePart(session, "conventional-engine", "Ref Engine");
            var design = SaveNew(session, "Ref Hull", new[] { new ShipComponentCount(engineId, 1) }, armorId, builtVersion: 1);
            int count = info.ShipDesigns.Count;

            Assert.That(SaveOver(session, design, "Ref Hull", new[] { new ShipComponentCount("no-such-component", 1) }, armorId, 1).Accepted, Is.False);
            Assert.That(SaveOver(session, design, "Ref Hull", new[] { new ShipComponentCount(engineId, 1) }, "no-such-armor", 1).Accepted, Is.False);
            Assert.That(_server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, "no-such-design", "Ref Hull",
                new[] { new ShipComponentCount(engineId, 2) }, armorId, 1, false)).Accepted, Is.False);
            Assert.That(info.ShipDesigns.Count, Is.EqualTo(count), "a rejected save makes no copy");
            Assert.That(info.ShipDesigns[design.UniqueID].Components.Single().count, Is.EqualTo(1));
        }

        private string CreatePart(PlayerSession session, string templateId, string name)
        {
            var result = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                session.FactionId, templateId, name, Array.Empty<DesignerInput>()));
            Assert.That(result.Accepted, Is.True, templateId + ": " + result.RejectionReason);
            return Info(session).ComponentDesigns.Values.First(d => d.Name == name).UniqueID;
        }
    }
}
