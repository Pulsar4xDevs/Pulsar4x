using System;
using System.Linq;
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
            => _game.Factions[session.FactionId].GetDataBlob<FactionInfoDB>();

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
            EntityIDGenerator.NextId = 0;
            Game.EntityIDCounter = 0;
            var loaded = Game.Load(json);

            var info = loaded.Factions[session.FactionId].GetDataBlob<FactionInfoDB>();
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

            Assert.That(colony.GetDataBlob<IndustryAbilityDB>().ProductionLines["shop"].Jobs, Is.Empty);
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
            var planet = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
            var built = ShipFactory.CreateShip(Info(session).ShipDesigns[shipId], faction, planet, "Old Hull I");

            _server.SubmitCommand(session, new SetComponentDesignObsoleteCommand(session.FactionId, componentId));
            _server.SubmitCommand(session, new SetShipDesignObsoleteCommand(session.FactionId, shipId));

            var line = colony.GetDataBlob<IndustryAbilityDB>().ProductionLines["shop"];
            var job = line.Jobs.Single(j => j.ItemGuid == componentId);
            var edit = _server.SubmitCommand(session, new EditIndustryJobCommand(colony.Id, "shop", job.JobID, 3, false));
            Assert.That(edit.Accepted, Is.True, edit.RejectionReason);
            Assert.That(line.Jobs.Single(j => j.ItemGuid == componentId).NumberOrdered, Is.EqualTo(3),
                "a job queued before the design went obsolete can still be edited");
            Assert.That(() => IndustryTools.ConstructStuff(colony), Throws.Nothing);
            Assert.That(line.Jobs.Any(j => j.ItemGuid == componentId), Is.True, "the queued job is not dropped");

            Assert.That(built.IsValid, Is.True);
            Assert.That(built.GetDataBlob<ShipInfoDB>().Design.UniqueID, Is.EqualTo(shipId));
            Assert.That(built.GetDataBlob<ComponentInstancesDB>().ComponentsByDesign.ContainsKey(componentId), Is.True,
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
    }
}
