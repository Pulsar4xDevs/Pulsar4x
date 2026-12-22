using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Multiplayer rule 1 (never trust the client): the server only honours sessions it issued, bound
    /// to the faction it issued them for; a client cannot forge, replay or upgrade a session.
    /// </summary>
    [TestFixture]
    public class ApiSessionSecurityTests : ApiTestBase
    {
        private EngineGameServer Server => (EngineGameServer)_server;

        private int OtherFaction(int viewer)
            => _game.Factions.Keys.First(id => id != viewer && id != _game.GameMasterFaction.Id);

        [Test]
        public void IssuedSession_IsValid()
        {
            var s = Connect();
            Assert.That(Server.IsValidSession(s), Is.True);
        }

        [Test]
        public void ForgedSession_IsRejectedEverywhere()
        {
            var real = Connect();
            var forged = new PlayerSession(Guid.NewGuid(), real.FactionId);
            AssertDenied(forged);
        }

        [Test]
        public void RealGuid_WithSwappedFaction_IsRejected()
        {
            var real = Connect();
            var forged = new PlayerSession(real.SessionId, OtherFaction(real.FactionId));
            AssertDenied(forged);
        }

        [Test]
        public void RealGuid_BoundToGameMaster_IsRejected()
        {
            var real = Connect();
            var forged = new PlayerSession(real.SessionId, _game.GameMasterFaction.Id);
            AssertDenied(forged);
        }

        [Test]
        public void DisconnectedSession_IsRejected()
        {
            var s = Connect();
            _server.Disconnect(s);
            AssertDenied(s);
        }

        [Test]
        public void ForgedDisconnect_DoesNotEndRealSession()
        {
            var real = Connect();
            _server.Disconnect(new PlayerSession(Guid.NewGuid(), real.FactionId));
            _server.Disconnect(new PlayerSession(real.SessionId, OtherFaction(real.FactionId)));
            Assert.That(Server.IsValidSession(real), Is.True);
        }

        [Test]
        public void None_IsRejected() => AssertDenied(PlayerSession.None);

        [Test]
        public void ForgedSubscribe_ReceivesNothing()
        {
            var real = Connect();
            var got = new List<GameEventEnvelope>();
            using (_server.Subscribe(new PlayerSession(Guid.NewGuid(), real.FactionId), got.Add)) { }
            Assert.That(got, Is.Empty);

            using (_server.Subscribe(real, got.Add)) { }
            Assert.That(got, Is.Not.Empty);
        }

        [Test]
        public void NonHost_CanPause_ButCannotStartOrChangeSpeed()
        {
            var a = Connect();
            // Make some other faction the recorded local human, so session a is a plain client.
            _game.LocalHumanFactionId = OtherFaction(a.FactionId);
            var tp = _game.TimePulse;
            var before = tp.Ticklength;

            _server.SetTimeControl(a, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(7)));
            Assert.That(tp.Ticklength, Is.EqualTo(before));

            _server.SetTimeControl(a, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(tp.IsRunning, Is.False);

            Assert.DoesNotThrow(() => _server.SetTimeControl(a, new TimeControlRequest(TimeControlAction.Pause)));
        }

        [Test]
        public void Host_CanChangeTickLength_ButNotToNonsense()
        {
            var host = Connect();
            _game.LocalHumanFactionId = host.FactionId;
            var tp = _game.TimePulse;
            _server.SetTimeControl(host, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(7)));
            Assert.That(tp.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(7)));

            _server.SetTimeControl(host, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(-5)));
            _server.SetTimeControl(host, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromDays(36500)));
            Assert.That(tp.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(7)));
        }

        [Test]
        public void Focus_OnUnknownSystem_IsIgnored()
        {
            var s = Connect();
            Assert.DoesNotThrow(() => _server.SetSystemFocus(s, "no-such-system"));
            Assert.DoesNotThrow(() => _server.SetSystemFocus(s, null));
        }

        [Test]
        public void ModManifestHash_MismatchIsRefused_WhenServerRequiresOne()
        {
            Server.ExpectedModManifestHash = "abc";
            Assert.That(_server.Connect(new ConnectRequest { ModManifestHash = "zzz" }).Success, Is.False);
            Assert.That(_server.Connect(new ConnectRequest()).Success, Is.False);
            Assert.That(_server.Connect(new ConnectRequest { ModManifestHash = "abc" }).Success, Is.True);
        }

        [Test]
        public void FactionBindingAuthorizer_RefusesWithoutProof_AndNeverSubstitutes()
        {
            int target = _game.Factions.Keys.First(id => id != _game.GameMasterFaction.Id);
            Server.FactionBindingAuthorizer = (id, cred) => cred == "secret-for-" + id;

            Assert.That(_server.Connect(new ConnectRequest { FactionId = target }).Success, Is.False);
            Assert.That(_server.Connect(new ConnectRequest { FactionId = target, Credential = "wrong" }).Success, Is.False);

            var ok = _server.Connect(new ConnectRequest { FactionId = target, Credential = "secret-for-" + target });
            Assert.That(ok.Success, Is.True);
            Assert.That(ok.Session.FactionId, Is.EqualTo(target));
        }

        [Test]
        public void SpaceMasterCredential_CanBeDisabled_ForNetworkHosts()
        {
            int gm = _game.GameMasterFaction.Id;
            var allowed = _server.Connect(new ConnectRequest { FactionId = gm, Credential = ConnectRequest.SpaceMasterCredential });
            Assert.That(allowed.Session.FactionId, Is.EqualTo(gm));

            Server.AllowSpaceMasterCredential = false;
            var denied = _server.Connect(new ConnectRequest { FactionId = gm, Credential = ConnectRequest.SpaceMasterCredential });
            Assert.That(denied.Session.FactionId, Is.Not.EqualTo(gm));

            Server.FactionBindingAuthorizer = (_, _) => true;
            Assert.That(_server.Connect(new ConnectRequest { FactionId = gm, Credential = ConnectRequest.SpaceMasterCredential }).Success, Is.False);
        }

        // Every session-scoped entry point must refuse the session without side effects or throwing.
        private void AssertDenied(PlayerSession s)
        {
            Assert.That(Server.IsValidSession(s), Is.False);
            var cmd = new SetFactionStanceCommand(s.FactionId, OtherFaction(s.FactionId == _game.GameMasterFaction.Id ? -1 : s.FactionId), FactionStance.Friendly);
            var r = _server.SubmitCommand(s, cmd);
            Assert.That(r.Accepted, Is.False);
            Assert.That(r.RejectionReason, Is.EqualTo("Invalid session."));

            Assert.That(_server.PreviewTransferWindows(s, _game.Systems[0].ID).Reason, Is.EqualTo("Invalid session."));
            Assert.That(_server.PreviewMove(s, 1, 2).Reason, Is.EqualTo("Invalid session."));
            Assert.That(_server.GetPriceIntel(s, 1).Reason, Is.EqualTo("Invalid session."));
            Assert.That(_server.GetProfitHints(s, 1).Reason, Is.EqualTo("Invalid session."));
            Assert.That(_server.PreviewDeltaVMap(s, _game.Systems[0].ID).Reason, Is.EqualTo("Invalid session."));
            Assert.That(Server.GetFactionDesignData(s), Is.Null);

            var got = new List<GameEventEnvelope>();
            using (_server.Subscribe(s, got.Add)) { }
            Assert.That(got, Is.Empty);

            Assert.DoesNotThrow(() => _server.SetSystemFocus(s, _game.Systems[0].ID));
            var tp = _game.TimePulse;
            var before = tp.Ticklength;
            _server.SetTimeControl(s, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(3)));
            Assert.That(tp.Ticklength, Is.EqualTo(before));
        }
    }
}
