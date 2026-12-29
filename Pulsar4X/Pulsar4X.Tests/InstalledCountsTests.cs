using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The "3 installed" on Production's Add a job and installation tiles.</summary>
[TestFixture]
public class InstalledCountsTests
{
    static InstallationGroup Group(string id, string name, string template, int count) => new(id, name, template, "", count, count, false);

    static ComponentDesignsSnapshot Designs(params (string Id, string Template)[] designs)
    {
        var list = new ComponentDesignSummary[designs.Length];
        for (int i = 0; i < designs.Length; i++)
            list[i] = new ComponentDesignSummary(designs[i].Id, designs[i].Id, designs[i].Template, "Factory");
        return new ComponentDesignsSnapshot { Designs = list };
    }

    [Test]
    public void TheCount_IsOfThatDesign()
    {
        var counts = new InstalledCounts(new InstallationsView(new[] { Group("a", "Factory 500", "Factory", 3), Group("b", "Factory 100", "Factory", 2) }),
            Designs(("a", "factory"), ("b", "factory"), ("c", "factory")), "Earth");
        Assert.That(counts.Count("a"), Is.EqualTo(3));
        Assert.That(counts.Text("a"), Is.EqualTo("3 installed"));
        Assert.That(counts.Text("c"), Is.EqualTo("0 installed"));
    }

    [Test]
    public void TheTip_NamesTheOtherDesignsOfTheTemplate()
    {
        var counts = new InstalledCounts(new InstallationsView(new[]
        {
            Group("a", "Factory 500", "Factory", 3), Group("b", "Factory 100", "Factory", 2), Group("d", "Factory 50", "Factory", 4),
            Group("m", "Mine", "Mine", 9),
        }), Designs(("a", "factory"), ("b", "factory"), ("c", "factory"), ("d", "factory"), ("m", "mine")), "Earth");
        Assert.That(counts.Tip("a"), Is.EqualTo("3 of this design installed at Earth.\nAlso 6 of other Factory designs: Factory 50 (4), Factory 100 (2)."));
        Assert.That(counts.Others("c"), Has.Count.EqualTo(3));
        Assert.That(counts.Tip("m"), Is.EqualTo("9 of this design installed at Earth."));
    }

    [Test]
    public void TemplatesOfTheSameName_StayApart()
    {
        var counts = new InstalledCounts(new InstallationsView(new[] { Group("a", "One", "Factory", 1) }), Designs(("a", "factory"), ("b", "other-factory")));
        Assert.That(counts.Others("b", "Factory"), Is.Empty);
    }

    [Test]
    public void WithoutTheDesignList_TheTemplateNameMatches()
    {
        var counts = new InstalledCounts(new InstallationsView(new[] { Group("a", "One", "Factory", 1) }), null);
        Assert.That(counts.OthersText("b", "Factory"), Is.EqualTo("Also 1 of other Factory designs: One (1)."));
    }

    [Test]
    public void NothingInstalled_CountsNone()
    {
        var counts = new InstalledCounts(null, null);
        Assert.That(counts.Tip("a"), Is.EqualTo("0 of this design installed here."));
    }

    [Test]
    public void OnlyColonyInstallations_AreFacilities()
    {
        var item = new ConstructibleItemView("d", "Design", 100, 1, false);
        Assert.That(InstalledCounts.IsFacility(item with { MountFlags = ComponentMountFlags.PlanetInstallation }), Is.True);
        Assert.That(InstalledCounts.IsFacility(item with { MountFlags = ComponentMountFlags.PlanetInstallation | ComponentMountFlags.ShipCargo }), Is.True);
        Assert.That(InstalledCounts.IsFacility(item with { MountFlags = ComponentMountFlags.ShipComponent }), Is.False);
        Assert.That(InstalledCounts.IsFacility(item with { IsMaterial = true }), Is.False);
        Assert.That(InstalledCounts.IsFacility(item with { IsShipDesign = true }), Is.False);
    }
}
