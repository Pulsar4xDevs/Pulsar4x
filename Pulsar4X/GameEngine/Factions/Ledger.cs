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
    /// <summary>Multi-faction phase 6: a bloc's tax income, booked on the 1st for the month before.</summary>
    Tax,
    /// <summary>Multi-faction phase 8: the transfer fee for trained crew bought on (or sold on) a crew market.</summary>
    CrewTransfer,
    /// <summary>Multi-faction phase 9: seed funds paid by a sponsor to charter a runtime NPC company, or returned on fold.</summary>
    Charter,
    /// <summary>Geo survey phase 6: credits an NPC spends to put a survey station or mantle/seabed mine on its colony.</summary>
    Construction,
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

    // Systems that run in parallel can pay into the same faction. Without the lock two payments raced on
    // _currentFunds (one was lost) and on the list. Additions are exact decimals, so the total no longer depends on
    // which thread paid first; the order of rows in the list still can.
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
        return _transactions.OrderByDescending(t => t.Date).ToList();
    }

    public List<Transaction> GetTransactionsByCategory(TransactionCategory category)
    {
        return _transactions
            .Where(t => t.Category == category)
            .OrderByDescending(t => t.Date)
            .ToList();
    }

    public List<Transaction> GetTransactionsByMonth(int year, int month)
    {
        return _transactions
            .Where(t => t.Date.Year == year && t.Date.Month == month)
            .OrderByDescending(t => t.Date)
            .ToList();
    }

    public List<Transaction> GetTransactionsByYear(int year)
    {
        return _transactions
            .Where(t => t.Date.Year == year)
            .OrderByDescending(t => t.Date)
            .ToList();
    }

    public decimal GetTotalIncome()
    {
        return _transactions.Where(t => t.IsIncome).Sum(t => t.Amount);
    }

    public decimal GetTotalExpenses()
    {
        return _transactions.Where(t => t.IsExpense).Sum(t => t.Amount);
    }

    public decimal GetNetTotal()
    {
        return _transactions.Sum(t => t.Amount);
    }

    public decimal GetCurrentFunds() => _currentFunds;

    public Dictionary<TransactionCategory, decimal> GetTotalsByCategory()
    {
        return _transactions
            .GroupBy(t => t.Category)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(t => t.Amount)
            );
    }

    public Dictionary<string, decimal> GetMonthlyTotals()
    {
        return _transactions
            .GroupBy(t => t.Month)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(t => t.Amount)
            );
    }

    public Dictionary<string, decimal> GetMonthlyTotalsByCategory(TransactionCategory category)
    {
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
        return _transactions
            .GroupBy(t => t.Year)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(t => t.Amount)
            );
    }

    public Dictionary<int, decimal> GetYearlyTotalsByCategory(TransactionCategory category)
    {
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