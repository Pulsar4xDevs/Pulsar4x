using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests
{
    /// <summary>Finance's money maths: the balance worked back from today, where it heads, and how long it lasts in words.</summary>
    [TestFixture]
    public class FinanceWindowTests
    {
        static readonly DateTime Now = new(2050, 3, 3);

        static FactionSnapshot Faction(decimal funds, decimal perMonth, decimal tax = 0, params LedgerEntrySnapshot[] lines)
            => new("Us", "US", funds, lines)
            {
                RunningCostsPerMonth = perMonth,
                TaxIncomePerMonth = tax,
                NextPayday = new DateTime(2050, 4, 1),
            };

        [Test]
        public void History_WorksBackFromTodaysFunds_AsSteps()
        {
            var lines = new[]
            {
                new LedgerEntrySnapshot(new DateTime(2050, 1, 1), "InitialInvestment", "start", 100m),
                new LedgerEntrySnapshot(new DateTime(2050, 2, 1), "Wages", "jan", -30m),
                new LedgerEntrySnapshot(new DateTime(2050, 3, 1), "Wages", "feb", -20m),
            };
            var points = LedgerWindow.BalanceHistory(lines, 50m, new DateTime(2049, 12, 1), Now);

            Assert.That(points.First().Balance, Is.EqualTo(0m), "before the investment there was nothing");
            Assert.That(points.Last(), Is.EqualTo((Now, 50m)), "it ends on today's funds");
            Assert.That(points.Where(p => p.At == new DateTime(2050, 2, 1)).Select(p => p.Balance), Is.EqualTo(new[] { 100m, 70m }),
                "each line is a step: the balance before it, then after it");
        }

        [Test]
        public void History_FromAfterSomeLines_StartsAtTheBalanceThen()
        {
            var lines = new[]
            {
                new LedgerEntrySnapshot(new DateTime(2050, 1, 1), "InitialInvestment", "start", 100m),
                new LedgerEntrySnapshot(new DateTime(2050, 3, 1), "Wages", "feb", -20m),
            };
            var points = LedgerWindow.BalanceHistory(lines, 80m, new DateTime(2050, 2, 1), Now);
            Assert.That(points.First(), Is.EqualTo((new DateTime(2050, 2, 1), 100m)));
        }

        [Test]
        public void Ahead_TakesAMonthsCostsOnEachPayday_AndAddsTax()
        {
            var f = Faction(100m, 40m, tax: 10m);
            var points = LedgerWindow.BalanceAhead(f, Now, new DateTime(2050, 6, 15));

            var afterPaydays = points.Where((p, i) => i > 0 && i % 2 == 0 && p.At.Day == 1).Select(p => (p.At.Month, p.Balance)).ToList();
            Assert.That(afterPaydays, Is.EqualTo(new[] { (4, 70m), (5, 40m), (6, 10m) }));
            Assert.That(points.Last().At, Is.EqualTo(new DateTime(2050, 6, 15)));
        }

        [Test]
        public void Ahead_WithNothingCosting_IsFlat()
        {
            var points = LedgerWindow.BalanceAhead(Faction(100m, 0m), Now, Now.AddDays(90));
            Assert.That(points.Select(p => p.Balance).Distinct(), Is.EqualTo(new[] { 100m }));
        }

        [TestCase(null, "no end")]
        [TestCase(0.0, "gone now")]
        [TestCase(0.5, "under a day")]
        [TestCase(1.2, "1 day")]
        [TestCase(30.8, "30 days")]
        [TestCase(120.0, "4 months")]
        [TestCase(1200.0, "3.3 years")]
        public void Runway_IsSaidInWords(double? days, string words)
            => Assert.That(LedgerWindow.RunwayText(days), Is.EqualTo(words));

        [Test]
        public void Runway_IsGreyWhenFar_AndColouredWhenNear()
        {
            Assert.That(LedgerWindow.RunwayColour(400), Is.Null);
            Assert.That(LedgerWindow.RunwayColour(null), Is.Null);
            Assert.That(LedgerWindow.RunwayColour(60), Is.Not.Null);
            Assert.That(LedgerWindow.RunwayColour(10), Is.Not.EqualTo(LedgerWindow.RunwayColour(60)));
        }
    }
}
