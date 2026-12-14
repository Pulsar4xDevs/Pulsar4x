using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// The game log and the ship's Log tab fold a run of shoot-downs or new contacts into one row. Only neighbours fold:
/// the order is never changed, and any other entry between two of a group starts a new run.
/// </summary>
[TestFixture]
public class LogRunsTests
{
    [Test]
    public void OnlyNeighboursOfOneGroupFold_InOrder_AndOtherEntriesBreakTheRun()
    {
        // Entries in time order; null is an entry that never folds.
        string?[] groups = { "pd", "pd", "pd", null, "pd", "contact", "contact", "pd", "pd", "contact" };
        var runs = LogRuns.Split(groups, g => g);

        Assert.That(runs.Select(r => (r.Start, r.Count, r.Group)), Is.EqualTo(new (int, int, string?)[]
        {
            (0, 3, "pd"),
            (3, 1, null),
            (4, 1, null),       // a single shoot-down is shown as itself
            (5, 2, "contact"),
            (7, 2, "pd"),
            (9, 1, null),
        }));
        Assert.That(runs.Sum(r => r.Count), Is.EqualTo(groups.Length), "every entry is shown once");
        for (int i = 1; i < runs.Count; i++)
            Assert.That(runs[i].Start, Is.EqualTo(runs[i - 1].Start + runs[i - 1].Count), "runs follow one another: nothing is reordered");
    }

    [Test]
    public void AnEmptyLog_HasNoRuns()
    {
        Assert.That(LogRuns.Split(new string?[0], g => g), Is.Empty);
    }
}
