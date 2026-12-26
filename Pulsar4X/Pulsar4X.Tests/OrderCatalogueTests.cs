using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using static Pulsar4X.Client.FleetWindow;

namespace Pulsar4X.Tests;

/// <summary>The Orders tab's list: which orders a ship or fleet is offered, and under what heading (<see cref="OrderCatalogue"/>).</summary>
[TestFixture]
public class OrderCatalogueTests
{
    static readonly OrderFacts Everything = new()
    {
        GeoSurvey = true, GravSurvey = true, Mine = true, Bootstrap = true, Warp = true, Thrust = true, Fuel = true,
        CanTow = true, GeoSite = "Luna", GravSite = "Anomaly 1",
    };

    static IEnumerable<OrderFacts> Units()
    {
        yield return new OrderFacts();
        yield return Everything;
        yield return Everything with { Goals = false };
        yield return Everything with { Fleet = true };
        yield return Everything with { Towing = true };
    }

    [TestCaseSource(nameof(Units))]
    public void EveryOrderHasItsOwnIdAndNameAndCanBeFoundAgain(object facts)
    {
        var list = OrderCatalogue.For((OrderFacts)facts);

        Assert.That(list.Select(c => c.Id), Is.Unique);
        Assert.That(list.Select(c => c.Name), Is.Unique);
        foreach (var choice in list.Where(c => c.Tool == OrderTool.None))
            Assert.That(OrderCatalogue.Find(list, choice.Type, choice.Plot, choice.PickBody), Is.SameAs(choice), choice.Id);
    }

    [Test]
    public void ACaptainGetsGoalsAndThePlottedOrdersUnderOneHeading()
    {
        var list = OrderCatalogue.For(Everything);

        Assert.That(list.Where(c => c.Plot && c.Type != IssueOrderType.PlotTow).Select(c => c.Group), Is.All.EqualTo(OrderGroup.ByHand));
        Assert.That(list.Where(c => !c.Plot).Select(c => c.Group), Has.None.EqualTo(OrderGroup.ByHand));
    }

    [Test]
    public void AnEmptyChairOnlyPlotsUnderTheUsualHeadings()
    {
        var list = OrderCatalogue.For(Everything with { Goals = false });

        Assert.That(list.All(c => c.Plot), Is.True);
        Assert.That(list.First(c => c.Type == IssueOrderType.MoveTo).Group, Is.EqualTo(OrderGroup.Movement));
        Assert.That(list.First(c => c.PickBody).TutorialId, Is.EqualTo("fleet-plot:GeoSurvey"));
        Assert.That(list.First(c => c.Type == IssueOrderType.LoadGoods).Group, Is.EqualTo(OrderGroup.Cargo));
    }

    [Test]
    public void AFleetIsNotPlotted()
        => Assert.That(OrderCatalogue.For(Everything with { Fleet = true }).Any(c => c.Plot), Is.False);

    [Test]
    public void OrdersTheShipHasNoPartsForAreNotListed()
    {
        var types = OrderCatalogue.For(new OrderFacts()).Select(c => c.Type).ToList();

        Assert.That(types, Has.None.AnyOf(IssueOrderType.GeoSurvey, IssueOrderType.GravSurvey, IssueOrderType.MineAsteroids,
            IssueOrderType.Bootstrap, IssueOrderType.PlotTow, IssueOrderType.PlotWarpTo, IssueOrderType.PlotCircularise));
        Assert.That(types, Does.Contain(IssueOrderType.MoveTo));
    }

    [Test]
    public void RefusalsGreyWhatTheyAreAbout()
    {
        var noJump = OrderCatalogue.For(new OrderFacts { JumpRefusal = "No jump drive." });
        Assert.That(noJump.Where(c => c.Refusal != null).Select(c => c.Type), Is.EqualTo(new[] { IssueOrderType.Jump }));

        Assert.That(OrderCatalogue.For(Everything with { Refusal = "In tow." }).Select(c => c.Refusal), Is.All.EqualTo("In tow."));
    }

    [Test]
    public void SearchFindsWordsInNamesFirst()
    {
        var list = OrderCatalogue.For(Everything);

        Assert.That(OrderCatalogue.Search(list, "geo").First().Name, Is.EqualTo("Geo survey"));
        Assert.That(OrderCatalogue.Search(list, "ORBIT match").First().Name, Is.EqualTo("Match orbit"));
        Assert.That(OrderCatalogue.Search(list, "zzz"), Is.Empty);
    }

    [TestCase("MoveTo", "Move to")]
    [TestCase("GeoSurvey", "Geo survey")]
    [TestCase("Wait", "Wait")]
    [TestCase("Move to", "Move to")]
    [TestCase("", "")]
    public void GoalNamesReadAsWords(string name, string title) => Assert.That(OrderCatalogue.GoalTitle(name), Is.EqualTo(title));
}
