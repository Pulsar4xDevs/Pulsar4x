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

    // ----- Follow-up: refit, upgrade, bootstrap pickers and the ship-designer warning -----

    [Test]
    public void RefitAndUpgradePickers_HideObsoleteTargets_AndTagThemWhenShown()
    {
        var refit = new[] { new RefitTargetView("s1", "Scout"), new RefitTargetView("s0", "Old Scout") { IsObsolete = true } };
        Assert.That(ObsoleteDesignUi.Visible(refit, t => t.IsObsolete, hideObsolete: true).Select(t => t.DesignId),
            Is.EqualTo(new[] { "s1" }));
        Assert.That(ObsoleteDesignUi.Visible(refit, t => t.IsObsolete, hideObsolete: false).Select(t => ObsoleteDesignUi.Label(t.Name, t.IsObsolete)),
            Is.EqualTo(new[] { "Scout", "Old Scout (obsolete)" }));

        var upgrade = new[] { new FacilityUpgradeView("f2", "Factory Mk2", "Assemble", 10) { IsObsolete = true } };
        Assert.That(ObsoleteDesignUi.AnyObsolete(upgrade, t => t.IsObsolete), Is.True);
        Assert.That(ObsoleteDesignUi.Visible(upgrade, t => t.IsObsolete, hideObsolete: true), Is.Empty);
    }

    [Test]
    public void Pick_NeverChoosesAnObsoleteRow()
    {
        var rows = new[] { ("old", true), ("a", false), ("b", false) };
        Assert.That(ObsoleteDesignUi.Pick(rows.Select(r => new Row(r.Item1, r.Item2)), r => r.Id, r => r.Obsolete, "b")!.Id, Is.EqualTo("b"));
        Assert.That(ObsoleteDesignUi.Pick(rows.Select(r => new Row(r.Item1, r.Item2)), r => r.Id, r => r.Obsolete, "old")!.Id, Is.EqualTo("a"),
            "a picked design that went obsolete falls back to the first current one");
        Assert.That(ObsoleteDesignUi.Pick(rows.Select(r => new Row(r.Item1, r.Item2)), r => r.Id, r => r.Obsolete, "")!.Id, Is.EqualTo("a"));
        Assert.That(ObsoleteDesignUi.Pick(new[] { new Row("old", true) }, r => r.Id, r => r.Obsolete, "old"), Is.Null);
    }

    sealed record Row(string Id, bool Obsolete);

    [Test]
    public void BootstrapList_DefaultsSkipObsoleteCrates_AndThePickerHidesThem()
    {
        var designs = new ComponentDesignsSnapshot
        {
            Designs = new[]
            {
                new ComponentDesignSummary("a", "Alpha", "t", "T") { IsCrate = true },
                new ComponentDesignSummary("b", "Bravo", "t", "T") { IsCrate = true, IsObsolete = true },
                new ComponentDesignSummary("c", "Charlie", "t", "T") { IsCrate = true },
                new ComponentDesignSummary("d", "Delta", "t", "T") { IsCrate = true, IsObsolete = true },
            },
            BootstrapDefaults = new[] { new BootstrapCrateRequest("a", 2), new BootstrapCrateRequest("b", 1) },
        };

        var list = BootstrapOrderList.FromDefaults(designs);
        Assert.That(list.Requests().Select(r => r.DesignId), Is.EqualTo(new[] { "a" }));

        var addable = list.Addable(designs);
        Assert.That(ObsoleteDesignUi.Visible(addable, d => d.IsObsolete, hideObsolete: true).Select(d => d.Id),
            Is.EqualTo(new[] { "c" }));
        var shown = ObsoleteDesignUi.Visible(addable, d => d.IsObsolete, hideObsolete: false);
        Assert.That(shown.Select(d => d.Id), Is.EqualTo(new[] { "b", "c", "d" }));
        Assert.That(ObsoleteDesignUi.Pick(shown, d => d.Id, d => d.IsObsolete, "b")!.Id, Is.EqualTo("c"),
            "a shown obsolete crate cannot be picked");
    }

    static CargoItemView Crate(int id, string designId, long units, bool crate = true)
        => new(id, designId, "Component", "", units, 0, 0, 0, 0, 0, 0, false) { DesignId = designId, IsCrate = crate };

    /// <summary>Jon (7 Dec 2026): "built obsolete items may ship, with a warning". An obsolete crate design with
    /// crates at the source is listed and pickable (and tagged); one with none stays hidden or unpickable.</summary>
    [Test]
    public void BootstrapPicker_ObsoleteCratesInStockAtTheSource_ArePickable_OthersStayHidden()
    {
        var designs = new ComponentDesignsSnapshot
        {
            Designs = new[]
            {
                new ComponentDesignSummary("a", "Alpha", "t", "T") { IsCrate = true },
                new ComponentDesignSummary("b", "Bravo", "t", "T") { IsCrate = true, IsObsolete = true },
                new ComponentDesignSummary("c", "Charlie", "t", "T") { IsCrate = true },
                new ComponentDesignSummary("d", "Delta", "t", "T") { IsCrate = true, IsObsolete = true },
            },
        };
        var source = new EntitySnapshot
        {
            Id = 10,
            Views = new IComponentView[]
            {
                new CargoStorageView(0, 0, 0)
                {
                    Stores = new[]
                    {
                        new CargoTypeStoreView("general", "General", 0, 0)
                        {
                            // b is in stock; d's line is empty; "x" is not a crate.
                            Items = new[] { Crate(1, "b", 3), Crate(2, "d", 0), Crate(3, "x", 50, crate: false) },
                        },
                    },
                },
            },
        };

        var inStock = ObsoleteDesignUi.CratesAtSource(source);
        Assert.That(inStock, Is.EquivalentTo(new[] { "b" }));
        Assert.That(ObsoleteDesignUi.CratesAtSource(null), Is.Empty);

        var addable = new BootstrapOrderList().Addable(designs);
        bool Blocked(ComponentDesignSummary d) => ObsoleteDesignUi.BlockedCrate(d, inStock);

        var hidden = ObsoleteDesignUi.Visible(addable, Blocked, hideObsolete: true);
        Assert.That(hidden.Select(d => d.Id), Is.EqualTo(new[] { "a", "b", "c" }), "built obsolete crates show even with Hide obsolete");
        Assert.That(ObsoleteDesignUi.Pick(hidden, d => d.Id, Blocked, "b")!.Id, Is.EqualTo("b"), "and can be picked");
        Assert.That(hidden.Where(d => d.IsObsolete && !Blocked(d)).Select(d => ObsoleteDesignUi.Label(d.Name, d.IsObsolete)),
            Is.EqualTo(new[] { "Bravo (obsolete)" }), "tagged with the warning");

        var shown = ObsoleteDesignUi.Visible(addable, Blocked, hideObsolete: false);
        Assert.That(shown.Select(d => d.Id), Is.EqualTo(new[] { "a", "b", "c", "d" }));
        Assert.That(ObsoleteDesignUi.Pick(shown, d => d.Id, Blocked, "d")!.Id, Is.EqualTo("a"),
            "an obsolete design with no crates at the source cannot be picked");

        var empty = ObsoleteDesignUi.CratesAtSource(null);
        Assert.That(ObsoleteDesignUi.Visible(addable, d => ObsoleteDesignUi.BlockedCrate(d, empty), hideObsolete: true).Select(d => d.Id),
            Is.EqualTo(new[] { "a", "c" }), "with no source picked, every obsolete design is hidden as before");
    }

    [Test]
    public void ShipDesignerWarning_NamesEachObsoletePartOnce()
    {
        var none = new[] { ("Ion Drive", false, 2) };
        Assert.That(ObsoleteDesignUi.PartsWarning(none, p => p.Item1, p => p.Item2), Is.Null);
        Assert.That(ObsoleteDesignUi.PartsWarning(System.Array.Empty<(string, bool, int)>(), p => p.Item1, p => p.Item2), Is.Null);

        var one = new[] { ("Ion Drive", false, 2), ("Old Drive", true, 1) };
        Assert.That(ObsoleteDesignUi.PartsWarning(one, p => p.Item1, p => p.Item2), Is.EqualTo("Uses an obsolete part: Old Drive."));

        var several = new[] { ("Old Drive", true, 1), ("Ion Drive", false, 2), ("Old Radar", true, 1), ("Old Drive", true, 3) };
        Assert.That(ObsoleteDesignUi.PartsWarning(several, p => p.Item1, p => p.Item2),
            Is.EqualTo("Uses obsolete parts: Old Drive, Old Radar."));
    }

    [Test]
    public void ShipDesignerWarning_ReadsTheComponentDesignFlag_AsTheDesignerPassesIt()
    {
        var drive = new Pulsar4X.Components.ComponentDesign { UniqueID = "d", Name = "Old Drive" };
        var radar = new Pulsar4X.Components.ComponentDesign { UniqueID = "r", Name = "Radar" };
        var selected = new System.Collections.Generic.List<(Pulsar4X.Components.ComponentDesign design, int count)> { (drive, 1), (radar, 2) };

        Assert.That(ObsoleteDesignUi.PartsWarning(selected, c => c.design.Name, c => c.design.IsObsolete), Is.Null);
        drive.IsObsolete = true;
        Assert.That(ObsoleteDesignUi.PartsWarning(selected, c => c.design.Name, c => c.design.IsObsolete),
            Is.EqualTo("Uses an obsolete part: Old Drive."));
    }
}
