using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

[TestFixture]
public class SjEasyFixUiTests
{
    [Test]
    public void CommanderNameTooltip_ShowsRankAndAssignment()
    {
        var assigned = new CommanderSnapshot(1, "Jane Doe", CommanderKind.Navy, true, 0, 0, DateTime.UnixEpoch)
        {
            Rank = 4,
            RankName = "Captain",
            AssignmentName = "Earth Colony",
        };
        Assert.That(CommanderWindow.NameTooltipText(assigned), Is.EqualTo("Captain\nEarth Colony"));

        var unassigned = assigned with { AssignmentName = null, RankName = null, Rank = 2 };
        Assert.That(CommanderWindow.NameTooltipText(unassigned), Is.EqualTo("Rank 2\nUnassigned"));
    }
}
