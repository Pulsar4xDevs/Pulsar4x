using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace Pulsar4X.Factions;

public enum TransactionCategory
{
    InitialInvestment,
    /// <summary>Research lab running costs: accrued daily, billed as one line per faction on the 1st of each game month.</summary>
    Research,
    Trade,
    /// <summary>Crew pay: accrued daily, billed as one line per faction on the 1st of each game month.</summary>
    Wages,
    /// <summary>Multi-faction phase 6: staff pay (own staff and contract staff), billed with crew wages on the 1st;
    /// a bloc's share of contract staff wages is booked to it as income under this category.</summary>
    StaffWages,
    /// <summary>Standing army pay: accrued daily per active soldier (+25% billeting surcharge over base housing capacity), billed on the 1st.</summary>
    ArmyWages,
    /// <summary>Multi-faction phase 6: a bloc's tax income, booked on the 1st for the month before.</summary>
    Tax,
    /// <summary>Multi-faction phase 8: the transfer fee for trained crew bought on (or sold on) a crew market.</summary>
    CrewTransfer,
    /// <summary>Multi-faction phase 9: seed funds paid by a sponsor to charter a runtime NPC company, or returned on fold.</summary>
    Charter,
    /// <summary>Geo survey phase 6: credits an NPC spends to put a survey station or mantle/seabed mine on its colony.</summary>
    Construction,
    /// <summary>Recruitment phase 2: the one-off fee for hiring another faction's candidate, paid to the candidate's home faction.</summary>
    Recruitment,
    /// <summary>A Space Master adjustment made from the host console (admin.smEdit AdjustFunds).</summary>
    SpaceMaster,
}

public class Transaction
{
    public DateTime Date { get; set; }
    public TransactionCategory Category { get; set; }
    public string Description { get; set; }
    public decimal Amount { get; set; }

    /// <summary>
    /// How many trades this row sums: <see cref="TransactionCategory.Trade"/> rows with the same day, description (item
    /// and counterparty) and direction are combined into one. 1 for every other row, and for rows from older saves.
    /// </summary>
    public int Count { get; set; } = 1;

    public bool IsExpense => Amount < 0;
    public bool IsIncome => Amount > 0;
    public string Month => Date.ToString("yyyy-MM");
    public int Year => Date.Year;

    public Transaction(DateTime date, TransactionCategory category, string description, decimal amount)
    {
        Date = date;
        Category = category;
        Description = description;
        Amount = amount;
    }

    /// <summary>A snapshot, so a reader can hold the row after the lock is released while a later trade may merge into the live row.</summary>
    public Transaction Snapshot() => new(Date, Category, Description, Amount) { Count = Count };

    public override string ToString()
    {
        return $"{Date:yyyy-MM-dd} | {Category,-15} | {Description,-30} | {Amount,10:C2}";
    }
}

public class Ledger
{
    [JsonProperty]
    private List<Transaction> _transactions;
    [JsonProperty]
    private decimal _currentFunds;

    // Systems that run in parallel can pay into the same faction, and the API thread reads the ledger while they do.
    // Writers and readers all take this lock. Additions are exact decimals, so the total no longer depends on which
    // thread paid first; the order of rows in the list still can. List methods return snapshots, so a later merge
    // that mutates Amount on the live row cannot change what a reader already received.
    [JsonIgnore]
    private readonly object _lock = new();

    public Ledger()
    {
        _transactions = new List<Transaction>();
        _currentFunds = 0;
    }

    public void AddTransaction(DateTime date, TransactionCategory category, string description, decimal amount)
    {
        lock (_lock)
            AddTransactionLocked(date, category, description, amount);
    }

    void AddTransactionLocked(DateTime date, TransactionCategory category, string description, decimal amount)
    {
        // Trade rows are combined per day, description (item and counterparty) and direction, so routine market fills
        // add one row a day each instead of one per fill. The row keeps the first fill's time and counts the fills.
        if (category == TransactionCategory.Trade && amount != 0 && SameDayTrade(date, description, amount > 0) is { } same)
        {
            same.Amount += amount;
            same.Count = Math.Max(1, same.Count) + 1;
            _currentFunds += amount;
            return;
        }
        var transaction = new Transaction(date, category, description, amount);
        _transactions.Add(transaction);
        _currentFunds += transaction.Amount;
    }

