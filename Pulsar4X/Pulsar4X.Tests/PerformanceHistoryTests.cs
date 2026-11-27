using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

[TestFixture]
public class PerformanceHistoryTests
{
    [Test]
    public void TheHistory_KeepsOnlyTheNewestIntervals()
    {
        var watch = new PerformanceStopwatch();
        for (int i = 0; i < PerformanceStopwatch.MaxHistory + 250; i++)
        {
            watch.BeginInterval();
            watch.Start("p");
            watch.Stop("p" + i);
            watch.EndInterval();
        }
        var history = watch.GetHistory().Cast<PerformanceStopwatch.PerformanceData>().ToList();
        Assert.That(history, Has.Count.EqualTo(PerformanceStopwatch.MaxHistory));
        Assert.That(history.First().TimesById.ContainsKey("p250"), "the oldest 250 were dropped");
        Assert.That(watch.GetLatestEntry().TimesById.ContainsKey("p" + (PerformanceStopwatch.MaxHistory + 249)), "the latest is the last one");
    }
}
