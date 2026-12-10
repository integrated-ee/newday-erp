namespace Spike.Model;

public static class Accounts
{
    public const string Receivables = "1200";
    public const string Inventory = "1400";
    public const string Bank = "1020";
    public const string Payables = "2100";
    public const string GoodsReceivedNotInvoiced = "2150";
    public const string VatPayable = "2410";
    public const string VatReceivable = "1510";
    public const string Revenue = "3000";
    public const string Cogs = "4000";
    public const string Expenses = "5000";
}

/// <summary>One journal line in local currency. Positive = debit, negative = credit.</summary>
public sealed record JournalLine(string Account, decimal Amount, Dimensions Dimensions);

/// <summary>
/// Pure posting rules shared by every posting path, so paths differ only in how they store and
/// coordinate, never in what they post. State in, journal lines out.
/// </summary>
public static class Posting
{
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Converts a document-currency amount to local currency at <paramref name="rate"/> (LCY per unit).</summary>
    public static decimal ToLocal(decimal amount, decimal rate) => Round(amount * rate);

    public static IReadOnlyList<JournalLine> SalesInvoice(PostSalesInvoice cmd, decimal rate)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var lines = new List<JournalLine>();
        decimal vatTotal = 0;
        foreach (var l in cmd.Lines)
        {
            var net = ToLocal(Round(l.Quantity * l.UnitPrice), rate);
            lines.Add(new JournalLine(l.Account, -net, l.Dimensions));
            vatTotal += Round(net * l.VatRate);
        }
        if (vatTotal != 0) lines.Add(new JournalLine(Accounts.VatPayable, -vatTotal, Dimensions.None));
        lines.Add(new JournalLine(Accounts.Receivables, -lines.Sum(x => x.Amount), Dimensions.None));
        return lines;
    }

    public static IReadOnlyList<JournalLine> PurchaseInvoice(PostPurchaseInvoice cmd, decimal rate)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var lines = new List<JournalLine>();
        decimal vatTotal = 0;
        foreach (var l in cmd.Lines)
        {
            var net = ToLocal(Round(l.Quantity * l.UnitPrice), rate);
            lines.Add(new JournalLine(l.Account, net, l.Dimensions));
            vatTotal += Round(net * l.VatRate);
        }
        if (vatTotal != 0) lines.Add(new JournalLine(Accounts.VatReceivable, vatTotal, Dimensions.None));
        lines.Add(new JournalLine(Accounts.Payables, -lines.Sum(x => x.Amount), Dimensions.None));
        return lines;
    }

    public static IReadOnlyList<JournalLine> Payment(PostPayment cmd, decimal rate)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var amount = ToLocal(cmd.Amount, rate);
        return cmd.Incoming
            ? [new(Accounts.Bank, amount, Dimensions.None), new(Accounts.Receivables, -amount, Dimensions.None)]
            : [new(Accounts.Payables, amount, Dimensions.None), new(Accounts.Bank, -amount, Dimensions.None)];
    }

    /// <summary>Shipment at a provisional unit cost: debit COGS, credit inventory.</summary>
    public static IReadOnlyList<JournalLine> Shipment(PostShipment cmd, decimal unitCost)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var value = Round(cmd.Quantity * unitCost);
        return [new(Accounts.Cogs, value, Dimensions.None), new(Accounts.Inventory, -value, Dimensions.None)];
    }

    /// <summary>Receipt at its purchase cost: debit inventory, credit goods received not invoiced.</summary>
    public static IReadOnlyList<JournalLine> Receipt(PostReceipt cmd)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var value = Round(cmd.Quantity * cmd.UnitCost);
        return [new(Accounts.Inventory, value, Dimensions.None), new(Accounts.GoodsReceivedNotInvoiced, -value, Dimensions.None)];
    }

    /// <summary>
    /// A cost correction appended after the fact: <paramref name="change"/> more cost of goods sold
    /// (negative: less) and the same off inventory. No lines when nothing changed.
    /// </summary>
    public static IReadOnlyList<JournalLine> CostCorrection(decimal change) => change == 0
        ? []
        : [new(Accounts.Cogs, change, Dimensions.None), new(Accounts.Inventory, -change, Dimensions.None)];

    /// <summary>
    /// Revalues stock rows at <paramref name="newUnitCost"/>. Returns each row's new value and the
    /// journal lines for the total change (none when nothing changed).
    /// </summary>
    public static (IReadOnlyList<decimal> NewValues, IReadOnlyList<JournalLine> Lines) CostAdjustment(
        IReadOnlyList<(decimal Quantity, decimal Value)> stock, decimal newUnitCost)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var newValues = stock.Select(s => Round(s.Quantity * newUnitCost)).ToList();
        var change = newValues.Sum() - stock.Sum(s => s.Value);
        IReadOnlyList<JournalLine> lines = change == 0
            ? []
            : [new(Accounts.Inventory, change, Dimensions.None), new(Accounts.Cogs, -change, Dimensions.None)];
        return (newValues, lines);
    }
}
