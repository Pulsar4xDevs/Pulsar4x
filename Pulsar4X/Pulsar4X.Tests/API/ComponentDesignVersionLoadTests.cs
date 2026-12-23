using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Jon, 11 Dec 2026: a component design is a prototype when its DesignVersion is 0, as a ship design is, and a save keeps
    /// the value. See docs/plans/ship-design-copy-on-save.md.
    /// </summary>
    [TestFixture]
    public class ComponentDesignVersionLoadTests : ApiTestBase
    {
        FactionInfoDB Info(Game game, PlayerSession session) => game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

        /// <summary>A costly design (locked, a prototype) and a free one (researched at once).</summary>
        (ComponentDesign locked, ComponentDesign open) TwoDesigns(PlayerSession session)
        {
            var info = Info(_game, session);
            foreach (var id in info.Data.LockedComponentTemplates.Keys.ToList())
                info.Data.Unlock(id);
            foreach (var id in info.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                info.Data.Unlock(id);

            var made = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                session.FactionId, "conventional-engine", "Version Rocket", new[] { new DesignerInput("Mass", 1000) }));
            Assert.That(made.Accepted, Is.True, made.RejectionReason);
            made = _server.SubmitCommand(session, new CreateComponentDesignCommand(
                session.FactionId, "fuel-tank", "Version Tank",
                new[] { new DesignerInput("Shell Material", StringValue: "stainless-steel"), new DesignerInput("Tank Volume", 2500) }));
            Assert.That(made.Accepted, Is.True, made.RejectionReason);

            var locked = info.ComponentDesigns.Values.Single(d => d.Name == "Version Rocket");
            var open = info.ComponentDesigns.Values.Single(d => d.Name == "Version Tank");
            Assume.That(info.Data.LockedCargoGoods.Contains(locked.UniqueID), Is.True, "the rocket needs research");
            Assume.That(info.Data.CargoGoods.Contains(open.UniqueID), Is.True, "the steel tank is free");
            Assert.That(locked.DesignVersion, Is.EqualTo(0));
            Assert.That(open.DesignVersion, Is.EqualTo(1));
            return (locked, open);
        }

        Game Reload(string json)
        {
            return Game.Load(json);
        }

        [Test]
        public void A_save_with_the_field_keeps_its_values()
        {
            var session = Connect();
            var (locked, open) = TwoDesigns(session);
            locked.DesignVersion = 2; // not a value the game sets on a locked design: shows the saved value wins
            open.DesignVersion = 3;

            var loaded = Reload(Game.Save(_game));

            var info = Info(loaded, session);
            Assert.That(info.ComponentDesigns[locked.UniqueID].DesignVersion, Is.EqualTo(2));
            Assert.That(info.ComponentDesigns[open.UniqueID].DesignVersion, Is.EqualTo(3));
        }

        [Test]
        public void A_new_save_round_trips_a_prototype_at_0()
        {
            var session = Connect();
            var (locked, open) = TwoDesigns(session);

            var loaded = Reload(Game.Save(_game));

            var info = Info(loaded, session);
            Assert.That(info.ComponentDesigns[locked.UniqueID].DesignVersion, Is.EqualTo(0));
            Assert.That(info.ComponentDesigns[open.UniqueID].DesignVersion, Is.EqualTo(1));
            Assert.That(ComponentDesignVersions.AfterLoad(loaded), Is.EqualTo(0), "the save had the field: nothing to fill");
        }
    }
}
