using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>Host-only and the new-empire rules as the desktop host chooses them, and the Server.Host flags they make.</summary>
    [TestFixture]
    public class HostOnlySettingsTests
    {
        private static IReadOnlyList<string> Args(HostSettings s)
            => ServerHostCommand.BuildArguments(new HostLaunch("/saves/a.sav", "/mods", "/hosting/a.tokens.json", "/hosting/server.log", s));

        private static string? After(IReadOnlyList<string> args, string flag)
        {
            int i = args.ToList().IndexOf(flag);
            return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
        }

        [Test]
        public void Host_a_save_by_default_passes_no_host_only_or_new_empire_flags()
        {
            var args = Args(new HostSettingsDraft().TryBuild(null, out var errors)!);
            Assert.That(errors, Is.Empty);
            Assert.That(args.Where(a => a.Contains("empire") || a == "--host-only"), Is.Empty);
        }

        [Test]
        public void Host_only_does_not_join_and_needs_no_name()
        {
            var s = new HostSettingsDraft { HostOnly = true, AutoJoin = true, PlayerName = "" }.TryBuild(null, out var errors)!;
            Assert.That(errors, Is.Empty);
            Assert.That((s.HostOnly, s.AutoJoin), Is.EqualTo((true, false)));
            Assert.That(Args(s), Has.Member("--host-only"));
        }

        [Test]
        public void New_game_passes_the_new_empire_rules()
        {
            var off = Args(new HostSettingsDraft { NewEmpiresOverride = true }.TryBuild(null, out _)!);
            Assert.That(After(off, "--new-empires"), Is.EqualTo("off"));
            Assert.That(off, Has.No.Member("--new-empire-spawn"));

            var premades = Args(new HostSettingsDraft { NewEmpiresOverride = true, NewEmpiresEnabled = true, NewEmpireSpawn = NewEmpireSpawn.Premades }
                .TryBuild(null, out _)!);
            Assert.That((After(premades, "--new-empires"), After(premades, "--new-empire-spawn"), After(premades, "--new-empire-premades")),
                Is.EqualTo(("on", "premades", "4")));
            Assert.That(premades, Has.Member("--no-new-empires-midgame"));

            var host = Args(new HostSettingsDraft
            {
                NewEmpiresOverride = true, NewEmpiresEnabled = true, NewEmpireSpawn = NewEmpireSpawn.Host, NewEmpireHostTimeoutSeconds = 90, NewEmpiresMidGame = true,
            }.TryBuild(null, out _)!);
            Assert.That((After(host, "--new-empire-spawn"), After(host, "--new-empire-host-timeout")), Is.EqualTo(("host", "90")));
            Assert.That(host, Has.Member("--allow-new-empires-midgame"));
        }

        [Test]
        public void Out_of_range_rules_are_refused()
        {
            new HostSettingsDraft { NewEmpiresOverride = true, NewEmpiresEnabled = true, NewEmpirePremades = 99 }.TryBuild(null, out var errors);
            Assert.That(errors, Has.Some.Contains("Pre-made"));
            new HostSettingsDraft { NewEmpiresOverride = true, NewEmpiresEnabled = true, NewEmpireHostTimeoutSeconds = 1 }.TryBuild(null, out errors);
            Assert.That(errors, Has.Some.Contains("seconds"));
        }
    }
}
