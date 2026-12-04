using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

[TestFixture]
public class LedgerTests
{
    [Test]
    public void VerifyLedgerStartingValues()
    {
        Ledger ledger = new Ledger();

        Assert.AreEqual(0, ledger.GetCurrentFunds(), "Ledger current funds must start at 0");
    }


    [Test]
    public void VerifyIncome()
    {
        decimal total = 0;
        decimal amount = 1000;
        Ledger ledger = new Ledger();
        ledger.AddIncome(DateTime.Now, TransactionCategory.InitialInvestment, "Test", amount);
        total += amount;

        Assert.AreEqual(total, ledger.GetCurrentFunds(), "Ledger funds should be equal to the deposited amount");
        Assert.AreEqual(1, ledger.GetAllTransactions().Count);

        Random random = new Random();
        amount = random.Next();
        ledger.AddIncome(DateTime.Now, TransactionCategory.Research, "Test", amount);
        total += amount;
        Assert.AreEqual(total, ledger.GetCurrentFunds(), "Ledger funds should be equal to the subtracted amount");
        Assert.AreEqual(2, ledger.GetAllTransactions().Count);
    }

    [Test]
    public void VerifyExpenses()
    {
        decimal total = 0;
        decimal amount = 1000;
        Ledger ledger = new Ledger();
        ledger.AddExpense(DateTime.Now, TransactionCategory.InitialInvestment, "Test", amount);
        total += amount;

        Assert.AreEqual(-total, ledger.GetCurrentFunds(), "Ledger funds should be equal to the subtracted amount");
        Assert.AreEqual(1, ledger.GetAllTransactions().Count);

        Random random = new Random();
        amount = random.Next();
        ledger.AddExpense(DateTime.Now, TransactionCategory.Research, "Test", amount);
        total += amount;
        Assert.AreEqual(-total, ledger.GetCurrentFunds(), "Ledger funds should be equal to the subtracted amount");
        Assert.AreEqual(2, ledger.GetAllTransactions().Count);
    }

    [Test]
    public void ConcurrentReaders_DoNotThrow_WhileWritersAdd()
    {
        var ledger = new Ledger();
        const int writers = 4;
        const int perWriter = 20000;
        int readerExceptions = 0;
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var all = ledger.GetAllTransactions();
                    foreach (var row in all)
                        _ = row.Amount + row.Count;
                    _ = ledger.GetCurrentFunds();
                    _ = ledger.GetTotalIncome();
                    _ = ledger.GetTotalExpenses();
                    _ = ledger.GetNetTotal();
                    _ = ledger.GetTotalsByCategory();
                    _ = ledger.GetMonthlyTotals();
                    _ = ledger.GetYearlyTotals();
                    _ = ledger.GetTransactionsByCategory(TransactionCategory.Trade);
                    _ = ledger.GetTransactionsByYear(DateTime.UtcNow.Year);
                    _ = ledger.GetMonthlyCategoryBreakdown();
                    _ = ledger.GetYearlyCategoryBreakdown();
                }
                catch
                {
                    Interlocked.Increment(ref readerExceptions);
                }
            }
        });

        Parallel.For(0, writers, i =>
        {
            for (int n = 0; n < perWriter; n++)
                ledger.AddTransaction(DateTime.UtcNow.Date, TransactionCategory.Trade, "item-counterparty-" + i, 1m);
        });
        stop.Cancel();
        reader.Wait();

        Assert.That(readerExceptions, Is.EqualTo(0), "readers raced with writers");
        Assert.That(ledger.GetCurrentFunds(), Is.EqualTo(writers * perWriter));
        Assert.That(ledger.GetNetTotal(), Is.EqualTo(writers * perWriter));
        Assert.That(ledger.GetAllTransactions().Sum(t => t.Amount), Is.EqualTo(writers * perWriter));
    }
}