    /// <summary>The newest Trade row of <paramref name="date"/>'s day with this description and direction, or null.
    /// Rows are appended in time order, so the scan stops at the first row of an earlier day.</summary>
    Transaction? SameDayTrade(DateTime date, string description, bool income)
    {
        var day = date.Date;
        for (int i = _transactions.Count - 1; i >= 0; i--)
        {
            var t = _transactions[i];
            if (t.Date.Date < day)
                return null;
            if (t.Date.Date == day && t.Category == TransactionCategory.Trade && t.Amount != 0 && (t.Amount > 0) == income
                && string.Equals(t.Description, description, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    public void AddExpense(DateTime date, TransactionCategory category, string description, decimal amount)
    {
        // Ensure expense amount is negative
        if (amount > 0)
            amount = -amount;

        AddTransaction(date, category, description, amount);
    }

    public void AddIncome(DateTime date, TransactionCategory category, string description, decimal amount)
    {
        // Ensure income amount is positive
        if (amount < 0)
            amount = -amount;

        AddTransaction(date, category, description, amount);
    }

    public void RemoveTransaction(int index)
    {
        lock (_lock)
            RemoveTransactionLocked(index);
    }

    void RemoveTransactionLocked(int index)
    {
        if (index >= 0 && index < _transactions.Count)
        {
            _transactions.RemoveAt(index);
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Transaction index is out of range.");
        }
    }

    public List<Transaction> GetAllTransactions()
    {
        lock (_lock)
            return _transactions.OrderByDescending(t => t.Date).Select(t => t.Snapshot()).ToList();
    }

    public List<Transaction> GetTransactionsByCategory(TransactionCategory category)
    {
        lock (_lock)
            return _transactions
                .Where(t => t.Category == category)
                .OrderByDescending(t => t.Date)
                .Select(t => t.Snapshot())
                .ToList();
    }

    public List<Transaction> GetTransactionsByMonth(int year, int month)
    {
        lock (_lock)
            return _transactions
                .Where(t => t.Date.Year == year && t.Date.Month == month)
                .OrderByDescending(t => t.Date)
                .Select(t => t.Snapshot())
                .ToList();
    }

    public List<Transaction> GetTransactionsByYear(int year)
    {
        lock (_lock)
            return _transactions
                .Where(t => t.Date.Year == year)
                .OrderByDescending(t => t.Date)
                .Select(t => t.Snapshot())
                .ToList();
    }

    public decimal GetTotalIncome()
    {
        lock (_lock)
            return _transactions.Where(t => t.IsIncome).Sum(t => t.Amount);
    }

    public decimal GetTotalExpenses()
    {
        lock (_lock)
            return _transactions.Where(t => t.IsExpense).Sum(t => t.Amount);
    }

    public decimal GetNetTotal()
    {
        lock (_lock)
            return _transactions.Sum(t => t.Amount);
    }

    public decimal GetCurrentFunds()
    {
        lock (_lock)
            return _currentFunds;
    }

    public Dictionary<TransactionCategory, decimal> GetTotalsByCategory()
    {
        lock (_lock)
            return _transactions
                .GroupBy(t => t.Category)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(t => t.Amount)
                );
    }

    public Dictionary<string, decimal> GetMonthlyTotals()
    {
        lock (_lock)
            return _transactions
                .GroupBy(t => t.Month)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(t => t.Amount)
                );
    }

    public Dictionary<string, decimal> GetMonthlyTotalsByCategory(TransactionCategory category)
    {
        lock (_lock)
            return _transactions
                .Where(t => t.Category == category)
                .GroupBy(t => t.Month)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(t => t.Amount)
                );
    }

    public Dictionary<int, decimal> GetYearlyTotals()
    {
        lock (_lock)
            return _transactions
                .GroupBy(t => t.Year)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(t => t.Amount)
                );
    }

    public Dictionary<int, decimal> GetYearlyTotalsByCategory(TransactionCategory category)
    {
        lock (_lock)
            return _transactions
                .Where(t => t.Category == category)
                .GroupBy(t => t.Year)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(t => t.Amount)
                );
    }

    public Dictionary<string, Dictionary<TransactionCategory, decimal>> GetMonthlyCategoryBreakdown()
    {
        lock (_lock)
            return _transactions
                .GroupBy(t => t.Month)
                .ToDictionary(
                    g => g.Key,
                    g => g.GroupBy(t => t.Category)
                        .ToDictionary(
                            cg => cg.Key,
                            cg => cg.Sum(t => t.Amount)
                        )
                );
    }

    public Dictionary<int, Dictionary<TransactionCategory, decimal>> GetYearlyCategoryBreakdown()
    {
        lock (_lock)
            return _transactions
                .GroupBy(t => t.Year)
                .ToDictionary(
                    g => g.Key,
                    g => g.GroupBy(t => t.Category)
                        .ToDictionary(
                            cg => cg.Key,
                            cg => cg.Sum(t => t.Amount)
                        )
                );
    }
}
