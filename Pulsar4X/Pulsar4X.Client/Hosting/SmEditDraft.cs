using System;
using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// The Edit panel's fields as typed, and the check that turns them into an <see cref="AdminSmEdit"/>. The server checks again
/// (and gives the final Reason), so this only catches what is plainly wrong before a round trip. Pure.
/// </summary>
public sealed class SmEditDraft
{
    public SmEditKind Kind { get; set; } = SmEditKind.AdjustFunds;
    /// <summary>AdjustFunds: the faction's id.</summary>
    public string FactionText { get; set; } = "";
    /// <summary>AddColonyCargo: the colony's entity id.</summary>
    public string ColonyText { get; set; } = "";
    /// <summary>AddColonyCargo: the item's cargo id (the snapshot's cargo view lists it).</summary>
    public string CargoId { get; set; } = "";
    /// <summary>Credits (AdjustFunds, may be negative) or whole units (AddColonyCargo, may be negative).</summary>
    public string AmountText { get; set; } = "";

    public static readonly SmEditKind[] Kinds = { SmEditKind.AdjustFunds, SmEditKind.AddColonyCargo };

    public static string Label(SmEditKind kind) => kind switch
    {
        SmEditKind.AdjustFunds => "Adjust funds",
        SmEditKind.AddColonyCargo => "Add or remove colony cargo",
        _ => kind.ToString(),
    };

    /// <summary>Credits are held as a decimal with room for whatever the ledger takes; this keeps the typed value sane.</summary>
    public const decimal MaxAbsAmount = 1_000_000_000_000m;

    /// <summary>The edit to send, or null with every problem in <paramref name="errors"/>.</summary>
    public AdminSmEdit? TryBuild(out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        errors = list;
        if (!Enum.IsDefined(Kind)) { list.Add("Pick an edit kind."); return null; }

        decimal amount = 0;
        string amountText = (AmountText ?? "").Trim();
        if (amountText.Length == 0) list.Add("Enter an amount.");
        else if (!decimal.TryParse(amountText, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                     CultureInfo.InvariantCulture, out amount))
            list.Add("The amount is not a number.");
        else if (amount == 0) list.Add("The amount must not be zero.");
        else if (Math.Abs(amount) > MaxAbsAmount) list.Add("The amount is too large.");

        int? factionId = null, colonyId = null;
        string? cargoId = null;
        switch (Kind)
        {
            case SmEditKind.AdjustFunds:
                if (!TryId(FactionText, out int f)) list.Add("Enter the faction's id (a whole number above 0).");
                else factionId = f;
                break;
            case SmEditKind.AddColonyCargo:
                if (!TryId(ColonyText, out int c)) list.Add("Enter the colony's entity id (a whole number above 0).");
                else colonyId = c;
                cargoId = (CargoId ?? "").Trim();
                if (cargoId.Length == 0) list.Add("Enter the cargo id of the item.");
                if (amount != 0 && amount != decimal.Truncate(amount)) list.Add("Cargo is moved in whole units.");
                break;
        }
        if (list.Count > 0) return null;
        return new AdminSmEdit(Kind, factionId, colonyId, cargoId, amount);
    }

    private static bool TryId(string? text, out int id)
        => int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    /// <summary>What an edit result says: Applied on success (credits or units), the server's Reason on failure.</summary>
    public static string Describe(SmEditKind kind, HostSmEditResult result)
    {
        if (!result.Success) return result.Reason ?? "The edit was not applied.";
        return kind == SmEditKind.AdjustFunds
            ? $"Applied: {result.Applied.ToString("N0", CultureInfo.InvariantCulture)} credits."
            : $"Applied: {result.Applied.ToString("N0", CultureInfo.InvariantCulture)} unit(s) moved.";
    }
}
