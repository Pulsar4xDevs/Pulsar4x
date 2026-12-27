using System;
using NUnit.Framework;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>The shared designer sidebar split (Ground Kit layout) and the custom-vs-stock design colour rule.</summary>
public class DesignerSidebarTests
{
    [Test]
    public void Width_IsFifteenPercent_ButNeverUnder180()
    {
        Assert.That(DesignerSidebar.Width(1600f), Is.EqualTo(240f).Within(0.01f));
        Assert.That(DesignerSidebar.Width(800f), Is.EqualTo(180f).Within(0.01f));
    }

    [Test]
    public void Panels_SplitThirtySeventy_WithTheGapTakenFromTheBottom()
    {
        var sidebar = new System.Numerics.Vector2(200f, 700f);
        var top = DesignerSidebar.TopSize(sidebar);
        var bottom = DesignerSidebar.BottomSize(sidebar, 8f);
        Assert.That(top.Y, Is.EqualTo(210f).Within(0.01f));
        Assert.That(bottom.Y, Is.EqualTo(482f).Within(0.01f));
        Assert.That(top.X, Is.EqualTo(200f));
        Assert.That(bottom.X, Is.EqualTo(200f));
        Assert.That(DesignerSidebar.BottomSize(new System.Numerics.Vector2(200f, 4f), 8f).Y, Is.GreaterThanOrEqualTo(1f));
    }

    [TestCase("default-design-cargo-hold-1t", false)]
    [TestCase("default-ship-design-geo-surveyor", false)]
    [TestCase("flashpoint-a-part-gun", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void NamedIds_AreStockDesigns(string? id, bool custom)
        => Assert.That(DesignerSidebar.IsCustomDesign(id), Is.EqualTo(custom));

    [Test]
    public void GuidIds_AreCustomDesigns()
    {
        Assert.That(DesignerSidebar.IsCustomDesign(Guid.NewGuid().ToString()), Is.True);
        Assert.That(DesignerSidebar.IsCustomDesign(Guid.NewGuid().ToString("N")), Is.True);
    }

    [Test]
    public void ShipsSidebar_GivesThePartsListTheLargerShare_AndTheDesignsTheRest()
    {
        var sidebar = new System.Numerics.Vector2(240f, 800f);
        var top = DesignerSidebar.TopSize(sidebar, DesignerSidebar.PartsTopShare);
        var bottom = DesignerSidebar.BottomSize(sidebar, 8f, DesignerSidebar.PartsTopShare);
        Assert.That(DesignerSidebar.PartsTopShare, Is.EqualTo(0.55f).Within(0.001f));
        Assert.That(top.Y, Is.EqualTo(440f).Within(0.01f));
        Assert.That(bottom.Y, Is.EqualTo(352f).Within(0.01f));
        Assert.That(top.Y + bottom.Y + 8f, Is.EqualTo(sidebar.Y).Within(0.01f), "the lower panel reaches the bottom");
        Assert.That(top.Y, Is.GreaterThan(bottom.Y));
    }
}
