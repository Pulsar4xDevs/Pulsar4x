using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The colony mining table's column sort (<see cref="ColonyMiningDisplay.SortRows"/>).</summary>
[TestFixture]
public class ColonyMiningSortTests
{
    static MineralMiningRow Row(string name, long? stock, long? available, double access, long annual, bool canMine, double? years)
        => new(0, name, "", stock, available, access, annual, canMine) { BodyAnnualProduction = annual, YearsToDepletion = years };

    static readonly MineralMiningRow[] Rows =
    {
        Row("Iron", 500, 10_000, 0.5, 200, true, 50),
        Row("boronide", null, null, 0.9, 0, false, null),
        Row("Corundium", 20, 1_000, 0.1, 100, true, 10),
        Row("Duranium", 900, 50_000, 0.7, 0, false, null),
    };

    static string[] Names(int column, bool descending)
        => ColonyMiningDisplay.SortRows(Rows, column, descending).Select(r => r.Name).ToArray();

    [Test]
    public void Name_SortsCaseInsensitive_BothWays()
    {
        Assert.That(Names(0, false), Is.EqualTo(new[] { "boronide", "Corundium", "Duranium", "Iron" }));
        Assert.That(Names(0, true), Is.EqualTo(new[] { "Iron", "Duranium", "Corundium", "boronide" }));
    }

    [Test]
    public void Numbers_Sort_WithUnknownsLastEitherWay()
    {
        Assert.That(Names(1, false), Is.EqualTo(new[] { "Corundium", "Iron", "Duranium", "boronide" }));
        Assert.That(Names(1, true), Is.EqualTo(new[] { "Duranium", "Iron", "Corundium", "boronide" }));
        Assert.That(Names(2, true), Is.EqualTo(new[] { "Duranium", "Iron", "Corundium", "boronide" }));
        Assert.That(Names(3, true), Is.EqualTo(new[] { "boronide", "Duranium", "Iron", "Corundium" }));
        Assert.That(Names(4, true), Is.EqualTo(new[] { "Iron", "Corundium", "boronide", "Duranium" }));
        Assert.That(Names(5, false), Is.EqualTo(new[] { "Corundium", "Iron", "boronide", "Duranium" }));
    }
}
