using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Regolith S1 (Jon, 9 Dec 2026): the data no longer ships the Regolith Mine. A save that still lists it loads it
    /// obsolete, so it is never built again; copies already built keep mining until the daily sweep finds it unused.
    /// See docs/plans/regolith-byproduct.md.
    /// </summary>
    [TestFixture]
    public class RetiredDesignTests : ApiTestBase
    {
        const string RegolithMine = "default-design-regolith-mine";

        FactionInfoDB Info(Game game, PlayerSession session) => game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

        [Test]
        public void A_save_listing_the_regolith_mine_loads_it_obsolete()
        {
            var session = Connect();
            var info = Info(_game, session);
            foreach (var id in info.Data.LockedComponentTemplates.Keys.ToList())
                info.Data.Unlock(id);
            foreach (var id in info.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                info.Data.Unlock(id);
            var made = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                session.FactionId, "conventional-engine", "Regolith Mine", Array.Empty<DesignerInput>()));
            Assert.That(made.Accepted, Is.True, made.RejectionReason);
            // An old save's design: the same object under the retired id.
            var design = info.ComponentDesigns.Values.Single(d => d.Name == "Regolith Mine");
            info.InternalComponentDesigns.Remove(design.UniqueID);
            design.UniqueID = RegolithMine;
            info.InternalComponentDesigns[RegolithMine] = design;
            Assert.That(design.IsObsolete, Is.False);

            string json = Game.Save(_game);
            var loaded = Game.Load(json);

            var after = Info(loaded, session).ComponentDesigns[RegolithMine];
            Assert.That(after.IsObsolete, Is.True, "marked obsolete on load");
            Assert.That(ObsoleteDesigns.AfterLoad(loaded), Is.EqualTo(0), "already obsolete: nothing more to mark");
        }

        [Test]
        public void A_save_without_the_regolith_mine_loads_unchanged()
        {
            var session = Connect();
            Assert.That(Info(_game, session).ComponentDesigns.ContainsKey(RegolithMine), Is.False);
            Assert.That(ObsoleteDesigns.AfterLoad(_game), Is.EqualTo(0), "a missing design is fine");
            Assert.That(Info(_game, session).ComponentDesigns.ContainsKey(RegolithMine), Is.False, "and is not added");
        }
    }
}
