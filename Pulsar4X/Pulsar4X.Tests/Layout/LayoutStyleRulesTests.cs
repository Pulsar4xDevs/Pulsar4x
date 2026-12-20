using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>Layout styles to and from the API's <see cref="ShipLayoutRules"/>, and the ids the designer gives new house styles.</summary>
[TestFixture]
public class LayoutStyleRulesTests
{
    [Test]
    public void Rules_RoundTripEveryField()
    {
        var resolved = LayoutStyle.Resolve(LayoutStylePresets.SlimFreighter) with
        {
            NoseShape = HullEndShape.Taper, SternShape = HullEndShape.Rounded, SternFineness = 0.8, SideSlopeDeg = 30, SolarFace = LayoutFace.Port | LayoutFace.Fore,
            StraddleInsideFraction = 0.4, MountSpacingM = 0.3, ExternalStandoffM = 0.2, PlumeHalfAngleDeg = 20,
            CrossSection = HullSectionShape.Blocky, CornerRounding = 0.15, HullMoulding = 0.5, ArmorStandoffM = 0.75,
        };
        var style = LayoutStyle.From(resolved, "house-x", "House X");
        var back = LayoutStyleRules.FromRules(LayoutStyleRules.ToRules(style), "house-x", "House X", LayoutStyleScope.Faction, out var error);
        Assert.That(error, Is.Null);
        Assert.That(LayoutStyle.Resolve(back!) with { CoreOrderForeToAft = resolved.CoreOrderForeToAft, ProtectFirst = resolved.ProtectFirst },
            Is.EqualTo(resolved with { Id = "house-x", Name = "House X" }));
        Assert.That(back!.CoreOrderForeToAft, Is.EqualTo(resolved.CoreOrderForeToAft));

        var empty = LayoutStyleRules.FromRules(new ShipLayoutRules(), "d", null, LayoutStyleScope.Design, out _);
        Assert.That(empty!.IsEmpty, Is.True, "nothing set inherits everything");
        Assert.That(LayoutStyleRules.FromRules(new ShipLayoutRules(SolarFace: "None"), "d", null, LayoutStyleScope.Design, out error), Is.Null);
        Assert.That(LayoutStyleRules.FromRules(new ShipLayoutRules(NoseShape: "9"), "d", null, LayoutStyleScope.Design, out error), Is.Null,
            "a number that is not a shape");
        Assert.That(LayoutStyleRules.FromRules(new ShipLayoutRules(CrossSection: "Round"), "d", null, LayoutStyleScope.Design, out error), Is.Null,
            "not a cross-section");
        Assert.That(error, Is.Not.Null);
    }

    [Test]
    public void HouseStyleId_IsTheNameInLowerCase_MadeUnique()
    {
        Assert.That(LayoutStylePanel.HouseStyleId("Belter Brick", new string[0]), Is.EqualTo("house-belter-brick"));
        Assert.That(LayoutStylePanel.HouseStyleId("  MCRN: Line!  ", new string[0]), Is.EqualTo("house-mcrn-line"));
        Assert.That(LayoutStylePanel.HouseStyleId("Belter Brick", new[] { "house-belter-brick", "house-belter-brick-2" }), Is.EqualTo("house-belter-brick-3"));
        Assert.That(LayoutStylePanel.HouseStyleId("???", new string[0]), Is.EqualTo("house-style"));
    }
}
