using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>
    /// Starts a real Pulsar4X.Server.Host child on a free high loopback port through <see cref="HostingSession"/>, reads its
    /// lobby and tokens, joins one slot with its token, reattaches from a second session, then stops exactly that pid.
    /// Opt-in (it spawns a process): set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to the built server.
    /// </summary>
    [TestFixture]
    public class InClientHostingSmokeTests
    {
        [Test]
        public void Hosts_a_save_in_a_child_server_and_stops_it()
        {
            if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1")
                Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 (and PULSAR4X_SERVER_HOST) to run the hosting smoke test.");

            string dir = Path.Combine(Path.GetTempPath(), "p4x-host-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            HostedServerRecord? record = null;
            try
            {
                // A save with a human faction that knows its system, as Server.Host's --save needs.
                var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
                var human = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).First();
                var known = game.Factions[human].GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().KnownSystems;
                if (!known.Contains(game.Systems[0].ID)) known.Add(game.Systems[0].ID);
                game.LocalHumanFactionId = human;
                string save = Path.Combine(dir, "smoke.sav");
                Pulsar4X.Engine.Game.SaveToFile(game, save);
                var factions = SaveHumanFactionsReader.TryRead(save, out var readError);
                Assert.That(factions, Is.Not.Null, readError);

                int port = FreePort();
                string mods = Path.GetFullPath("Data");
                var session = new HostingSession(Path.Combine(dir, "Hosting"), (h, p) => new RemoteGameServer(h, p).GetLobbyAsync(new CancellationTokenSource(5000).Token));
                var settings = new HostSettings { Port = port, Bind = "127.0.0.1", AutoJoin = false };
                string? error = session.Start(save, mods, settings, factions);
                record = session.Record;
                Assert.That(error, Is.Null);
                TestContext.Progress.WriteLine($"smoke: started server pid {record!.Pid} on 127.0.0.1:{port}");

                HostConsoleView? view = null;
                var deadline = DateTime.UtcNow.AddSeconds(180);
                while (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(1000);
                    view = session.BuildView();
                    if (view!.Status is HostServerStatus.Running or HostServerStatus.Stopped) break;
                }
                TestContext.Progress.WriteLine("smoke: server log:\n" + string.Join("\n", ServerHostLog.ReadTail(record.LogPath).Select(l => l.Contains("token") ? l[..l.IndexOf("token")] + "token <hidden>" : l)));
                Assert.That(view!.Status, Is.EqualTo(HostServerStatus.Running), string.Join("; ", view.Problems));
                Assert.That(view.Slots.Select(s => s.FactionId), Is.EqualTo(new[] { human }));
                var slot = view.Slots.Single();
                Assert.That(slot.Token, Is.Not.Null.And.Length.EqualTo(48));
                Assert.That(slot.IsHostFaction, Is.True);
                Assert.That(HostConsoleModel.PickAutoJoinSlot(view.Slots, record.HostFactionId), Is.EqualTo(slot));

                // Join the slot with its token, as auto-join does (same mods, so the hash matches).
                using (var remote = new RemoteGameServer("127.0.0.1", port))
                {
                    var result = remote.Connect(new Pulsar4X.Api.ConnectRequest
                    {
                        PlayerName = "Host", FactionId = slot.FactionId, Credential = slot.Token,
                        ModManifestHash = ModManifestHasher.ComputeForModsDirectory(mods),
                    });
                    Assert.That(result.Success, Is.True, result.FailureReason);
                    remote.Disconnect(result.Session);
                }

                // A second client run finds the same server.
                var again = new HostingSession(Path.Combine(dir, "Hosting"), (h, p) => System.Threading.Tasks.Task.FromResult<LobbyInfo?>(null));
                Assert.That(again.FindRunning()?.Pid, Is.EqualTo(record.Pid));

                Assert.That(session.Stop(), Is.Null);
                Assert.That(ServerProcessManager.Probe(record.Pid).Alive && ServerProcessManager.IsRunning(record), Is.False);
                Assert.That(again.FindRunning(), Is.Null);
                record = null;
            }
            finally
            {
                // Only ever the pid this test started.
                if (record != null) ServerProcessManager.Stop(record, out _);
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }
}
