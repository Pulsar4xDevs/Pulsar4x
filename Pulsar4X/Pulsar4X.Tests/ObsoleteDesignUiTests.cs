using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Backlog 32 slice 2: the client's obsolete-design filter, row label and mark obsolete / current
/// command. No ImGui. The end-to-end picker check is in ObsoleteDesignTests. See docs/plans/obsolete-designs.md.</summary>
[TestFixture]
public class ObsoleteDesignUiTests
{
    static ConstructibleItemView Item(string id, string name, bool obsolete = false)
        => new(id, name, 1, 1, false) { ComponentType = "Engine", MountFlags = ComponentMountFlags.ShipComponent, IsObsolete = obsolete };

    [Test]
    public void Visible_HidesObsoleteOnlyWhenAsked()
    {
        var items = new[] { ("Ion Drive", false), ("Old Drive", true), ("Warp Coil", false) };

        Assert.That(ObsoleteDesignUi.Visible(items, i => i.Item2, hideObsolete: true).Select(i => i.Item1),
            Is.EqualTo(new[] { "Ion Drive", "Warp Coil" }));
        Assert.That(ObsoleteDesignUi.Visible(items, i => i.Item2, hideObsolete: false).Select(i => i.Item1),
            Is.EqualTo(new[] { "Ion Drive", "Old Drive", "Warp Coil" }));
        Assert.That(ObsoleteDesignUi.AnyObsolete(items, i => i.Item2), Is.True);
    }

    [Test]
    public void Visible_WithNoObsoleteDesigns_KeepsEveryItemInOrder()
    {
        var items = new[] { "Scout", "Freighter", "Tug" };
        Assert.That(ObsoleteDesignUi.Visible(items, _ => false, hideObsolete: true), Is.EqualTo(items));
        Assert.That(ObsoleteDesignUi.AnyObsolete(items, _ => false), Is.False);
    }

    [Test]
    public void Label_TagsObsoleteRowsOnly()
    {
        Assert.That(ObsoleteDesignUi.Label("Old Drive", true), Is.EqualTo("Old Drive (obsolete)"));
        Assert.That(ObsoleteDesignUi.Label("Ion Drive", false), Is.EqualTo("Ion Drive"));
    }

    [Test]
    public void Toggle_BuildsTheCommandThatFlipsTheFlag()
    {
        Assert.That(ObsoleteDesignUi.ToggleComponent(7, "part-1", obsolete: false),
            Is.EqualTo(new SetComponentDesignObsoleteCommand(7, "part-1", Obsolete: true)));
        Assert.That(ObsoleteDesignUi.ToggleComponent(7, "part-1", obsolete: true),
            Is.EqualTo(new SetComponentDesignObsoleteCommand(7, "part-1", Obsolete: false)));
        Assert.That(ObsoleteDesignUi.ToggleShip(7, "hull-1", obsolete: false),
            Is.EqualTo(new SetShipDesignObsoleteCommand(7, "hull-1", Obsolete: true)));
        Assert.That(ObsoleteDesignUi.ToggleShip(7, "hull-1", obsolete: true),
            Is.EqualTo(new SetShipDesignObsoleteCommand(7, "hull-1", Obsolete: false)));

        Assert.That(ObsoleteDesignUi.ToggleLabel(false), Is.EqualTo("Mark obsolete"));
        Assert.That(ObsoleteDesignUi.ToggleLabel(true), Is.EqualTo("Mark current"));
    }

    [Test]
    public void ProductionPicker_HidesObsoleteByDefault_AndShowsThemWhenUnticked()
    {
        var items = new[] { Item("a", "Ion Drive"), Item("b", "Old Drive", obsolete: true) };
        var widget = new DesignFilterWidget();

        Assert.That(widget.HideObsolete, Is.True);
        Assert.That(widget.Filter(items, DesignFilterWidget.DescribeConstructible).Select(i => i.Name),
            Is.EqualTo(new[] { "Ion Drive" }));

        widget.HideObsolete = false;
        Assert.That(widget.Filter(items, DesignFilterWidget.DescribeConstructible).Select(i => i.Name),
            Is.EqualTo(new[] { "Ion Drive", "Old Drive" }));
    }

    [Test]
    public void ProductionPicker_ResetKeepsHideObsolete()
    {
        var widget = new DesignFilterWidget { SearchText = "drive" };
        widget.Reset();
        Assert.That(widget.HideObsolete, Is.True);
    }

    [Test]
    public void ProductionPicker_WithNoObsoleteDesigns_IsUnchanged()
    {
        var items = new[] { Item("a", "Ion Drive"), Item("b", "Warp Coil") };
        Assert.That(new DesignFilterWidget().Filter(items, DesignFilterWidget.DescribeConstructible), Is.EqualTo(items));
        Assert.That(DesignFilterWidget.DescribeConstructible(items[0]).IsObsolete, Is.False);
    }
}
