using System.Globalization;
using NUnit.Framework;
using Pulsar4X.Api;

namespace Pulsar4X.Tests;

[TestFixture]
public class StringifyTests
{
    [Test]
    public void Volume_KeepsShipScaleInCubicMetres()
    {
        Assert.AreEqual("1010 m^3", Stringify.Volume(1010));
        Assert.AreEqual("1000 m^3", Stringify.Volume(1000));
        Assert.AreEqual("1 Km^3", Stringify.Volume(1e9));
        Assert.AreEqual("1 Mm^3", Stringify.Volume(1e18));
    }

    [Test]
    public void Area_UsesSquareKilometresAtOneMillionSquareMetres()
    {
        Assert.AreEqual("1000 m^2", Stringify.Area(1000));
        Assert.AreEqual("1 Km^2", Stringify.Area(1e6));
        Assert.AreEqual("1 Mm^2", Stringify.Area(1e12));
    }

    [Test]
    public void VolumeLtr_UsesTheLitrePrefixAndExactBoundaries()
    {
        Assert.AreEqual("1KL", Stringify.VolumeLtr(1));
        Assert.AreEqual("1ML", Stringify.VolumeLtr(1000));
        Assert.AreEqual("1GL", Stringify.VolumeLtr(1e6));
        Assert.AreEqual("1 gigalitre", Stringify.VolumeLtr(1e6, fullSuffix: true));
    }

    [Test]
    public void Velocity_ReadsAsAFractionOfCFromATenthOfLightSpeed()
    {
        const double c = 299_792_458.0;
        Assert.AreEqual("850 m/s", Stringify.Velocity(850));
        Assert.AreEqual(2.5.ToString("0.##") + " Km/s", Stringify.Velocity(2_500));
        Assert.AreEqual("4388 Km/s", Stringify.Velocity(4_388_000));
        Assert.AreEqual("29976 Km/s", Stringify.Velocity(0.09999 * c, "0"), "just under 0.1 c stays in Km/s");
        Assert.AreEqual(0.1.ToString("0.##") + " c", Stringify.Velocity(0.1 * c));
        Assert.AreEqual(0.88.ToString("0.##") + " c", Stringify.Velocity(0.88 * c));
        Assert.AreEqual("1 c", Stringify.Velocity(c));
        Assert.AreEqual(3.48.ToString("0.##") + " c", Stringify.Velocity(3.48 * c));
        Assert.AreEqual(7.5.ToString("0.##") + " c", Stringify.Velocity(7.5 * c), "past int.MaxValue m/s");
    }

    [Test]
    public void Distance_UsesLightSecondsBetweenKilometresAndAu()
    {
        Assert.AreEqual("1 ls", Stringify.Distance(Stringify.LightSecondMetres));
        Assert.AreEqual("2 ls", Stringify.Distance(Stringify.LightSecondMetres * 2));
        Assert.AreEqual("299.792 Km", Stringify.Distance(299792.458)); // just under 1 ls stays in km
        // 0.1 AU is still the AU threshold (~49.9 ls).
        Assert.That(Stringify.Distance(Stringify.AuMetres * 0.1 + 1), Does.EndWith(" AU"));
        Assert.That(Stringify.Distance(Stringify.AuMetres * 0.05), Does.EndWith(" ls"));
    }

    static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    [Test]
    public void Money_UnderAMillion_IsTheFullCurrencyFormat()
    {
        Assert.AreEqual("$0.00", Stringify.Money(0m, 2, Us));
        Assert.AreEqual("$0", Stringify.Money(0m, 0, Us));
        Assert.AreEqual("$12,345.00", Stringify.Money(12_345m, 2, Us));
        Assert.AreEqual("$12,345", Stringify.Money(12_345m, 0, Us));
        Assert.AreEqual("$999,999.99", Stringify.Money(999_999.99m, 2, Us));
        Assert.AreEqual("-$12,345.67", Stringify.Money(-12_345.67m, 2, Us));
    }

    [Test]
    public void Money_FromAMillion_IsShortenedWithTheSignAndSymbolKept()
    {
        Assert.AreEqual("$1.00M", Stringify.Money(1_000_000m, 2, Us));
        Assert.AreEqual("$1.25M", Stringify.Money(1_250_000m, 2, Us));
        Assert.AreEqual("$1.25M", Stringify.Money(1_250_000m, 0, Us), "a shortened amount keeps two places on a C0 screen");
        Assert.AreEqual("-$3.40B", Stringify.Money(-3_400_000_000m, 2, Us));
        Assert.AreEqual("$7.50T", Stringify.Money(7_500_000_000_000m, 2, Us));
        Assert.AreEqual("$2.00Q", Stringify.Money(2e15m, 2, Us));
        Assert.AreEqual("$5,000.00Q", Stringify.Money(5e18m, 2, Us), "beyond quadrillions stays in Q");
        Assert.AreEqual("$1.00B", Stringify.Money(999_999_999m, 2, Us), "rounding up to 1,000M moves to B");
        Assert.AreEqual("$1.25M", Stringify.Money(1_250_000d, 2, Us), "the double overload");
    }

    [Test]
    public void Money_TheCulturePlacesTheSuffixAfterTheNumber()
    {
        Assert.AreEqual("¤1.25M", Stringify.Money(1_250_000m, 2, CultureInfo.InvariantCulture));
        string euro = Stringify.Money(1_250_000m, 2, CultureInfo.GetCultureInfo("fr-FR"));
        Assert.That(euro, Does.StartWith("1,25M").And.EndWith("€"));
    }

    [Test]
    public void MoneyExactTip_IsTheFullAmount_OnlyWhenShortened()
    {
        Assert.AreEqual("", Stringify.MoneyExactTip(12_345m, 2, Us));
        Assert.AreEqual("$1,250,000.00", Stringify.MoneyExactTip(1_250_000m, 2, Us));
        Assert.AreEqual("-$3,400,000,000", Stringify.MoneyExactTip(-3_400_000_000m, 0, Us));
    }

    [Test]
    public void Power_GivesADeficitTheUnitOfItsSize()
    {
        Assert.AreEqual("-151.96 MW", Stringify.Power(-151_960));
        Assert.AreEqual("-2.5 KW", Stringify.Power(-2.5));
        Assert.AreEqual("151.96 MW", Stringify.Power(151_960));
        Assert.AreEqual("0 KW", Stringify.Power(0));
    }
}
