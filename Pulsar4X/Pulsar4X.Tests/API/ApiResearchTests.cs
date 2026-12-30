using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests
{
    /// <summary>The research read surface (ResearchSnapshot, ResearcherView) and lab commands.</summary>
    [TestFixture]
    public class ApiResearchTests : ApiTestBase
    {
        /// <summary>Unlocks the first locked tech for the session's faction and returns its id.</summary>
        private string UnlockATech(PlayerSession session)
        {
            if (!_game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            string techId = data.LockedTechs.Keys.First();
            data.Unlock(techId);
            return techId;
        }

        /// <summary>Labs are normally spawned on component installation; fabricate one directly.</summary>
        private Entity MakeLab(PlayerSession session, ResearcherDB researcherDB)
        {
            var lab = Entity.Create(session.FactionId);
            _game.Systems[0].AddEntity(lab, new List<BaseDataBlob>
            {
                researcherDB,
                new ActionQueueDB(),
            });
            return lab;
        }

        [Test]
        public void ProjectResearch_returns_categories_and_unlocked_techs()
        {
            var session = Connect();
            string techId = UnlockATech(session);

            var research = _projector.ProjectResearch(session.FactionId);

            Assert.That(research, Is.Not.Null);
            Assert.That(research!.Categories, Is.Not.Empty, "expected tech categories from mod data");
            var categoryIds = research.Categories.Select(c => c.Id).ToList();
            Assert.That(categoryIds, Does.Contain("tech-category-designs"), "Designs is listed: design research is made at run time");
            Assert.That(categoryIds, Does.Contain("tech-category-mining"));
            Assert.That(categoryIds, Does.Not.Contain("tech-category-energy-weapons"), "a category with no tech is hidden");
            var tech = research.Techs.FirstOrDefault(t => t.Id == techId);
            Assert.That(tech, Is.Not.Null, "expected the unlocked tech in the snapshot");
            Assert.That(tech!.IsResearchable, Is.True);
        }

        [Test]
        public void ProjectResearch_Tree_HoldsLockedTechs_AndWhatEachLevelOpens()
        {
            var session = Connect();
            if (!_game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            var research = _projector.ProjectResearch(session.FactionId)!;

            // Every tech, held or locked, once.
            Assert.That(research.Tree.Select(e => e.Id), Is.Unique);
            Assert.That(research.Tree.Count(e => e.Locked), Is.EqualTo(data.LockedTechs.Keys.Count(id => !data.Techs.ContainsKey(id))));
            Assert.That(research.Tree.Count(e => !e.Locked), Is.EqualTo(data.Techs.Count));

            // A tech's Opens are its blueprint's unlocks, level by level, named.
            var source = data.Techs.Values.Concat(data.LockedTechs.Values).First(t => t.Unlocks.Count > 0);
            var entry = research.Tree.Single(e => e.Id == source.UniqueID);
            var expected = source.Unlocks.SelectMany(u => u.Value.Select(id => (u.Key, id))).OrderBy(x => x.Key).ThenBy(x => x.id).ToList();
            Assert.That(entry.Opens.Select(o => (o.Level, o.Id)).OrderBy(x => x.Level).ThenBy(x => x.Id).ToList(), Is.EqualTo(expected));
            Assert.That(entry.Opens.All(o => o.Name.Length > 0), Is.True, "every opened id has a name, or its id");
        }

        [Test]
        public void Research_lab_commands_drive_queue_and_funding_and_push_a_refresh()
        {
            var session = Connect();
            string techId = UnlockATech(session);
            var lab = MakeLab(session, new ResearcherDB(new StubLabDesign()));

            var received = new List<GameEventEnvelope>();
            using var subscription = _server.Subscribe(session, received.Add);
            received.Clear(); // discard the initial connect push

            var addResult = _server.SubmitCommand(session, new AddTechToQueueCommand(lab.Id, techId));
            Assert.That(addResult.Accepted, Is.True, addResult.RejectionReason);

            var view = _projector.ProjectEntity(lab, session.FactionId).GetView<ResearcherView>();
            Assert.That(view, Is.Not.Null, "expected a ResearcherView for the owning faction");
            Assert.That(view!.TechQueue, Does.Contain(techId));

            var fundingResult = _server.SubmitCommand(session, new SetResearchFundingCommand(lab.Id, 3));
            Assert.That(fundingResult.Accepted, Is.True, fundingResult.RejectionReason);
            view = _projector.ProjectEntity(lab, session.FactionId).GetView<ResearcherView>();
            Assert.That(view!.FundingLevel, Is.EqualTo(3));
            // Monthly billing: the lab's cost per month is its daily cost times this game month's days, billed on the 1st.
            var labNow = lab.StarSysDateTime;
            int days = DateTime.DaysInMonth(labNow.Year, labNow.Month);
            Assert.That(view.DaysInMonth, Is.EqualTo(days));
            Assert.That(view.CostPerMonth, Is.EqualTo((decimal)view.CostPerDay.Value * days).Within(0.01m));
            Assert.That(view.NextPayday, Is.EqualTo(new DateTime(labNow.Year, labNow.Month, 1).AddMonths(1)));

            // Instant orders don't raise engine messages; the server itself pushes a refresh of the
            // commanded entity after each accepted command.
            Assert.That(received.Any(e => e.Type == GameEventType.EntityChanged
                                          && e.EntityId == lab.Id
                                          && e.Entity?.GetView<ResearcherView>() != null),
                Is.True, "expected a post-command EntityChanged push carrying the lab's new state");
        }

        [Test]
        public void Research_completion_pushes_the_advanced_lab_queue()
        {
            var session = Connect();
            string techId = UnlockATech(session);

            // Enough output to finish any tech in a single daily research pulse, at no cost.
            var lab = MakeLab(session, new ResearcherDB(new StubLabDesign())
            {
                PointsPerDay = new(int.MaxValue / 2),
                CostPerDay = new(0),
            });

            var queueResult = _server.SubmitCommand(session, new AddTechToQueueCommand(lab.Id, techId));
            Assert.That(queueResult.Accepted, Is.True, queueResult.RejectionReason);

            var received = new List<GameEventEnvelope>();
            using var subscription = _server.Subscribe(session, received.Add);
            received.Clear(); // discard the initial connect push

            // Step past the daily research pulse so the tech completes and is dequeued mid-tick.
            _server.SetTimeControl(session,
                new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromDays(2)));

            if (!lab.TryGetDataBlob<ResearcherDB>(out var labResearcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
            Assert.That(labResearcherDB.TechQueue, Does.Not.Contain(techId),
                "expected the engine to dequeue the completed tech");

            // The completion is dequeued mid-tick with no engine message, so the engine publishes an
            // EntityChanged message that the server turns into a push carrying the advanced queue.
            var push = received.LastOrDefault(e => e.Type == GameEventType.EntityChanged && e.EntityId == lab.Id);
            Assert.That(push, Is.Not.Null, "expected an EntityChanged push for the lab on research completion");
            Assert.That(push!.Entity!.GetView<ResearcherView>()!.TechQueue, Does.Not.Contain(techId));
        }

        [Test]
        public void HiringALabTechnicianIntoAnEmptyLab_RefreshesTheLabAndScientistsWhilePaused()
        {
            var session = Connect();
            var faction = _game.Factions[session.FactionId];
            var system = _game.Systems[0];
            var planet = system.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>().First();
            var species = Entity.Create(session.FactionId);
            system.AddEntity(species, new List<BaseDataBlob> { new Pulsar4X.Names.NameDB("Human") });
            var colony = Pulsar4X.Colonies.ColonyFactory.CreateColony(faction, species, planet, 1_000_000);
            Pulsar4X.People.Recruitment.Refresh(colony, colony.StarSysDateTime);
            if (!colony.TryGetDataBlob<Pulsar4X.People.CandidatePoolDB>(out var pool)) throw new KeyNotFoundException(nameof(Pulsar4X.People.CandidatePoolDB));
            var candidate = pool.Candidates[0];
            var lab = MakeLab(session, new ResearcherDB(new StubLabDesign()) { LocationId = colony.Id });
            var other = MakeLab(session, new ResearcherDB(new StubLabDesign()));

            var received = new List<GameEventEnvelope>();
            using var subscription = _server.Subscribe(session, received.Add);
            received.Clear();

            var hire = _server.SubmitCommand(session, new HireCandidateCommand(colony.Id, candidate.Id, HireRole.LabTechnician));
            Assert.That(hire.Accepted, Is.True, hire.RejectionReason);

            var hired = received.Last(e => e.Type == GameEventType.ResearchChanged).Research!.Scientists.Single(s => s.Name == candidate.Name);
            Assert.That(hired.IsAssigned, Is.True);
            var labPush = received.LastOrDefault(e => e.Type == GameEventType.EntityChanged && e.EntityId == lab.Id);
            Assert.That(labPush?.Entity?.GetView<ResearcherView>()?.ScientistId, Is.EqualTo(hired.Id), "the lab the hire took shows them");

            received.Clear();
            var move = _server.SubmitCommand(session, new AssignScientistCommand(other.Id, hired.Id));
            Assert.That(move.Accepted, Is.True, move.RejectionReason);
            Assert.That(received.Any(e => e.Type == GameEventType.ResearchChanged), Is.True);
            var left = received.LastOrDefault(e => e.Type == GameEventType.EntityChanged && e.EntityId == lab.Id);
            Assert.That(left, Is.Not.Null, "the lab left behind is refreshed");
            Assert.That(left!.Entity!.GetView<ResearcherView>()!.ScientistId, Is.Null);

            received.Clear();
            var dismissed = _server.SubmitCommand(session, new DismissCommanderCommand(hired.Id));
            Assert.That(dismissed.Accepted, Is.True, dismissed.RejectionReason);
            var after = received.Last(e => e.Type == GameEventType.ResearchChanged).Research!;
            Assert.That(after.Scientists.Select(s => s.Id), Does.Not.Contain(hired.Id));
            var emptied = received.LastOrDefault(e => e.Type == GameEventType.EntityChanged && e.EntityId == other.Id);
            Assert.That(emptied, Is.Not.Null, "the dismissed scientist's lab is refreshed");
            Assert.That(emptied!.Entity!.GetView<ResearcherView>()!.ScientistId, Is.Null);
        }

        /// <summary>Minimal design so a ResearcherDB can exist outside the component pipeline.</summary>
        private sealed class StubLabDesign : IConstructableDesign
        {
            public ConstructableGuiHints GuiHints => ConstructableGuiHints.None;
            public string UniqueID => "stub-lab-design";
            public string Name => "Stub Lab";
            public bool IsValid => true;
            public Dictionary<string, long> ResourceCosts { get; } = new();
            public long IndustryPointCosts => 0;
            public double EnergyCost => 0;
            public string IndustryTypeID => "";
            public ushort OutputAmount => 1;
            public void OnConstructionComplete(Entity industryEntity, Pulsar4X.Storage.CargoStorageDB storage,
                string productionLine, Pulsar4X.Industry.IndustryJob batchJob, IConstructableDesign designInfo)
            { }
        }
    }
}
