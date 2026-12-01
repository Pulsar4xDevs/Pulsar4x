using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;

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

    [Test]
    public void EntityCard_PrefersAnAlreadyOpenCardForTheSameBody()
    {
        var same = new EntityCard("a", 10, "sol");
        same.SetActive(true);
        var other = new EntityCard("b", 11, "sol");
        other.SetActive(true);
        var idle = new EntityCard("c", 12, "sol");

        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle, other, same }, 10, "sol"), Is.SameAs(same));
        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle, other }, 99, "sol"), Is.SameAs(other),
            "an already-open card is reused for a different body");
        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle }, 99, "sol"), Is.SameAs(idle));
        Assert.That(EntityCardExtensions.PreferExistingCard(Array.Empty<EntityCard>(), 1, "sol"), Is.Null);
    }

    [Test]
    public void MapIcons_StayClickableWhenTheLabelIsHidden()
    {
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: false, isLabel: false, labelShown: false), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: false, isLabel: true, labelShown: true), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: true, labelShown: false), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: true, labelShown: true), Is.True);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: false, labelShown: false), Is.True,
            "body icons stay enabled when the name is hidden");
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: false, labelShown: true), Is.True);
    }
}
