using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    /// <summary>Backlog 32 part 1: the per-faction obsolete flag on component and ship designs, the
    /// set-obsolete commands, persistence, and the refusal to start new production of an obsolete design.
    /// See docs/plans/obsolete-designs.md.</summary>
    [TestFixture]
    public class ObsoleteDesignTests : ApiTestBase
    {
        private FactionInfoDB Info(PlayerSession session)
            => _game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

        /// <summary>Unlocks the catalogue and makes one component design and one ship design from it.</summary>
        private (string ComponentId, string ShipId) MakeDesigns(PlayerSession session)
        {
            var data = Info(session).Data;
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
            string armorId = data.Armor.ContainsKey("plastic-armor") ? "plastic-armor" : data.Armor.Keys.First();

            var part = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                session.FactionId, "conventional-engine", "Old Engine", Array.Empty<DesignerInput>()));
            Assert.That(part.Accepted, Is.True, part.RejectionReason);
            var component = Info(session).ComponentDesigns.Values.First(d => d.Name == "Old Engine");
            string componentId = component.UniqueID;
            // Stands in for finishing the design's research, so industry can build it.
            Pulsar4X.Technology.ResearchProcessor.RegisterConstructableDesign(Info(session), component);

            var ship = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null,
                "Old Hull", new[] { new ShipComponentCount(componentId, 1) }, armorId, 1, IsObsolete: false));
            Assert.That(ship.Accepted, Is.True, ship.RejectionReason);
            string shipId = Info(session).ShipDesigns.Values.First(d => d.Name == "Old Hull").UniqueID;
            return (componentId, shipId);
        }

        /// <summary>A colony with a shipyard line "yard" and a parts line "shop" for the component's industry type.</summary>
        private Entity MakeYard(PlayerSession session, string componentId)
        {
            var faction = _game.Factions[session.FactionId];
            var species = SpeciesFactory.CreateSpeciesHuman(faction, _game.GlobalManager);
            var planet = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<Pulsar4X.Names.NameDB>());
            var colony = ColonyFactory.CreateColony(faction, species, planet, initialPopulation: 9_000_000);
            string partType = Info(session).ComponentDesigns[componentId].IndustryTypeID;
            colony.SetDataBlob(new IndustryAbilityDB(new System.Collections.Generic.Dictionary<string, IndustryAbilityDB.ProductionLine>
            {
                ["yard"] = new IndustryAbilityDB.ProductionLine
                {
                    Name = "Test Yard", MaxVolume = double.MaxValue,
                    IndustryTypeRates = { ["ship-assembly"] = 10 },
                },
                ["shop"] = new IndustryAbilityDB.ProductionLine
                {
                    Name = "Test Shop", MaxVolume = double.MaxValue,
                    IndustryTypeRates = { [partType] = 10 },
                },
            }));
            return colony;
        }

        [Test]
        public void Component_command_marks_obsolete_and_back_and_the_snapshot_shows_it()
        {
            var session = Connect();
            var (componentId, _) = MakeDesigns(session);

            var on = _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId));
            Assert.That(on.Accepted, Is.True, on.RejectionReason);
            Assert.That(Info(session).ComponentDesigns[componentId].IsObsolete, Is.True);
            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.Designs
                .Single(d => d.Id == componentId).IsObsolete, Is.True);

            var off = _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId, Obsolete: false));
            Assert.That(off.Accepted, Is.True, off.RejectionReason);
            Assert.That(Info(session).ComponentDesigns[componentId].IsObsolete, Is.False);
            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.Designs
                .Single(d => d.Id == componentId).IsObsolete, Is.False);
        }

        [Test]
        public void Ship_command_marks_obsolete_and_back()
        {
            var session = Connect();
            var (_, shipId) = MakeDesigns(session);
            bool validBefore = Info(session).ShipDesigns[shipId].IsValid;

            var on = _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));
            Assert.That(on.Accepted, Is.True, on.RejectionReason);
            Assert.That(Info(session).ShipDesigns[shipId].IsObsolete, Is.True);

            var off = _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId, Obsolete: false));
            Assert.That(off.Accepted, Is.True, off.RejectionReason);
            Assert.That(Info(session).ShipDesigns[shipId].IsObsolete, Is.False);
            Assert.That(Info(session).ShipDesigns[shipId].IsValid, Is.EqualTo(validBefore),
                "obsolete is its own flag; the build rule is unchanged");
        }

        [Test]
        public void The_design_snapshot_lists_ship_designs_with_their_obsolete_flag_and_drops_a_deleted_one()
        {
            var session = Connect();
            var (_, shipId) = MakeDesigns(session);

            var listed = _projector.ProjectComponentDesigns(session.FactionId)!.ShipDesigns.Single(d => d.Id == shipId);
            Assert.That(listed.Name, Is.EqualTo("Old Hull"));
            Assert.That(listed.IsObsolete, Is.False);
            Assert.That(listed.ComponentCount, Is.EqualTo(1));

            var on = _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));
            Assert.That(on.Accepted, Is.True, on.RejectionReason);
            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.ShipDesigns
                .Single(d => d.Id == shipId).IsObsolete, Is.True);

            var delete = _server.SubmitCommand(session, new DeleteShipDesignCommand(session.FactionId, shipId));
            Assert.That(delete.Accepted, Is.True, delete.RejectionReason);
            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.ShipDesigns.Any(d => d.Id == shipId), Is.False);
        }

        [Test]
        public void A_deleted_ship_design_leaves_the_yards_list_and_cannot_be_queued_but_its_job_keeps_going()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            // A yard only offers a hull that can fly; the test's one-engine hull stands in for one.
            Info(session).ShipDesigns[shipId].IsValid = true;
            var yard = MakeYard(session, componentId);
            ProductionLineView Line() => _projector.ProjectEntity(yard, session.FactionId)!.GetView<IndustryView>()!.ProductionLines.Single(l => l.Id == "yard");
            Assert.That(Line().Constructibles.Select(d => d.DesignId), Does.Contain(shipId));
            var queued = _server.SubmitCommand(session, new QueueIndustryJobCommand(yard.Id, "yard", shipId, 1, false, false));
            Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

            var delete = _server.SubmitCommand(session, new DeleteShipDesignCommand(session.FactionId, shipId));

            Assert.That(delete.Accepted, Is.True, delete.RejectionReason);
            Assert.That(Line().Constructibles.Select(d => d.DesignId), Does.Not.Contain(shipId));
            Assert.That(Line().Jobs.Select(j => j.DesignId), Is.EqualTo(new[] { shipId }), "the hull already ordered is still built");
            Assert.That(_server.SubmitCommand(session, new QueueIndustryJobCommand(yard.Id, "yard", shipId, 1, false, false)).Accepted, Is.False);
        }

        [Test]
        public void A_deleted_component_design_leaves_every_list_and_its_job_ship_and_facility_go_on()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var yard = MakeYard(session, componentId);
            var part = Info(session).ComponentDesigns[componentId];
            ProductionLineView Shop() => _projector.ProjectEntity(yard, session.FactionId)!.GetView<IndustryView>()!.ProductionLines.Single(l => l.Id == "shop");
            Assert.That(_server.SubmitCommand(session, new QueueIndustryJobCommand(yard.Id, "shop", componentId, 1, false, false)).Accepted, Is.True);
            var planet = (yard.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
            var ship = ShipFactory.CreateShip(Info(session).ShipDesigns[shipId], _game.Factions[session.FactionId], planet, "Old Hull I");
            if (!yard.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                yard.SetDataBlob(installed = new ComponentInstancesDB());
            var facility = new Pulsar4X.Components.ComponentInstance(part);
            installed.AddComponentInstance(facility);

            var delete = _server.SubmitCommand(session, new DeleteComponentDesignCommand(session.FactionId, componentId));
            Assert.That(delete.Accepted, Is.True, delete.RejectionReason);

            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.Designs.Any(d => d.Id == componentId), Is.False);
            Assert.That(Shop().Constructibles.Any(d => d.DesignId == componentId), Is.False);
            Assert.That(Shop().Jobs.Select(j => j.DesignId), Is.EqualTo(new[] { componentId }), "what was ordered is still built");
            Assert.That(_server.SubmitCommand(session, new QueueIndustryJobCommand(yard.Id, "shop", componentId, 1, false, false)).Accepted, Is.False);

            // Gone is gone, and an unknown one was never there.
            foreach (var command in new GameCommand[] { new DeleteComponentDesignCommand(session.FactionId, componentId), new SetComponentDesignObsoleteCommand(session.FactionId, componentId, Obsolete: false),
                         new DeleteComponentDesignCommand(session.FactionId, "no-such-part") })
                Assert.That(_server.SubmitCommand(session, command).RejectionReason, Does.EndWith("not found."));

            // The ship design that has it can be saved again; a new one cannot have it.
            var hull = Info(session).ShipDesigns[shipId];
            CommandResult Save(string? id) => _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, id,
                "Old Hull", new[] { new ShipComponentCount(componentId, 1) }, hull.Armor.type.UniqueID, 2, IsObsolete: false));
            Assert.That(Save(null).RejectionReason, Does.Contain("Old Engine was deleted"));
            var saved = Save(shipId);
            Assert.That(saved.Accepted, Is.True, saved.RejectionReason);

            // The sweep leaves what is in use, in the game and in a save.
            Assert.That(Sweep(session), Does.Not.Contain(componentId));
            var loaded = Game.Load(Game.Save(_game));
            Assert.That(loaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
            Assert.That((info.ComponentDesigns[componentId].IsDeleted, info.ComponentDesigns[componentId].IsObsolete), Is.EqualTo((true, true)));
            Assert.That(new GameProjector(loaded).ProjectComponentDesigns(session.FactionId)!.Designs.Any(d => d.Id == componentId), Is.False);

            // The job is finished, given its materials.
            Store(yard, part, 1);
            long before = Stored(yard, part);
            Assert.That(yard.TryGetDataBlob<IndustryAbilityDB>(out var industry), Is.True);
            var job = industry.ProductionLines["shop"].Jobs.Single();
            foreach (string good in job.ResourcesRequiredRemaining.Keys.ToList())
                job.ResourcesRequiredRemaining[good] = 0;
            for (int day = 0; day < 5000 && industry.ProductionLines["shop"].Jobs.Count > 0; day++)
                IndustryTools.ConstructStuff(yard);
            Assert.That((job.NumberCompleted, industry.ProductionLines["shop"].Jobs.Count), Is.EqualTo(((ushort)1, 0)));
            Assert.That(Stored(yard, part), Is.EqualTo(before + 1));

            Assert.That(ship.TryGetDataBlob<ComponentInstancesDB>(out var aboard) && aboard.ComponentsByDesign.ContainsKey(componentId), Is.True);
            Assert.That(installed.AllComponents.Values, Does.Contain(facility));
            Assert.That(facility.Design, Is.SameAs(Info(session).ComponentDesigns[componentId]));
        }

        [Test]
        public void A_deleted_component_design_is_removed_once_nothing_uses_it_and_a_missile_design_is_a_use()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var info = Info(session);
            var missile = new Pulsar4X.Weapons.OrdnanceDesign(info, "Old Missile", 0, new List<(Pulsar4X.Components.ComponentDesign, int)> { (info.ComponentDesigns[componentId], 1) });
            Assert.That(_server.SubmitCommand(session, new DeleteComponentDesignCommand(session.FactionId, componentId)).Accepted, Is.True);
            Assert.That(_server.SubmitCommand(session, new DeleteShipDesignCommand(session.FactionId, shipId)).Accepted, Is.True);

            Assert.That(Sweep(session), Is.Empty);
            info.MissileDesigns.Remove(missile.UniqueID);
            Assert.That(Sweep(session), Is.EqualTo(new[] { componentId }));
        }

        [Test]
        public void Unknown_design_ids_are_a_clear_rejection()
        {
            var session = Connect();
            MakeDesigns(session);

            var part = _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, "no-such-part"));
            Assert.That(part.Accepted, Is.False);
            Assert.That(part.RejectionReason, Is.EqualTo("Component design no-such-part not found."));

            var ship = _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, "no-such-ship"));
            Assert.That(ship.Accepted, Is.False);
            Assert.That(ship.RejectionReason, Is.EqualTo("Ship design no-such-ship not found."));
        }

        [Test]
        public void Obsolete_flags_survive_save_and_load()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId));
            _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));

            string json = Game.Save(_game);
            var loaded = Game.Load(json);

            if (!loaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.ComponentDesigns[componentId].IsObsolete, Is.True);
            Assert.That(info.ShipDesigns[shipId].IsObsolete, Is.True);
            Assert.That(info.IndustryDesigns.ContainsKey(shipId), Is.True, "an obsolete design stays registered");
        }

        [Test]
        public void New_production_of_an_obsolete_design_is_refused_and_allowed_again_after()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);

            _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId));
            _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));

            var choices = _projector.ProjectEntity(colony, session.FactionId).GetView<IndustryView>()!
                .ProductionLines.SelectMany(l => l.Constructibles);
            Assert.That(choices.Single(c => c.DesignId == componentId).IsObsolete, Is.True,
                "the picker still lists it, flagged, so the client can hide or grey it");

            var part = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id, "shop", componentId, 1, false, false));
            Assert.That(part.Accepted, Is.False);
            Assert.That(part.RejectionReason, Is.EqualTo(ObsoleteDesigns.Refusal));
            var ship = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id, "yard", shipId, 1, false, false));
            Assert.That(ship.Accepted, Is.False);
            Assert.That(ship.RejectionReason, Is.EqualTo(ObsoleteDesigns.Refusal));

            _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId, Obsolete: false));
            var again = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id, "shop", componentId, 1, false, false));
            Assert.That(again.Accepted, Is.True, again.RejectionReason);
        }

        [Test]
        public void Engine_side_new_job_order_for_an_obsolete_design_fails()
        {
            var session = Connect();
            var (componentId, _) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            Info(session).ComponentDesigns[componentId].IsObsolete = true;

            var job = new IndustryJob(Info(session), componentId);
            job.InitialiseJob(1, false);
            var order = IndustryOrder2.CreateNewJobOrder(session.FactionId, colony, "shop", job);
            Assert.That(order.IsValidCommand(_game), Is.True);
            order.Execute(colony.StarSysDateTime);

            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            Assert.That(industryAbilityDB.ProductionLines["shop"].Jobs, Is.Empty);
        }

        [Test]
        public void Existing_jobs_and_ships_of_an_obsolete_design_keep_working()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            var faction = _game.Factions[session.FactionId];

            var queued = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id, "shop", componentId, 2, false, false));
            Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var planet = colonyInfoDB.PlanetEntity;
            var built = ShipFactory.CreateShip(Info(session).ShipDesigns[shipId], faction, planet, "Old Hull I");

            _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId));
            _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));

            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var colonyIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var line = colonyIndustryAbilityDB.ProductionLines["shop"];
            var job = line.Jobs.Single(j => j.ItemGuid == componentId);
            var edit = _server.SubmitCommand(session, new EditIndustryJobCommand(colony.Id, "shop", job.JobID, 3, false));
            Assert.That(edit.Accepted, Is.True, edit.RejectionReason);
            Assert.That(line.Jobs.Single(j => j.ItemGuid == componentId).NumberOrdered, Is.EqualTo(3),
                "a job queued before the design went obsolete can still be edited");
            Assert.That(() => IndustryTools.ConstructStuff(colony), Throws.Nothing);
            Assert.That(line.Jobs.Any(j => j.ItemGuid == componentId), Is.True, "the queued job is not dropped");

            Assert.That(built.IsValid, Is.True);
            if (!built.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            Assert.That(shipInfoDB.Design.UniqueID, Is.EqualTo(shipId));
            if (!built.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            Assert.That(componentInstancesDB.ComponentsByDesign.ContainsKey(componentId), Is.True,
                "the built ship still carries its obsolete part");
        }

        /// <summary>Slice 2: the client's toggle commands go through the server, and the production picker's
        /// default filter then leaves the part out of the shop list.</summary>
        [Test]
        public void Ui_toggle_commands_flip_the_flag_and_the_build_pickers_hide_obsolete_designs()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);

            System.Collections.Generic.List<string> Picked(string lineId)
            {
                var line = _projector.ProjectEntity(colony, session.FactionId).GetView<IndustryView>()!
                    .ProductionLines.Single(l => l.Id == lineId);
                return new Pulsar4X.Client.Interface.Widgets.DesignFilterWidget()
                    .Filter(line.Constructibles, Pulsar4X.Client.Interface.Widgets.DesignFilterWidget.DescribeConstructible)
                    .Select(c => c.DesignId).ToList();
            }

            // The test hull is not a valid build, so the yard offers nothing; the ship row filter is covered in ObsoleteDesignUiTests.
            Assert.That(Picked("shop"), Does.Contain(componentId), "a current design is offered");

            var part = _server.SubmitCommand(session, Pulsar4X.Client.ObsoleteDesignUi.ToggleComponent(session.FactionId, componentId, obsolete: false));
            Assert.That(part.Accepted, Is.True, part.RejectionReason);
            var hull = _server.SubmitCommand(session, Pulsar4X.Client.ObsoleteDesignUi.ToggleShip(session.FactionId, shipId, obsolete: false));
            Assert.That(hull.Accepted, Is.True, hull.RejectionReason);
            Assert.That(Info(session).ShipDesigns[shipId].IsObsolete, Is.True);

            Assert.That(Picked("shop"), Does.Not.Contain(componentId));

            _server.SubmitCommand(session, Pulsar4X.Client.ObsoleteDesignUi.ToggleComponent(session.FactionId, componentId, obsolete: true));
            Assert.That(Info(session).ComponentDesigns[componentId].IsObsolete, Is.False, "the toggle marks it current again");
            Assert.That(Picked("shop"), Does.Contain(componentId));
        }

        // ---- Automatic removal (Jon, 7 Dec 2026): an obsolete design goes once nothing uses it ----

        private System.Collections.Generic.List<string> Sweep(PlayerSession session)
            => ObsoleteDesigns.RemoveUnused(_game, _game.Factions[session.FactionId], _game.TimePulse.GameGlobalDateTime);

        private void MarkObsolete(PlayerSession session, string? componentId, string? shipId)
        {
            if (componentId != null)
                Assert.That(_server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId)).Accepted, Is.True);
            if (shipId != null)
                Assert.That(_server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId)).Accepted, Is.True);
        }

        /// <summary>Puts the item in the entity's store, giving it a store of the item's cargo type if it has none.</summary>
        private static void Store(Entity holder, Pulsar4X.Storage.ICargoable item, long units)
        {
            if (!holder.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var storage) || !storage.TypeStores.ContainsKey(item.CargoTypeID))
            {
                storage = new Pulsar4X.Storage.CargoStorageDB(item.CargoTypeID, 1_000_000);
                holder.SetDataBlob(storage);
            }
            Assert.That(Pulsar4X.Storage.CargoMath.AddCargoByUnit(storage, item, units), Is.EqualTo(units));
        }

        private static long Stored(Entity holder, Pulsar4X.Components.ComponentDesign design)
            => Pulsar4X.Storage.CargoMath.GetUnitsStoredByDesign(holder.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)), design, false);

        [Test]
        public void An_unused_obsolete_ship_design_and_its_obsolete_part_are_removed_ship_first()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var part = Info(session).ComponentDesigns[componentId];
            string techId = part.TechID;
            Assert.That(Info(session).Data.Techs.ContainsKey(techId), Is.True);
            MarkObsolete(session, componentId, shipId);

            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId, componentId }), "the ship design frees its part in the same pass");

            var info = Info(session);
            Assert.That(info.ShipDesigns.ContainsKey(shipId), Is.False);
            Assert.That(info.IndustryDesigns.ContainsKey(shipId), Is.False);
            Assert.That(info.ComponentDesigns.ContainsKey(componentId), Is.False);
            Assert.That(info.IndustryDesigns.ContainsKey(componentId), Is.False);
            Assert.That(info.Data.CargoGoods.Contains(componentId), Is.False);
            Assert.That(info.Data.LockedCargoGoods.Contains(componentId), Is.False);
            Assert.That(info.Data.Techs.ContainsKey(techId), Is.False, "its research project goes with it");
            Assert.That(_projector.ProjectComponentDesigns(session.FactionId)!.Designs.Any(d => d.Id == componentId), Is.False);
            Assert.That(Sweep(session), Is.Empty, "nothing left to remove");
        }

        [Test]
        public void Current_designs_are_never_removed()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            Assert.That(Sweep(session), Is.Empty);

            MarkObsolete(session, null, shipId);
            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId }));
            Assert.That(Info(session).ComponentDesigns.ContainsKey(componentId), Is.True, "a current part stays though no design uses it");
        }

        [Test]
        public void A_current_ship_design_keeps_its_obsolete_part()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            MarkObsolete(session, componentId, null);

            Assert.That(Sweep(session), Is.Empty);
            Assert.That(Info(session).ComponentDesigns.ContainsKey(componentId), Is.True);

            MarkObsolete(session, null, shipId);
            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId, componentId }));
        }

        [TestCase("installed")]
        [TestCase("stored")]
        [TestCase("crated")]
        [TestCase("cargo")]
        [TestCase("queued")]
        public void A_copy_of_an_obsolete_part_keeps_it_until_the_copy_is_gone(string where)
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            var part = Info(session).ComponentDesigns[componentId];
            Action takeAway;
            switch (where)
            {
                case "installed":
                {
                    if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                        colony.SetDataBlob(installed = new ComponentInstancesDB());
                    var instance = new Pulsar4X.Components.ComponentInstance(part);
                    installed.AddComponentInstance(instance);
                    takeAway = () => installed.RemoveComponentInstance(instance);
                    break;
                }
                case "stored":
                    Store(colony, part, 2);
                    takeAway = () => Pulsar4X.Storage.CargoMath.RemoveUnitsByDesign(colony.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var colonyCargoStorageDB) ? colonyCargoStorageDB : throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)), part, 2);
                    break;
                case "crated":
                    Store(colony, new Pulsar4X.Components.ComponentInstance(part), 1);
                    Assert.That(Stored(colony, part), Is.EqualTo(1), "one loose instance, as a factory makes it");
                    takeAway = () => Pulsar4X.Storage.CargoMath.RemoveUnitsByDesign(colony.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)), part, 1);
                    break;
                case "cargo":
                {
                    var hold = Entity.Create(session.FactionId);
                    _game.Systems[0].AddEntity(hold, new System.Collections.Generic.List<BaseDataBlob> { new Pulsar4X.Names.NameDB("Hold") });
                    Store(hold, part, 3);
                    takeAway = () => Pulsar4X.Storage.CargoMath.RemoveUnitsByDesign(hold.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var holdCargoStorageDB) ? holdCargoStorageDB : throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)), part, 3);
                    break;
                }
                default:
                {
                    var queued = _server.SubmitCommand(session, new QueueIndustryJobCommand(colony.Id, "shop", componentId, 1, false, false));
                    Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
                    if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
                    string jobId = industryAbilityDB.ProductionLines["shop"].Jobs.Single().JobID;
                    takeAway = () => IndustryTools.CancelExsistingJob(colony, "shop", jobId);
                    break;
                }
            }
            MarkObsolete(session, componentId, shipId);

            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId }), $"the {where} copy keeps the part");
            Assert.That(Info(session).ComponentDesigns.ContainsKey(componentId), Is.True);

            takeAway();
            Assert.That(Sweep(session), Is.EqualTo(new[] { componentId }));
        }

        [Test]
        public void An_obsolete_ship_design_stays_while_a_ship_or_a_job_uses_it()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var planet = colonyColonyInfoDB.PlanetEntity;
            var built = ShipFactory.CreateShip(Info(session).ShipDesigns[shipId], _game.Factions[session.FactionId], planet, "Old Hull I");
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var yard = industryAbilityDB.ProductionLines["yard"];
            var job = new IndustryJob(Info(session), shipId);
            job.InitialiseJob(1, false);
            yard.Jobs.Add(job);
            MarkObsolete(session, componentId, shipId);

            Assert.That(Sweep(session), Is.Empty, "the ship and the job keep the design, and the design keeps its part");

            built.Destroy();
            Assert.That(Sweep(session), Is.Empty, "the job still names it");

            yard.Jobs.Clear();
            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId, componentId }));
        }

        [Test]
        public void The_daily_sweep_runs_once_a_day_from_the_hotloop()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            MarkObsolete(session, componentId, shipId);

            new ObsoleteDesignProcessor().ProcessManager(colony.Manager!, 0);

            Assert.That(Info(session).ShipDesigns.ContainsKey(shipId), Is.False);
            Assert.That(Info(session).ComponentDesigns.ContainsKey(componentId), Is.False);
            Assert.That(Info(session).LastObsoleteSweep, Is.EqualTo(colony.StarSysDateTime.Date));
        }

        [Test]
        public void Removal_is_saved_and_a_kept_design_loads_intact()
        {
            var session = Connect();
            var (componentId, shipId) = MakeDesigns(session);
            var colony = MakeYard(session, componentId);
            var part = Info(session).ComponentDesigns[componentId];
            Store(colony, part, 1);
            MarkObsolete(session, componentId, shipId);
            Assert.That(Sweep(session), Is.EqualTo(new[] { shipId }), "the stored crate keeps the part");

            string json = Game.Save(_game);
            var loaded = Game.Load(json);

            if (!loaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.ShipDesigns.ContainsKey(shipId), Is.False, "the removed ship design stays gone");
            Assert.That(info.IndustryDesigns.ContainsKey(shipId), Is.False);
            Assert.That(info.ComponentDesigns.ContainsKey(componentId), Is.True, "the kept part loads");
            Assert.That(info.ComponentDesigns[componentId].IsObsolete, Is.True);
            Assert.That(info.IndustryDesigns.ContainsKey(componentId), Is.True);
            Assert.That(info.Data.Techs.ContainsKey(info.ComponentDesigns[componentId].TechID), Is.True);

            var loadedColony = loaded.Systems[0].GetAllEntitiesWithDataBlob<IndustryAbilityDB>().Single(e => e.Id == colony.Id);
            var loadedPart = info.ComponentDesigns[componentId];
            Assert.That(Stored(loadedColony, loadedPart), Is.EqualTo(1), "the crate loads as the same design");
            if (!loadedColony.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var loadedColonyCargoStorageDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB));
            Pulsar4X.Storage.CargoMath.RemoveUnitsByDesign(loadedColonyCargoStorageDB, loadedPart, 1);
            Assert.That(ObsoleteDesigns.RemoveUnused(loaded, loaded.Factions[session.FactionId], loaded.TimePulse.GameGlobalDateTime),
                Is.EqualTo(new[] { componentId }));

            string again = Game.Save(loaded);
            var reloaded = Game.Load(again);
            if (!reloaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var reloadedInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(reloadedInfo.ComponentDesigns.ContainsKey(componentId), Is.False, "the removed part stays gone");
            Assert.That(reloadedInfo.IndustryDesigns.ContainsKey(componentId), Is.False);
            Assert.That(reloadedInfo.Data.CargoGoods.Contains(componentId), Is.False);
        }
    }
}
