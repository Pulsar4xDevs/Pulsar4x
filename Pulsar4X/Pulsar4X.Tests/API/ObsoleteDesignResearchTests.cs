using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests
{
    /// <summary>A design marked obsolete before it is researched leaves the research list and the labs, until it is brought back.</summary>
    [TestFixture]
    public class ObsoleteDesignResearchTests : ApiTestBase
    {
        PlayerSession _session;
        ComponentDesign _design = null!;

        FactionInfoDB Info => _game.Factions[_session.FactionId].GetDataBlob<FactionInfoDB>();

        [SetUp]
        public void MakeDesign()
        {
            _session = Connect();
            var data = Info.Data;
            foreach (var id in data.LockedComponentTemplates.Keys.ToList())
                data.Unlock(id);
            foreach (var id in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                data.Unlock(id);
            foreach (var id in data.LockedTechs.Keys.ToList())
                data.Unlock(id);
            var made = _server.SubmitCommand(_session, new CreateComponentDesignCommand(
                _session.FactionId, "conventional-engine", "New Engine", Array.Empty<DesignerInput>()));
            Assert.That(made.Accepted, Is.True, made.RejectionReason);
            _design = Info.ComponentDesigns.Values.Single(d => d.Name == "New Engine");
        }

        Entity Lab()
        {
            var lab = Entity.Create(_session.FactionId);
            _game.Systems[0].AddEntity(lab, new List<BaseDataBlob> { new ResearcherDB(_design), new ActionQueueDB() });
            return lab;
        }

        void SetObsolete(bool obsolete)
        {
            var set = _server.SubmitCommand(_session, new SetComponentDesignObsoleteCommand(_session.FactionId, _design.UniqueID, obsolete));
            Assert.That(set.Accepted, Is.True, set.RejectionReason);
        }

        bool Listed()
        {
            var research = _projector.ProjectResearch(_session.FactionId)!;
            bool listed = research.Techs.Any(t => t.Id == _design.TechID && t.IsResearchable);
            Assert.That(research.Tree.Any(t => t.Id == _design.TechID), Is.EqualTo(listed), "the tree agrees with the list");
            return listed;
        }

        [Test]
        public void ObsoleteUnresearchedDesign_LeavesTheList_AndIsRefused_UntilItIsBroughtBack()
        {
            var lab = Lab();
            Assert.That(Listed(), Is.True);

            SetObsolete(true);
            Assert.That(Listed(), Is.False);
            Assert.That(Info.Data.IsResearchable(_design.TechID), Is.False, "the planners and the labs read this");
            var refused = _server.SubmitCommand(_session, new AddTechToQueueCommand(lab.Id, _design.TechID));
            Assert.That(refused.Accepted, Is.False);
            Assert.That(refused.RejectionReason, Is.EqualTo(ObsoleteDesigns.Refusal));

            SetObsolete(false);
            Assert.That(Listed(), Is.True);
            var queued = _server.SubmitCommand(_session, new AddTechToQueueCommand(lab.Id, _design.TechID));
            Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        }

        [Test]
        public void QueuedResearch_IsTakenOffEveryLab_KeepingItsProgressAndTheOtherProjects()
        {
            string other = Info.Data.Techs.Values.First(t => t.UniqueID != _design.TechID && t.Level < t.MaxLevel).UniqueID;
            var labs = new[] { Lab(), Lab() };
            foreach (var lab in labs)
                foreach (var id in new[] { _design.TechID, other })
                    Assert.That(_server.SubmitCommand(_session, new AddTechToQueueCommand(lab.Id, id)).Accepted, Is.True);
            Info.Data.Techs[_design.TechID].ResearchProgress = 3;

            var received = new List<GameEventEnvelope>();
            using var subscription = _server.Subscribe(_session, received.Add);
            received.Clear();
            SetObsolete(true);

            foreach (var lab in labs)
            {
                Assert.That(lab.GetDataBlob<ResearcherDB>().TechQueue.ToList(), Is.EqualTo(new[] { other }));
                Assert.That(received.Any(e => e.Type == GameEventType.EntityChanged && e.EntityId == lab.Id), Is.True, "the lab's view is refreshed");
            }

            SetObsolete(false);
            Assert.That(Info.Data.Techs[_design.TechID].ResearchProgress, Is.EqualTo(3), "work done is kept, as for any project taken off a queue");
        }

        [Test]
        public void AResearchedDesign_KeepsItsFinishedProject()
        {
            Info.Data.IncrementTechLevel(_design.TechID);
            SetObsolete(true);
            Assert.That(_projector.ProjectResearch(_session.FactionId)!.Techs.Any(t => t.Id == _design.TechID), Is.True);
        }

        [Test]
        public void TheDailySweep_StillDeletesTheUnusedDesign_AndItsProject()
        {
            var lab = Lab();
            Assert.That(_server.SubmitCommand(_session, new AddTechToQueueCommand(lab.Id, _design.TechID)).Accepted, Is.True);
            SetObsolete(true);
            var removed = ObsoleteDesigns.RemoveUnused(_game, _game.Factions[_session.FactionId], _game.TimePulse.GameGlobalDateTime);
            Assert.That(removed, Is.EqualTo(new[] { _design.UniqueID }));
            Assert.That(Info.Data.Techs.ContainsKey(_design.TechID), Is.False);
        }
    }
}
