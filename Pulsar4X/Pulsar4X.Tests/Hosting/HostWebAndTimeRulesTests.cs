using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>The browser UI and the time rules as the client chooses them: settings, the Server.Host flags they make, and what the
    /// host console's view shows of a running server's browser UI.</summary>
    [TestFixture]
    public class HostWebAndTimeRulesTests
    {
        private static readonly DateTime T0 = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

        private static HostLaunch Launch(HostSettings s)
            => new("/saves/a.sav", "/mods", "/hosting/a.tokens.json", "/hosting/server.log", s);

        private static string? After(IReadOnlyList<string> args, string flag)
        {
            int i = args.ToList().IndexOf(flag);
            return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
        }

        // ----- launch settings: the browser UI -----

        [Test]
        public void ByDefault_NoWebOrTimeFlagsArePassed_SoTheServerKeepsTheSavesOwn()
        {
            var s = new HostSettingsDraft().TryBuild(null, out var errors)!;
            Assert.That(errors, Is.Empty);
            Assert.That((s.WebEnabled, s.WebPort, s.WebBind, s.WebNewcomers, s.TimeRules), Is.EqualTo((false, 8080, "127.0.0.1", false, (HostTimeRules?)null)));
            var args = ServerHostCommand.BuildArguments(Launch(s));
            Assert.That(args.Where(a => a.StartsWith("--web", StringComparison.Ordinal)), Is.Empty);
            foreach (var flag in new[] { "--realtime-rate", "--no-chunks", "--chunk-days", "--halt-trigger", "--max-pause-minutes", "--guest-pause", "--no-guest-pause" })
                Assert.That(args, Has.No.Member(flag));
        }

        [TestCase(HostWebBindChoice.Localhost, "", "127.0.0.1")]
        [TestCase(HostWebBindChoice.AllInterfaces, "", "0.0.0.0")]
        [TestCase(HostWebBindChoice.Custom, " 192.168.1.20 ", "192.168.1.20")]
        public void TheWebServer_PassesItsPortBindAndNewcomers(HostWebBindChoice choice, string custom, string bind)
        {
            var draft = new HostSettingsDraft { Web = new HostWebDraft { Enabled = true, Port = 8123, BindChoice = (int)choice, CustomBind = custom, Newcomers = true } };
            var s = draft.TryBuild(null, out var errors)!;
            Assert.That(errors, Is.Empty);
            var args = ServerHostCommand.BuildArguments(Launch(s));
            Assert.That(After(args, "--web-port"), Is.EqualTo("8123"));
            Assert.That(After(args, "--web-bind"), Is.EqualTo(bind));
            Assert.That(args, Has.Member("--web-newcomers"));
        }

        [Test]
        public void Newcomers_AreOnlyPassed_WithTheWebServerOn()
        {
            var off = new HostSettingsDraft { Web = new HostWebDraft { Enabled = false, Newcomers = true } }.TryBuild(null, out _)!;
            Assert.That(off.WebNewcomers, Is.False);
            Assert.That(ServerHostCommand.BuildArguments(Launch(off)), Has.No.Member("--web-newcomers"));
            var on = ServerHostCommand.BuildArguments(Launch(new HostSettings { WebEnabled = true }));
            Assert.That(on, Has.No.Member("--web-newcomers"));
            Assert.That(After(on, "--web-port"), Is.EqualTo("8080"));
        }

        [TestCase(0, "127.0.0.1", "web port")]
        [TestCase(70000, "127.0.0.1", "web port")]
        [TestCase(4200, "127.0.0.1", "differ from the game port")]
        [TestCase(8080, "localhost", "web bind")]
        [TestCase(8080, "", "web bind")]
        public void BadWebSettings_AreRefused(int port, string bind, string message)
        {
            var s = new HostSettings { WebEnabled = true, WebPort = port, WebBind = bind };
            Assert.That(s.Validate(), Has.Some.Contains(message));
            Assert.That(new HostSettings { WebEnabled = false, WebPort = port, WebBind = bind }.Validate(), Is.Empty, "off, they are not checked");
        }

        // ----- launch settings: the time rules -----

        [Test]
        public void TheHostControlledClock_SwitchesOffBothOtherModes()
        {
            var args = new HostTimeRules().ToArguments();
            Assert.That(After(args, "--realtime-rate"), Is.EqualTo("0"));
            Assert.That(args, Has.Member("--no-chunks"));
            Assert.That(args, Has.No.Member("--chunk-days"));
            Assert.That(After(args, "--halt-trigger"), Is.EqualTo("Any"));
            Assert.That(After(args, "--halt-response"), Is.EqualTo("Pause"));
            Assert.That(args, Has.Member("--guest-pause"));
            Assert.That(After(args, "--max-pause-minutes"), Is.EqualTo("0"), "0 is no limit on the server");
        }

        [Test]
        public void ThePersistentClock_PassesItsRate()
        {
            var draft = new HostSettingsDraft { TimeRulesOverride = true };
            draft.Time.Mode = (int)HostClockMode.Realtime;
            draft.Time.RealtimeRate = 3600;
            draft.Time.GuestsMayPause = false;
            draft.Time.MaxPauseMinutes = 30;
            var s = draft.TryBuild(null, out var errors)!;
            Assert.That(errors, Is.Empty);
            var args = ServerHostCommand.BuildArguments(Launch(s));
            Assert.That(After(args, "--realtime-rate"), Is.EqualTo("3600"));
            Assert.That(args, Has.Member("--no-chunks"));
            Assert.That(args, Has.Member("--no-guest-pause"));
            Assert.That(After(args, "--max-pause-minutes"), Is.EqualTo("30"));
        }

        [Test]
        public void Chunks_PassTheirScheduleAndEventRule()
        {
            var rules = new HostTimeRules
            {
                Mode = HostClockMode.Chunks, ChunkDays = 7, ChunkAt = "18:30", ChunkZone = "UTC", ChunkOnEvent = ChunkEventBehaviour.Slow,
                Trigger = HaltTrigger.Majority, Response = HaltResponse.Slowdown, SlowdownFactor = 0.1, SlowdownSeconds = 60,
            };
            Assert.That(rules.Validate(), Is.Null);
            var args = ServerHostCommand.BuildArguments(Launch(new HostSettings { TimeRules = rules }));
            Assert.That(After(args, "--realtime-rate"), Is.EqualTo("0"));
            Assert.That(args, Has.No.Member("--no-chunks"));
            Assert.That((After(args, "--chunk-days"), After(args, "--chunk-at"), After(args, "--chunk-zone"), After(args, "--chunk-on-event")),
                Is.EqualTo(("7", "18:30", "UTC", "Slow")));
            Assert.That((After(args, "--halt-trigger"), After(args, "--halt-response"), After(args, "--slowdown-factor"), After(args, "--slowdown-seconds")),
                Is.EqualTo(("Majority", "Slowdown", "0.1", "60")));
        }

        [TestCase(HostClockMode.Realtime, 0.5, 30, "00:00", "persistent clock")]
        [TestCase(HostClockMode.Chunks, 60, 0, "00:00", "between 1 and 3650")]
        [TestCase(HostClockMode.Chunks, 60, 30, "25:00", "HH:mm")]
        public void BadTimeRules_AreRefusedInTheServersWords(HostClockMode mode, double rate, int days, string at, string message)
        {
            var rules = new HostTimeRules { Mode = mode, RealtimeRate = rate, ChunkDays = days, ChunkAt = at };
            Assert.That(rules.Validate(), Does.Contain(message));
            Assert.That(new HostSettings { TimeRules = rules }.Validate(), Has.Some.Contains(message));
        }

        [Test]
        public void PausingOnEventsInAChunk_NeedsAMaxPause()
        {
            var rules = new HostTimeRules { Mode = HostClockMode.Chunks, ChunkOnEvent = ChunkEventBehaviour.PauseUntilReadyOrTimeout };
            Assert.That(rules.Validate(), Does.Contain("max pause"));
            Assert.That((rules with { MaxPauseMinutes = 10 }).Validate(), Is.Null);
        }

        // ----- the time rules as a policy (the console's live change) -----

        [Test]
        public void ThePolicy_RoundTrips_AndKeepsTheServersChunkCatchUp()
        {
            var server = new TimePolicy
            {
                Trigger = HaltTrigger.Host, GuestsMayPause = false, MaxPauseRealMinutes = 15,
                Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(10), DailyAt = "06:00", CatchUp = ChunkCatchUp.Skip, MaxCatchUpChunks = 9 },
            };
            var rules = HostTimeRules.FromPolicy(server);
            Assert.That((rules.Mode, rules.ChunkDays, rules.ChunkAt, rules.Trigger, rules.GuestsMayPause, rules.MaxPauseMinutes),
                Is.EqualTo((HostClockMode.Chunks, 10, "06:00", HaltTrigger.Host, false, (int?)15)));
            Assert.That(rules.ToPolicy(server), Is.EqualTo(server));

            var draft = HostTimeRulesDraft.From(rules);
            draft.ChunkDays = 20;
            var changed = draft.Build().ToPolicy(server);
            Assert.That(changed.Chunks!.GameTime, Is.EqualTo(TimeSpan.FromDays(20)));
            Assert.That((changed.Chunks.CatchUp, changed.Chunks.MaxCatchUpChunks), Is.EqualTo((ChunkCatchUp.Skip, 9)), "what the console does not edit stays");
        }

        [Test]
        public void SwitchingMode_ClearsTheOtherMode()
        {
            var chunked = new TimePolicy { Chunks = new ChunkSchedule() };
            var persistent = new HostTimeRules { Mode = HostClockMode.Realtime, RealtimeRate = 600 }.ToPolicy(chunked);
            Assert.That((persistent.RealtimeRate, persistent.Chunks), Is.EqualTo(((double?)600, (ChunkSchedule?)null)));
            Assert.That(persistent.Validate(), Is.Null);
            var classic = new HostTimeRules().ToPolicy(persistent);
            Assert.That((classic.RealtimeRate, classic.Chunks), Is.EqualTo(((double?)null, (ChunkSchedule?)null)));
            Assert.That(HostTimeRules.FromPolicy(persistent).DescribeMode(), Is.EqualTo("Persistent clock: 10 minutes a second"));
        }

        [Test]
        public void AMaxPauseOfZero_InTheDraft_IsNoLimit()
        {
            var draft = new HostTimeRulesDraft { MaxPauseMinutes = 0 };
            Assert.That(draft.Build().MaxPauseMinutes, Is.Null);
            Assert.That(HostTimeRulesDraft.From(draft.Build()).MaxPauseMinutes, Is.Zero);
        }

        // ----- the browser UI's addresses and the browser -----

        [Test]
        public void Urls_ForEachBind()
        {
            var lan = new[] { IPAddress.Parse("192.168.1.20") };
            Assert.That(HostWebUrls.Describe("127.0.0.1", 8080, lan).Select(u => u.Url), Is.EqualTo(new[] { "http://127.0.0.1:8080/" }));
            Assert.That(HostWebUrls.Describe("0.0.0.0", 8080, lan).Select(u => (u.Label, u.Url)),
                Is.EqualTo(new[] { ("This computer", "http://127.0.0.1:8080/"), ("LAN", "http://192.168.1.20:8080/") }));
            Assert.That(HostWebUrls.Describe("10.0.0.5", 9000, lan).Select(u => u.Url), Is.EqualTo(new[] { "http://10.0.0.5:9000/" }));
            Assert.That(HostWebUrls.Describe("::1", 9000, lan).Select(u => u.Url), Is.EqualTo(new[] { "http://[::1]:9000/" }));
            Assert.That(HostWebUrls.Describe("127.0.0.1", null, lan), Is.Empty, "not listening: no address");
        }

        [Test]
        public void OpenInBrowser_UsesTheShell_AndNeverThrows()
        {
            ProcessStartInfo? asked = null;
            Assert.That(HostWebUrls.OpenInBrowser("http://127.0.0.1:8080/", p => { asked = p; return null; }), Is.Null);
            Assert.That((asked!.FileName, asked.UseShellExecute), Is.EqualTo(("http://127.0.0.1:8080/", true)));

            string? why = HostWebUrls.OpenInBrowser("http://127.0.0.1:8080/", _ => throw new System.ComponentModel.Win32Exception("no browser"));
            Assert.That(why, Does.Contain("no browser"));
            asked = null;
            Assert.That(HostWebUrls.OpenInBrowser("file:///etc/passwd", p => { asked = p; return null; }), Is.Not.Null);
            Assert.That(asked, Is.Null, "only web addresses are opened");
        }

        [Test]
        public void TheWebDraft_StartsFromWhatRuns_AndKeepsLocalJoinOnlyOnLoopback()
        {
            var running = new AdminWebSettings(8181, "0.0.0.0", true);
            var draft = HostWebDraft.From(running);
            Assert.That((draft.Port, (HostWebBindChoice)draft.BindChoice, draft.Newcomers), Is.EqualTo((8181, HostWebBindChoice.AllInterfaces, true)));
            Assert.That(draft.TryBuild(running, out _), Is.EqualTo(running));

            var local = new AdminWebSettings(8080, "127.0.0.1", false, LocalJoin: true);
            var d2 = HostWebDraft.From(local);
            Assert.That(d2.TryBuild(local, out _)!.LocalJoin, Is.True);
            d2.BindChoice = (int)HostWebBindChoice.AllInterfaces;
            Assert.That(d2.TryBuild(local, out _)!.LocalJoin, Is.False, "joining without a token never leaves this computer");
            d2.Port = 0;
            Assert.That(d2.TryBuild(local, out var error), Is.Null);
            Assert.That(error, Does.Contain("web port"));
        }

        // ----- the console's view -----

        private static AdminWebStatus Status(AdminWebState state, params AdminWebSession[] browsers)
            => new(state, new AdminWebSettings(8080, "0.0.0.0", true), state == AdminWebState.Running ? 8080 : null, null, browsers,
                new[] { new AdminLogLine(1, T0, "browser UI: http://localhost:8080/"), new AdminLogLine(2, T0, "could not", IsError: true) });

        private static HostConsoleView View(FakeHostAdmin admin, HostAdminSnapshot snapshot, params LobbySlot[] slots)
        {
            var record = new HostedServerRecord { Pid = 1, Port = 4200, HostFactionId = 3, StartedUtc = T0.AddSeconds(-5) };
            var tokens = slots.ToDictionary(s => s.FactionId, s => "tok" + s.FactionId);
            return HostConsoleModel.Build(record, true, new LobbyInfo("Game", slots), T0, tokens, new[] { IPAddress.Parse("192.168.1.20") }, null,
                admin, T0, snapshot);
        }

        [Test]
        public void TheConsole_ShowsTheWebServer_ItsUrls_Log_AndWhichPlayersAreInABrowser()
        {
            var web = Status(AdminWebState.Running, new AdminWebSession(5, "Ann", T0), new AdminWebSession(null, null, T0));
            var policy = new TimePolicy { RealtimeRate = 60 };
            var view = View(new FakeHostAdmin(), HostAdminSnapshot.Empty with { Web = web, TimePolicy = policy },
                new LobbySlot(3, "Terran", true, "Host"), new LobbySlot(5, "Mars", true, "Ann"), new LobbySlot(7, "Venus", false));

            Assert.That(view.Web, Is.Not.Null);
            Assert.That(view.Web!.StateText, Is.EqualTo("Running on port 8080"));
            Assert.That(view.Web.Urls.Select(u => u.Url), Is.EqualTo(new[] { "http://127.0.0.1:8080/", "http://192.168.1.20:8080/" }));
            Assert.That(view.Web.Browsers, Has.Count.EqualTo(2));
            Assert.That(view.Web.Log.Select(l => l.IsError), Is.EqualTo(new[] { false, true }));
            Assert.That(view.Slots.Select(s => (s.FactionId, s.InBrowser)), Is.EqualTo(new[] { (3, false), (5, true), (7, false) }),
                "a browser that asked for a free slot does not make it a browser player");
            Assert.That(view.TimePolicy, Is.EqualTo(policy));
        }

        [TestCase(AdminWebState.Stopped, "Stopped")]
        [TestCase(AdminWebState.Starting, "Starting...")]
        [TestCase(AdminWebState.Error, "Error: not listening")]
        public void AWebServerThatDoesNotListen_HasNoUrls(AdminWebState state, string text)
        {
            var view = View(new FakeHostAdmin(), HostAdminSnapshot.Empty with { Web = Status(state) }, new LobbySlot(3, "Terran", false));
            Assert.That(view.Web!.StateText, Is.EqualTo(text));
            Assert.That(view.Web.Urls, Is.Empty);
        }

        [Test]
        public void WithoutTheAdminChannel_TheConsoleShowsNeitherWebNorTimeRules()
        {
            var snapshot = HostAdminSnapshot.Empty with { Web = Status(AdminWebState.Running, new AdminWebSession(3, "Host", T0)), TimePolicy = new TimePolicy() };
            var view = View(new FakeHostAdmin { IsSupported = false }, snapshot, new LobbySlot(3, "Terran", true));
            Assert.That((view.Web, view.TimePolicy), Is.EqualTo(((HostWebView?)null, (TimePolicy?)null)));
            Assert.That(view.Slots.Single().InBrowser, Is.False);
        }
    }
}
