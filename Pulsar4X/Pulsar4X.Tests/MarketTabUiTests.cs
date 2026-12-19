using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Market tab hover text for Bid and Ask. No ImGui and no game.</summary>
[TestFixture]
public class MarketTabUiTests
{
    [Test]
    public void BidTooltipSaysTheMarketPaysWhenItBuys()
    {
        string tip = MarketTabUi.BidTooltip;
        Assert.That(tip, Does.StartWith("Bid:"));
        Assert.That(tip, Does.Contain("this market pays"));
        Assert.That(tip, Does.Contain("when it buys"));
        Assert.That(tip, Does.Contain("Buy qty"));
        Assert.That(tip, Does.Not.Contain("charges"));
    }

    [Test]
    public void AskTooltipSaysTheMarketChargesWhenItSells()
    {
        string tip = MarketTabUi.AskTooltip;
        Assert.That(tip, Does.StartWith("Ask:"));
        Assert.That(tip, Does.Contain("this market charges"));
        Assert.That(tip, Does.Contain("when it sells"));
        Assert.That(tip, Does.Contain("Sell qty"));
        Assert.That(tip, Does.Not.Contain("pays when"));
    }

    [Test]
    public void TooltipByFactId()
    {
        Assert.That(MarketTabUi.Tooltip("bid"), Is.EqualTo(MarketTabUi.BidTooltip));
        Assert.That(MarketTabUi.Tooltip("ask"), Is.EqualTo(MarketTabUi.AskTooltip));
        Assert.That(MarketTabUi.Tooltip("spread"), Is.Null);
        Assert.That(MarketTabUi.Tooltip("last"), Is.Null);
    }
}
