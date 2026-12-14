using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Which basemod designer sliders run on a log scale, and which were turned from decimal into
/// whole-number sliders (plan: docs/plans/battery-log-slider.md, "Designer log-scale sliders").
/// The lists are exact, so a slider cannot gain or lose a log scale without this test changing.
/// </summary>
[TestFixture]
public class DesignerSliderTemplateTests
{
    static readonly string[] WholeNumberLogScale =
    {
        "asteroid-miner/Mining Rate",
        "battery-bank/Mass",
        "crew-quarters/Berths",
        "dedicated-mine/Area",
        "grid-battery/Mass",
        "launch-complex/Max Tonnage",
        "mantle-mine/Area",
        "passenger-hold/Berths",
        "seabed-mine/Area",
        "spice-harvester/Area",
        "warehouse-site/Storage Volume",
        // Decimal log candidates that became whole-number sliders.
        "admin-complex/Office Space",
        "automine/Size",
        "laser-weapon/Chamber Volume",
        "missile-warhead-aphe/Explosive Mass",
        "missile-warhead-he/Explosive Mass",
        "missile-warhead-hesh/Explosive Mass",
        "missile-warhead-shaped/Explosive Mass",
        "ordnance-cargo-hold/Rack Size",
        "rtg/Mass",
        "solar-farm/Area",
        "solarArray/Area",
    };

    static readonly string[] DecimalLogScale =
    {
        "active-sensor/Antenna Size",
        "active-sensor/Resolution",
        "active-sensor/Scan Time",
        "active-sensor/Torch Power",
        "beam-fire-control/Torch Wavelength",
        "fission-plant/Size",
        "fuel-farm/Tank Volume",
        "fuel-tank/Tank Radius",
        "fuel-tank/Tank Volume",
        "laser-weapon/Focal Length",
        "laser-weapon/Lens Diameter",
        "laser-weapon/Power Input",
        "laser-weapon/Radiator Volume",
        "laser-weapon/Target Wavelength",
        "missile-electronics-suite/Antenna Size",
        "missile-electronics-suite/Data Link Range",
        "missile-electronics-suite/Proximity Standoff",
        "missile-electronics-suite/Resolution",
        "missile-electronics-suite/Scan Time",
        "missile-electronics-suite/Seeker Torch Power",
        "missile-launcher/Max Calibre",
        "missile-liquid-engine/Diameter",
        "missile-srb/Diameter",
        "missile-warhead-aphe/Diameter",
        "missile-warhead-aphe/Fuze Delay",
        "missile-warhead-aphe/Internal Frag Mass",
        "missile-warhead-aphe/Penetrator Mass",
        "missile-warhead-aphe/Penetrator Radius",
        "missile-warhead-he/Diameter",
        "missile-warhead-hesh/Diameter",
        "missile-warhead-hesh/Pad Radius",
        "missile-warhead-laser/Detonation Standoff",
        "missile-warhead-laser/Device Yield",
        "missile-warhead-laser/Diameter",
        "missile-warhead-laser/Laser Wavelength",
        "missile-warhead-laser/Max Effective Standoff",
        "missile-warhead-laser/Rod Divergence",
        "missile-warhead-shaped/Diameter",
        "missile-warhead-shaped/Liner Radius",
        "missile-warhead-submunitions/Bay Capacity",
        "missile-warhead-submunitions/Diameter",
        "missile-warhead-submunitions/Release Range",
        "ordnance-cargo-hold/Cargo Transfer Rate",
        "ordnance-cargo-hold/Transfer Range",
        "oxidiser-turbine/Size",
        "passive-sensor/Antenna Size",
        "passive-sensor/Resolution",
        "passive-sensor/Scan Time",
        "reactor/Lifetime",
        "thermal-plant/Output",
    };

    // Min/max range pairs on a log track (the low property carries the pair).
    static readonly string[] RangeLogScale =
    {
        "active-sensor/Min Detection Wavelength",
        "missile-electronics-suite/Min Detection Wavelength",
        "passive-sensor/Min Detection Wavelength",
    };

    // Log sliders whose ends follow the detector techs (a sensor band, the fire control's torch wavelength).
    static readonly string[] TechBoundLogScale = RangeLogScale.Append("beam-fire-control/Torch Wavelength").ToArray();

