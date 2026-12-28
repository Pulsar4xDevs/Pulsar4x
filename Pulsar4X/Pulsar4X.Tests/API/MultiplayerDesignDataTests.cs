using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    /// <summary>The designer data a remote client gets: enough to design, nothing the faction shouldn't know (rule 1).</summary>
    [TestFixture]
    public class MultiplayerDesignDataTests : MultiplayerTestBase
    {
        private EngineGameServer Server => (EngineGameServer)_server;

        [Test]
        public void Snapshot_RebuildsAReplicaTheDesignerCanUse()
        {
            var human = Join(_human);
            var info = (_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb36) ? gdb36 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            // Unlock something so there is data to carry.
            var firstLocked = info.Data.LockedComponentTemplates.Keys.First();
            info.Data.Unlock(firstLocked);

            var snap = Server.GetDesignDataSnapshot(human.Session)!;
            var (replica, techs) = DesignDataProjection.Materialize(snap);

            Assert.That(replica.Data.ComponentTemplates.ContainsKey(firstLocked), Is.True);
            Assert.That(replica.Data.ComponentTemplates.Count, Is.EqualTo(info.Data.ComponentTemplates.Count));
            Assert.That(replica.Data.Techs.Count, Is.EqualTo(info.Data.Techs.Count));
            Assert.That(replica.ComponentDesigns.Count, Is.EqualTo(info.ComponentDesigns.Count));
            Assert.That(techs, Is.Not.Null);
        }

        [Test]
        public void Replica_CarriesTheFactionsOwnNamingRules()
        {
            var human = Join(_human);
            var rules = (_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb37) ? gdb37 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).NamingRules;
            rules.ShipRule = "{Role} Mk {Roman}";
            rules.TemplateRules["some-template"] = "{Template} {Attr1}";

            var (replica, _) = DesignDataProjection.Materialize(Server.GetDesignDataSnapshot(human.Session)!);

            Assert.That(replica.NamingRules.ShipRule, Is.EqualTo("{Role} Mk {Roman}"));
            Assert.That(replica.NamingRules.ComponentRuleFor("some-template"), Is.EqualTo("{Template} {Attr1}"));
            Assert.That(replica.NamingRules, Is.Not.SameAs(rules));
        }

        [Test]
        public void Replica_HasNothingLockedOrAboutOtherFactions()
        {
            var human = Join(_human);
            var info = (_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb38) ? gdb38 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            Assume.That(info.Data.LockedComponentTemplates.Count, Is.GreaterThan(0), "test universe should have locked content");
            info.KnownSystems.Add("some-secret-system");
            info.Stances[_grey] = FactionStance.Friendly;

            var snap = Server.GetDesignDataSnapshot(human.Session)!;
            var (replica, _) = DesignDataProjection.Materialize(snap);

            Assert.That(replica.Data.LockedComponentTemplates.Count, Is.Zero);
            Assert.That(replica.Data.LockedTechs.Count, Is.Zero);
            Assert.That(replica.Data.LockedArmor.Count, Is.Zero);
            Assert.That(replica.Data.LockedCargoTypes.Count, Is.Zero);
            Assert.That(replica.KnownSystems, Is.Empty);
            Assert.That(replica.Stances, Is.Empty);
            Assert.That(replica.Species, Is.Empty);
            Assert.That(replica.Colonies, Is.Empty);

            // The wire text itself never mentions the locked templates or the secrets.
            string lockedId = info.Data.LockedComponentTemplates.Keys.First();
            Assert.That(snap.Json, Does.Not.Contain("some-secret-system"));
            Assert.That(snap.Json, Does.Not.Contain("\"" + lockedId + "\""));
            Assert.That(snap.Json, Does.Not.Contain((_game.Factions[_grey].TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb39) ? gdb39 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName));
        }

        [Test]
        public void Snapshot_OnlyForAValidNonGameMasterSession()
        {
            var human = Join(_human);
            Assert.That(Server.GetDesignDataSnapshot(new PlayerSession(System.Guid.NewGuid(), _human)), Is.Null);
            Assert.That(Server.GetDesignDataSnapshot(new PlayerSession(human.Session.SessionId, _grey)), Is.Null);
            var gm = _server.Connect(new ConnectRequest { FactionId = _game.GameMasterFaction.Id, Credential = ConnectRequest.SpaceMasterCredential });
            Assert.That(Server.GetDesignDataSnapshot(gm.Session), Is.Null);
        }

        [Test]
        public void ForeignTypesInTheSnapshot_AreRefused()
        {
            var bad = new DesignDataSnapshot(DesignDataSnapshot.CurrentVersion,
                "{\"$type\":\"System.Diagnostics.Process, System.Diagnostics.Process\",\"StartInfo\":null}");
            Assert.That(() => DesignDataProjection.Materialize(bad), Throws.Exception);
            Assert.That(() => DesignDataProjection.Materialize(new DesignDataSnapshot(99, "{}")), Throws.InvalidOperationException);
        }
    }
}
