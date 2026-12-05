using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests.Hosting
{
    [TestFixture]
    public class InClientHostingAutosaveTests
    {
        [Test]
        public void Slot_labels_are_Autosave_N()
        {
            Assert.That(AutosaveListing.SlotLabel(1), Is.EqualTo("Autosave 1"));
            Assert.That(AutosaveListing.SlotLabel(12), Is.EqualTo("Autosave 12"));
            Assert.That(AutosaveListing.UnderSaveLabel(2), Is.EqualTo("    Autosave 2"));
            Assert.That(AutosaveListing.OrphanLabel("My Game", 3), Is.EqualTo("My Game — Autosave 3"));
        }

        [Test]
        public void Extras_group_under_the_base_save_newest_first_and_mark_orphans()
        {
            var t1 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            var t2 = new DateTime(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);
            var t3 = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
            // Engine List is newest first overall.
            var autos = new[]
            {
                new AutosaveListEntry("/s/My Game.autosave2", "My Game", 2, t2),
                new AutosaveListEntry("/s/Other.autosave1", "Other", 1, t3),
                new AutosaveListEntry("/s/My Game.autosave1", "My Game", 1, t1),
            };
            var extras = AutosaveListing.ToDialogExtras(autos, new[] { "My Game.sav", "readme.txt" });
            Assert.That(extras.Count, Is.EqualTo(3));

            var g2 = extras.Single(e => e.Name == "My Game.autosave2");
            Assert.That(g2.DisplayName, Is.EqualTo("    Autosave 2"));
            Assert.That(g2.GroupKey, Is.EqualTo("My Game"));
            Assert.That(g2.GroupOrder, Is.EqualTo(1), "newest autosave in the group sits first under the save");

            var g1 = extras.Single(e => e.Name == "My Game.autosave1");
            Assert.That(g1.DisplayName, Is.EqualTo("    Autosave 1"));
            Assert.That(g1.GroupOrder, Is.EqualTo(2));

            var orphan = extras.Single(e => e.Name == "Other.autosave1");
            Assert.That(orphan.DisplayName, Is.EqualTo("Other — Autosave 1"));
            Assert.That(orphan.GroupKey, Is.EqualTo("Other"));
        }

        [Test]
        public void Merge_and_sort_puts_autosaves_under_the_base_save()
        {
            var baseTime = new DateTime(2026, 12, 1);
            var newer = new DateTime(2026, 12, 5);
            var listed = new List<FileDialogLogic.Entry>
            {
                new("Other.sav", false, baseTime, 10),
                new("My Game.sav", false, baseTime, 20),
                new("mods", true, baseTime, null),
            };
            var extras = new[]
            {
                new FileDialogLogic.ExtraEntry("My Game.autosave2", "    Autosave 2", newer, 5, "My Game", 1),
                new FileDialogLogic.ExtraEntry("My Game.autosave1", "    Autosave 1", baseTime, 5, "My Game", 2),
            };
            var merged = FileDialogLogic.MergeExtras(listed, extras);
            var sorted = FileDialogLogic.SortEntries(merged, FileDialogLogic.SortColumn.Name, FileDialogLogic.SortOrder.Ascending);
            Assert.That(sorted.Select(e => e.Name).ToArray(), Is.EqualTo(new[]
            {
                "mods",
                "My Game.sav",
                "My Game.autosave2",
                "My Game.autosave1",
                "Other.sav",
            }));
            Assert.That(FileDialogLogic.DisplayName(sorted[2]), Is.EqualTo("    Autosave 2"));
            Assert.That(sorted[1].GroupKey, Is.EqualTo("My Game"));
            Assert.That(sorted[1].GroupOrder, Is.EqualTo(0));
        }

        [Test]
        public void Settings_Validate_matches_the_engine_ranges()
        {
            Assert.That(new AutosaveSettings().Validate(), Is.Null);
            Assert.That(new AutosaveSettings { Enabled = true, IntervalDays = 1, Count = 3 }.Validate(), Is.Null);
            Assert.That(new AutosaveSettings { IntervalDays = 0 }.Validate(), Does.Contain("interval"));
            Assert.That(new AutosaveSettings { IntervalDays = 3651 }.Validate(), Does.Contain("interval"));
            Assert.That(new AutosaveSettings { Count = 0 }.Validate(), Does.Contain("number of autosaves"));
            Assert.That(new AutosaveSettings { Count = 21 }.Validate(), Does.Contain("number of autosaves"));
        }

        [Test]
        public void Host_arguments_omit_autosave_flags_unless_the_host_sets_them()
        {
            var launch = Launch(new HostSettings());
            var args = ServerHostCommand.BuildArguments(launch).ToList();
            Assert.That(args, Does.Not.Contain("--autosave"));
            Assert.That(args, Does.Not.Contain("--no-autosave"));
            Assert.That(args, Does.Not.Contain("--autosave-interval-days"));
            Assert.That(args, Does.Not.Contain("--autosave-count"));
            Assert.That(args, Does.Not.Contain("--autosave-dir"));
        }

        [Test]
        public void Host_arguments_pass_autosave_flags_when_set_and_no_autosave_is_only_the_off_flag()
        {
            var on = ServerHostCommand.BuildArguments(Launch(new HostSettings
            {
                AutosaveEnabled = true, AutosaveIntervalDays = 1, AutosaveCount = 5,
            })).ToList();
            Assert.That(on, Does.Contain("--autosave"));
            int i = on.IndexOf("--autosave-interval-days");
            Assert.That(i, Is.GreaterThanOrEqualTo(0));
            Assert.That(on[i + 1], Is.EqualTo("1"));
            int c = on.IndexOf("--autosave-count");
            Assert.That(on[c + 1], Is.EqualTo("5"));

            var off = ServerHostCommand.BuildArguments(Launch(new HostSettings { AutosaveEnabled = false })).ToList();
            Assert.That(off, Does.Contain("--no-autosave"));
            Assert.That(off, Does.Not.Contain("--autosave-interval-days"));
            Assert.That(off, Does.Not.Contain("--autosave-count"));

            var dir = ServerHostCommand.BuildArguments(Launch(new HostSettings { AutosaveDir = " /tmp/auto " })).ToList();
            int d = dir.IndexOf("--autosave-dir");
            Assert.That(dir[d + 1], Is.EqualTo("/tmp/auto"));
        }

        [Test]
        public void Host_a_save_keeps_the_saves_autosave_until_the_host_changes_it()
        {
            var keep = new HostSettingsDraft { AutosaveOverride = false, AutosaveEnabled = false, AutosaveIntervalDays = 9 };
            var kept = keep.TryBuild(null, out var keepErrors);
            Assert.That(keepErrors, Is.Empty);
            Assert.That(kept, Is.Not.Null);
            Assert.That(kept!.AutosaveEnabled, Is.Null);
            Assert.That(kept.AutosaveIntervalDays, Is.Null);
            Assert.That(kept.AutosaveCount, Is.Null);

            var change = new HostSettingsDraft
            {
                AutosaveOverride = true, AutosaveEnabled = true,
                AutosaveIntervalDays = 2, AutosaveCount = 4,
            };
            var built = change.TryBuild(null, out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(built!.AutosaveEnabled, Is.True);
            Assert.That(built.AutosaveIntervalDays, Is.EqualTo(2));
            Assert.That(built.AutosaveCount, Is.EqualTo(4));

            var bad = new HostSettingsDraft { AutosaveOverride = true, AutosaveEnabled = true, AutosaveIntervalDays = 0, AutosaveCount = 3 };
            Assert.That(bad.TryBuild(null, out var badErrors), Is.Null);
            Assert.That(badErrors, Is.Not.Empty);
        }

        [Test]
        public void A_doomed_pending_vote_stays_open_with_hidden_tallies_and_answered_counts()
        {
            // Approvals + Pending < Needed, but not everyone has answered: stays pending (tallies hidden).
            var pending = new SmVoteStatus(
                Guid.Parse("11111111-2222-3333-4444-555555555555"),
                SmVoteState.Open, SmActionKind.Reveal, SmRequesterRole.Host, SmConsentMode.Percent, 60,
                Eligible: 3, Needed: 2, Approvals: 0, Declines: 1, Pending: 2,
                ExpiresUtc: new DateTime(2030, 1, 1, 0, 1, 0, DateTimeKind.Utc),
                ServerNowUtc: new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                TalliesHidden: true);
            Assert.That(SmPromptModel.Result(pending), Is.Null, "not refused until everyone has answered or the deadline");
            Assert.That(SmPromptModel.AnsweredLine(pending), Is.EqualTo("1 of 3 have answered"));
            Assert.That(pending.TalliesHidden, Is.True);

            var refused = pending with { State = SmVoteState.Refused, Pending = 0, Declines = 3, Approvals = 0, TalliesHidden = false };
            Assert.That(SmPromptModel.Result(refused), Does.Contain("refused").IgnoreCase);
            Assert.That(SmPromptModel.Result(refused), Does.Contain("3 declined"));
        }

        static HostLaunch Launch(HostSettings settings)
            => new("/saves/a.sav", "/mods", "/h/save.tokens.json", "/h/server.log", settings);
    }
}
