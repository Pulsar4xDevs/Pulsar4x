using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

[TestFixture]
public class SolarDesignCapabilityTests
{
    [TestCase(100, 0.2, 1, 100)]
    [TestCase(100, 0.2, 3, 300)]
    [TestCase(100, 0.2, 0, 0)]
    [TestCase(0, 0.2, 1, 0)]
    [TestCase(100, 0, 1, 0)]
    public void UI_and_server_share_counted_capable_collector_area_not_watts(
        double area, double quality, int count, double expectedArea)
    {
        var component = Panel(area, quality);
        var collectorArea = ShipDesign.GetSolarCollectionArea(new[] { (component, count) });
        Assert.That(collectorArea, Is.EqualTo(expectedArea));
        var reasons = ShipDesignWindow.GetInvalidDesignReasons(100, 1000, 0.1, 0, 1000, collectorArea);
        Assert.That(reasons.Count, Is.EqualTo(expectedArea > 0 ? 0 : 1));
        // Adding a conventional generator doesn't add its watts to the solar-area metric.
        component.AttributesByType[typeof(EnergyGenerationAtb)] =
            new EnergyGenerationAtb("fissile-fuels", 1, "electricity", 15000, 1000);
        Assert.That(ShipDesign.GetSolarCollectionArea(new[] { (component, count) }), Is.EqualTo(expectedArea));
    }

    [TestCase(double.NaN, 0.2, 1110)]
    [TestCase(double.PositiveInfinity, 0.2, 1110)]
    [TestCase(-1, 0.2, 1110)]
    [TestCase(100, double.NaN, 1110)]
    [TestCase(100, double.PositiveInfinity, 1110)]
    [TestCase(100, -1, 1110)]
    [TestCase(100, 0.2, 0)]
    [TestCase(100, 0.2, -1)]
    [TestCase(100, 0.2, double.NaN)]
    public void Positive_count_malformed_panel_cannot_hide_behind_valid_panel(
        double area, double quality, double cutoff)
    {
        var good = Panel(100, 0.2);
        var bad = Panel(area, quality, cutoff);
        var collection = ShipDesign.GetSolarCollectionArea(new[] { (good, 1), (bad, 1) });
        Assert.That(double.IsNaN(collection), Is.True, "NaN is the invalid-solar-data sentinel");
        Assert.That(double.IsNaN(ShipDesign.GetSolarCollectionArea(new[] { (bad, 1) })), Is.True);
        Assert.That(ShipDesignWindow.GetInvalidDesignReasons(100, 1000, 0.1, 0, 1000, collection),
            Has.Count.EqualTo(1));
        Assert.That(ShipDesign.GetSolarCollectionArea(new[] { (good, 1), (bad, 0) }), Is.EqualTo(100));
        Assert.That(ShipDesignWindow.GetInvalidDesignReasons(100, 1000, 0.1, 15, 1000, collection), Is.Empty,
            "conventional-generator semantics are unchanged even if solar cannot be assessed");
    }

    [Test]
    public void Area_product_and_sum_overflow_fail_closed()
    {
        var panel = Panel(double.MaxValue, 0.2);
        Assert.That(double.IsNaN(ShipDesign.GetSolarCollectionArea(new[] { (panel, 2) })), Is.True);
        Assert.That(double.IsNaN(ShipDesign.GetSolarCollectionArea(new[] { (panel, 1), (panel, 1) })), Is.True);
    }

    [Test]
    public void Multiple_finite_types_and_zero_conversion_panels_are_not_malformed()
    {
        var noCells = new ComponentDesign();
        noCells.AttributesByType[typeof(EnergySolarGenerationAtb)] = new EnergySolarGenerationAtb(new SolarCellStack(Array.Empty<SolarLayer>()), 100);
        Assert.That(ShipDesign.GetSolarCollectionArea(new[] {
            (Panel(100, 0.2), 2), (Panel(40, 0.1), 3), (Panel(100, 0), 1), (Panel(0, 0.2), 1), (noCells, 1) }), Is.EqualTo(320));
    }

    /// <summary>A dead layer does not stop the others, as each layer gives its own current.</summary>
    [TestCase(0.5, 100)]
    [TestCase(0.0, 0)]
    public void A_stack_with_a_dead_layer_collects_while_another_layer_works(double otherQuality, double expectedArea)
    {
        var component = new ComponentDesign();
        component.AttributesByType[typeof(EnergySolarGenerationAtb)] = new EnergySolarGenerationAtb(
            new SolarCellStack(new[] { new SolarLayer("a", 700, otherQuality), new SolarLayer("b", 1100, 0) }), 100);
        Assert.That(ShipDesign.GetSolarCollectionArea(new[] { (component, 1) }), Is.EqualTo(expectedArea));
    }

    private static ComponentDesign Panel(double area, double quality, double cutoff = 1110)
    {
        var component = new ComponentDesign();
        component.AttributesByType[typeof(EnergySolarGenerationAtb)] = SolarSpectrumTests.OneLayer(cutoff, quality, area);
        return component;
    }

    [Test]
    public void Runtime_solar_power_still_depends_on_illumination_not_design_area_alone()
    {
        var panel = SolarSpectrumTests.OneLayer(1100, 0.2, 100);
        Assert.That(EnergyGenHotloopProcessor.AbsorbedPower(panel, new List<EMData>()), Is.Zero);
        var illuminated = new List<EMData> { new() { WaveForm = new EMWaveForm(400, 550, 700), Magnitude = 1 } };
        // All of it absorbed; at 550 nm on average it keeps half its energy, and a fifth of that comes out.
        Assert.That(EnergyGenHotloopProcessor.AbsorbedPower(panel, illuminated), Is.EqualTo(10).Within(1e-9));
    }
}
