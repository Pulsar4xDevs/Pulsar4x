using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>The one filter over a designer's templates and designs, and the designs narrowed to a picked template.</summary>
[TestFixture]
public class DesignerListsTests
{
    record Item(string Id, string Name, string Template, string Type, string Category, bool Obsolete = false);

    static readonly List<Item> Templates = new()
    {
        new("factory", "Factory", "factory", "Industry", "Colony"),
        new("mine", "Mine", "mine", "Mining", "Colony"),
        new("crate", "Crate", "crate", "Storage", "Prefab"),
    };

    static readonly List<Item> Designs = new()
    {
        new("f1", "Factory 500", "factory", "Industry", "Colony"),
        new("f2", "Big Works", "factory", "Industry", "Colony"),
        new("f3", "Old Works", "factory", "Industry", "Colony", true),
        new("m1", "Mine 10", "mine", "Mining", "Colony"),
        new("own", "My Mine", "mine", "Mining", "Your own"),
    };

    static DesignFilterEntry Describe(Item i) => new(i.Name, i.Category, i.Type, Templates.First(t => t.Id == i.Template).Name) { IsObsolete = i.Obsolete };

    static string[] T(DesignerLists l) => l.Templates(Templates, Describe).Select(i => i.Id).ToArray();
    static string[] D(DesignerLists l) => l.Designs(Designs, Describe, i => i.Template).Select(i => i.Id).ToArray();

    [Test]
    public void OneFilter_NarrowsBothLists()
    {
        var lists = new DesignerLists();
        lists.Filter.SelectedType = "Mining";
        Assert.That(T(lists), Is.EqualTo(new[] { "mine" }));
        Assert.That(D(lists), Is.EqualTo(new[] { "m1", "own" }));
        lists.Filter.Reset();
        lists.Filter.SearchText = "factory";
        Assert.That(T(lists), Is.EqualTo(new[] { "factory" }));
        Assert.That(D(lists), Is.EqualTo(new[] { "f1", "f2" }), "a design is found by its template's name");
    }

    [Test]
    public void AChoiceOnlyOneListHas_IsKept()
    {
        var lists = new DesignerLists();
        lists.Filter.SelectedCategory = "Prefab";
        Assert.That(D(lists), Is.Empty);
        Assert.That(lists.Filter.SelectedCategory, Is.EqualTo("Prefab"));
        Assert.That(T(lists), Is.EqualTo(new[] { "crate" }));
    }

    [Test]
    public void ACategoryOnlyDesignsHave_LeavesTheTemplates()
    {
        var lists = new DesignerLists();
        lists.Filter.SelectedCategory = "Your own";
        Assert.That(T(lists), Has.Length.EqualTo(3));
        Assert.That(D(lists), Is.EqualTo(new[] { "own" }));
    }

    [Test]
    public void PickingATemplate_NarrowsTheDesigns_UntilAllAreShown()
    {
        var lists = new DesignerLists();
        Assert.That(D(lists), Is.EqualTo(new[] { "f1", "f2", "m1", "own" }));
        lists.PickTemplate("factory");
        Assert.That(D(lists), Is.EqualTo(new[] { "f1", "f2" }));
        lists.Filter.HideObsolete = false;
        Assert.That(D(lists), Is.EqualTo(new[] { "f1", "f2", "f3" }));
        lists.ShowAll();
        Assert.That(D(lists), Has.Length.EqualTo(5));
    }

    [Test]
    public void ADesignOpenedFromElsewhere_IsRevealed()
    {
        var lists = new DesignerLists();
        lists.Reveal("factory");
        Assert.That(lists.NarrowedTo, Is.Null, "opening a design does not narrow the list");
        lists.PickTemplate("factory");
        lists.Reveal("factory");
        Assert.That(lists.NarrowedTo, Is.EqualTo("factory"));
        lists.Reveal("mine");
        Assert.That(lists.NarrowedTo, Is.Null);
    }

    [Test]
    public void TheFiltersChoices_ComeFromBothLists()
    {
        var entries = DesignerLists.Entries(Templates, Describe, Designs, Describe);
        Assert.That(entries, Has.Count.EqualTo(Templates.Count + Designs.Count));
        Assert.That(entries.Any(e => e.IsObsolete), Is.True);
    }
}