    static readonly string[] ConvertedToWholeNumber =
    {
        "admin-complex/Office Space",
        "automine/Size",
        "farm-site/Size",
        "laser-weapon/Chamber Volume",
        "logistics-office/Logistic Capacity",
        "logistics-office-site/Logistic Capacity",
        "missile-warhead-aphe/Explosive Mass",
        "missile-warhead-he/Explosive Mass",
        "missile-warhead-he/Frag Count",
        "missile-warhead-hesh/Explosive Mass",
        "missile-warhead-shaped/Explosive Mass",
        "missile-warhead-submunitions/Submunition Count",
        "missile-srb/Engine Mass",
        "ordnance-cargo-hold/Rack Size",
        "reactor/Mass",
        "refinery/Size",
        "refinery-site/Size",
        "rtg/Mass",
        "ship-command/Console Space",
        "solar-farm/Area",
        "solarArray/Area",
    };

    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void Load()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
    }

    IEnumerable<(string key, ComponentTemplatePropertyBlueprint property)> Properties()
    {
        foreach (var template in _store.ComponentTemplates.Values)
            foreach (var property in template.Properties ?? new List<ComponentTemplatePropertyBlueprint>())
                yield return (template.UniqueID + "/" + property.Name, property);
    }

    [Test]
    public void LogScale_IsOnExactlyTheListedWholeNumberSliders()
    {
        var found = Properties()
            .Where(p => p.property.LogScale && p.property.GuiHint == GuiHint.GuiSelectionMaxMinInt)
            .Select(p => p.key).OrderBy(k => k, System.StringComparer.Ordinal).ToList();
        Assert.That(found, Is.EqualTo(WholeNumberLogScale.OrderBy(k => k, System.StringComparer.Ordinal)));
    }

    [Test]
    public void LogScale_IsOnExactlyTheListedDecimalSliders()
    {
        var found = Properties()
            .Where(p => p.property.LogScale && p.property.GuiHint == GuiHint.GuiSelectionMaxMin)
            .Select(p => p.key).OrderBy(k => k, System.StringComparer.Ordinal).ToList();
        Assert.That(found, Is.EqualTo(DecimalLogScale.OrderBy(k => k, System.StringComparer.Ordinal)));
    }

    [Test]
    public void LogScale_IsOnExactlyTheListedRangeSliders()
    {
        var found = Properties()
            .Where(p => p.property.LogScale && p.property.GuiHint == GuiHint.GuiSelectionMinMaxRange)
            .Select(p => p.key).OrderBy(k => k, System.StringComparer.Ordinal).ToList();
        Assert.That(found, Is.EqualTo(RangeLogScale.OrderBy(k => k, System.StringComparer.Ordinal)));
    }

    [Test]
    public void LogScale_IsOnlyOnSliders_AndEachHasAPositiveMinBelowItsMax()
    {
        foreach (var (key, property) in Properties().Where(p => p.property.LogScale))
        {
            Assert.That(property.GuiHint, Is.EqualTo(GuiHint.GuiSelectionMaxMin).Or.EqualTo(GuiHint.GuiSelectionMaxMinInt).Or.EqualTo(GuiHint.GuiSelectionMinMaxRange), key);
            if (!double.TryParse(property.MinFormula, NumberStyles.Float, CultureInfo.InvariantCulture, out double min))
            {
                // A sensor band's track ends follow the detector techs; SensorPhase3Tests checks them in a game.
                Assert.That(TechBoundLogScale, Does.Contain(key), key + " min is not a plain number");
                continue;
            }
            Assert.That(min, Is.GreaterThan(0), key);
            if (double.TryParse(property.MaxFormula, NumberStyles.Float, CultureInfo.InvariantCulture, out double max))
                Assert.That(max, Is.GreaterThan(min), key);
        }
    }

    [Test]
    public void ConvertedSliders_AreWholeNumber_WithWholeBounds()
    {
        foreach (var key in ConvertedToWholeNumber)
        {
            var property = Properties().Single(p => p.key == key).property;
            Assert.That(property.GuiHint, Is.EqualTo(GuiHint.GuiSelectionMaxMinInt), key);
            foreach (var formula in new[] { property.MinFormula, property.MaxFormula, property.StepFormula, property.PropertyFormula })
            {
                Assert.That(double.TryParse(formula, NumberStyles.Float, CultureInfo.InvariantCulture, out double value), Is.True, key + ": " + formula);
                Assert.That(value, Is.EqualTo(System.Math.Floor(value)), key + ": " + formula);
                Assert.That(value, Is.LessThanOrEqualTo(int.MaxValue), key + ": " + formula);
            }
        }
    }
}
