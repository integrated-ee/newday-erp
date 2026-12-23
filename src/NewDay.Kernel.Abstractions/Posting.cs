using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// A currency and its precision: the number of decimals amounts in it carry (ISO 4217 minor units).
/// The kernel holds no currency list; currencies come from master data.
/// </summary>
public readonly partial record struct Currency
{
    /// <summary>Creates a currency.</summary>
    /// <param name="code">Three uppercase letters (ISO 4217), e.g. <c>EUR</c>.</param>
    /// <param name="decimals">Decimals of an amount in this currency, 0 to 4.</param>
    /// <exception cref="ArgumentException">The code or precision is invalid.</exception>
    public Currency(string code, int decimals)
    {
        if (code is null || !CodePattern().IsMatch(code))
        {
            throw new ArgumentException($"Currency code '{code}' must be three uppercase letters.", nameof(code));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 4);
        Code = code;
        Decimals = decimals;
    }

    /// <summary>ISO 4217 code.</summary>
    public string Code { get; }

    /// <summary>Decimals an amount in this currency carries.</summary>
    public int Decimals { get; }

    /// <inheritdoc />
    public override string ToString() => Code;

    [GeneratedRegex("^[A-Z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}

/// <summary>
/// An amount in a currency, at exactly the currency's precision. Money is <see cref="decimal"/>, never
/// <see cref="double"/>. Construction refuses an amount with more decimals than the currency allows,
/// so rounding is always an explicit decision of the posting rule, never an accident.
/// </summary>
public readonly record struct Money
{
    /// <summary>Creates an amount.</summary>
    /// <param name="amount">The amount; must already be rounded to the currency's precision.</param>
    /// <param name="currency">The currency.</param>
    /// <exception cref="ArgumentException">The amount has more decimals than the currency allows, or the currency is default.</exception>
    public Money(decimal amount, Currency currency)
    {
        if (currency.Code is null)
        {
            throw new ArgumentException("Currency is required.", nameof(currency));
        }

        if (decimal.Round(amount, currency.Decimals) != amount)
        {
            throw new ArgumentException($"{amount} has more than {currency.Decimals} decimals for {currency.Code}; round it in the posting rule first.", nameof(amount));
        }

        Amount = amount;
        Currency = currency;
    }

    /// <summary>The amount.</summary>
    public decimal Amount { get; }

    /// <summary>The currency.</summary>
    public Currency Currency { get; }

    /// <summary>Rounds <paramref name="amount"/> to the currency's precision (midpoint away from zero) and wraps it.</summary>
    /// <param name="amount">Any amount.</param>
    /// <param name="currency">The currency.</param>
    public static Money Round(decimal amount, Currency currency) =>
        new(decimal.Round(amount, currency.Decimals, MidpointRounding.AwayFromZero), currency);

    /// <inheritdoc />
    public override string ToString() => FormattableString.Invariant($"{Amount} {Currency.Code}");
}

/// <summary>
/// The dimensions of a journal line: four global dimension slots (fast to filter and total, fixed
/// per company) plus a dimension set id that references any further dimension values.
/// </summary>
/// <param name="Global1">Value of global dimension 1, or null.</param>
/// <param name="Global2">Value of global dimension 2, or null.</param>
/// <param name="Global3">Value of global dimension 3, or null.</param>
/// <param name="Global4">Value of global dimension 4, or null.</param>
/// <param name="DimensionSetId">Id of the full dimension set; 0 means no further dimensions.</param>
public sealed record Dimensions(
    [Label("en", "Global dimension 1"), Label("et", "Globaalne dimensioon 1")] string? Global1 = null,
    [Label("en", "Global dimension 2"), Label("et", "Globaalne dimensioon 2")] string? Global2 = null,
    [Label("en", "Global dimension 3"), Label("et", "Globaalne dimensioon 3")] string? Global3 = null,
    [Label("en", "Global dimension 4"), Label("et", "Globaalne dimensioon 4")] string? Global4 = null,
    [Label("en", "Dimension set"), Label("et", "Dimensioonide kombinatsioon")] long DimensionSetId = 0)
{
    /// <summary>No dimensions.</summary>
    public static readonly Dimensions None = new();
}

/// <summary>
/// One line of a journal entry. <see cref="Amount"/> is in the company's accounting currency;
/// positive is debit, negative is credit.
/// </summary>
/// <param name="Account">The G/L account number.</param>
/// <param name="Amount">Amount in the accounting currency; debit positive, credit negative.</param>
/// <param name="Dimensions">Global dimensions and dimension set; use <see cref="Dimensions.None"/> for none.</param>
/// <param name="TaxDate">The VAT/tax date when it differs from the posting date; null means the posting date.</param>
/// <param name="SourceAmount">The amount in the transaction currency when it differs from the accounting currency; null otherwise.</param>
/// <param name="Ledger">
/// Reserved for parallel ledgers (e.g. a second accounting standard). Null is the primary ledger,
/// the only one supported for now. An entry balances per ledger.
/// </param>
/// <param name="Description">Optional line text.</param>
/// <param name="Party">
/// The business partner the line is about (e.g. the customer on a receivables line), so a party's
/// balance on an account can be totalled and explained from the ledger; null when none.
/// </param>
/// <param name="Stock">
/// The item and location the line's value belongs to (an inventory account's line, docs/specs/inventory.md, ADR 0032
/// item 3), so an inventory account's balance can be totalled per item and location; null when none.
/// </param>
/// <param name="CostObject">
/// The generic cost object the line belongs to (docs/specs/manufacturing.md decision 15), e.g. a production order on a
/// WIP line, so WIP can be totalled per order; null when none.
/// </param>
/// <param name="EarlierSale">
/// True on a cost adjustment line on a cost of goods sold account that adjusts a sale of an earlier period
/// (docs/specs/manufacturing.md MF185); false otherwise.
/// </param>
public sealed record JournalLine(
    string Account,
    Money Amount,
    Dimensions Dimensions,
    DateOnly? TaxDate = null,
    Money? SourceAmount = null,
    string? Ledger = null,
    [AgentVisible(TrustReasons.CompanyText)] string? Description = null,
    PartyRef? Party = null,
    StockRef? Stock = null,
    CostObjectRef? CostObject = null,
    bool EarlierSale = false);

/// <summary>A journal line's generic cost object (docs/specs/manufacturing.md decision 15): a kind and an id.</summary>
/// <param name="Kind">The kind, e.g. <see cref="CostObjectKinds.ProductionOrder"/>.</param>
/// <param name="Id">The id within the kind, e.g. the production order number.</param>
public sealed record CostObjectRef(
    [Label("en", "Kind"), Label("et", "Liik")] string Kind,
    [Label("en", "Id"), Label("et", "Tunnus")] string Id)
{
    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Id}";
}

/// <summary>The cost object kinds the core knows.</summary>
public static class CostObjectKinds
{
    /// <summary>A production order; the id is the order number.</summary>
    public const string ProductionOrder = "production-order";
}

/// <summary>
/// Names the stock an inventory line's value belongs to: an item and a location (docs/specs/inventory.md, "Stock reference
/// on journal lines"). Explain totals an account's balance by it.
/// </summary>
/// <param name="Item">The item number.</param>
/// <param name="Location">The location code.</param>
public sealed record StockRef(string Item, string Location)
{
    /// <inheritdoc />
    public override string ToString() => $"{Item}/{Location}";
}

/// <summary>
/// Names a business partner on a journal line: its kind (the owning module's term, e.g.
/// <c>customer</c> or <c>vendor</c>) and its id. Explain totals a party's balance by it.
/// </summary>
public sealed partial record PartyRef
{
    private readonly string _kind = null!;
    private readonly string _id = null!;

    /// <summary>Names a party.</summary>
    /// <param name="Kind">Lowercase letters, digits and hyphens, starting with a letter, e.g. <c>customer</c>.</param>
    /// <param name="Id">The partner's id or number; non-empty.</param>
    /// <exception cref="ArgumentException">The kind or id is malformed.</exception>
    public PartyRef(string Kind, string Id)
    {
        this.Kind = Kind;
        this.Id = Id;
    }

    /// <summary>The kind, e.g. <c>customer</c>.</summary>
    [Label("en", "Kind"), Label("et", "Liik")]
    public string Kind
    {
        get => _kind;
        init => _kind = value is not null && KindPattern().IsMatch(value)
            ? value
            : throw new ArgumentException($"Party kind '{value}' must be lowercase letters, digits and hyphens, e.g. 'customer'.", nameof(Kind));
    }

    /// <summary>The partner's id or number.</summary>
    [Label("en", "Id"), Label("et", "Tunnus")]
    public string Id
    {
        get => _id;
        init => _id = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("A party needs an id.", nameof(Id));
    }

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Id}";

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();
}

/// <summary>A committed journal entry, as the kernel stores it.</summary>
/// <param name="Sequence">The entry's stable reference: unique in the tenant and increasing with commit order (not necessarily gapless).</param>
/// <param name="CommandId">The command that posted it.</param>
/// <param name="Entry">The entry.</param>
public sealed record PostedEntry(long Sequence, Guid CommandId, JournalEntry Entry);

/// <summary>
/// A balanced journal entry a handler asks the kernel to post. Construction checks the invariants,
/// so an unbalanced entry cannot exist: it has lines, all lines share one accounting currency, and
/// the amounts sum to zero per ledger. Posted entries are immutable; corrections are new, reversing
/// entries (design rule 4). Use <see cref="JournalEntryBuilder"/> to build one.
/// </summary>
public sealed partial class JournalEntry
{
    /// <summary>The longest kind (<see cref="Kind"/>) an entry may have, in characters.</summary>
    private const int MaxKindLength = 64;

    /// <summary>Creates an entry.</summary>
    /// <param name="postingDate">The date the entry posts on; decides the period.</param>
    /// <param name="lines">The lines.</param>
    /// <param name="documentNo">The document number, e.g. the invoice number; optional.</param>
    /// <param name="description">Optional entry text.</param>
    /// <param name="closing">
    /// True for a closing entry (docs/specs/year-end-close.md decision 5): only a command registered with
    /// <see cref="IModuleBuilder.ClosingEntries{TCommand}"/> may post one, and only on the primary ledger.
    /// </param>
    /// <param name="kind">
    /// What kind of entry this is, as the posting module names it (docs/specs/slice-2/payments.md §6, ADR 0044), e.g.
    /// <c>payments.payment</c>; null for none. Lowercase dotted segments, at most 64 characters.
    /// </param>
    /// <exception cref="UnbalancedEntryException">The lines break an invariant.</exception>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not null and not a well-formed kind.</exception>
    public JournalEntry(DateOnly postingDate, IEnumerable<JournalLine> lines, string? documentNo = null, string? description = null, bool closing = false, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = lines.ToArray();
        if (Check(list) is { } problem)
        {
            throw new UnbalancedEntryException(problem);
        }

        if (kind is not null && !IsWellFormedKind(kind))
        {
            throw new ArgumentException(
                $"Journal entry kind '{kind}' must be lowercase dotted segments (each starting with a letter, then letters, digits or hyphens) of at most {MaxKindLength} characters.",
                nameof(kind));
        }

        PostingDate = postingDate;
        Lines = list;
        DocumentNo = documentNo;
        Description = description;
        Closing = closing;
        Kind = kind;
    }

    /// <summary>
    /// True when <paramref name="kind"/> is a well-formed entry kind (docs/specs/slice-2/payments.md §6 decision 2, ADR 0044):
    /// two or more dot-separated segments, each a lowercase ASCII letter then lowercase letters, digits or hyphens, at most
    /// <see cref="MaxKindLength"/> characters. The database's <c>CHECK</c> on <c>journal_entry.kind</c> is the same rule.
    /// </summary>
    /// <param name="kind">A candidate kind.</param>
    private static bool IsWellFormedKind(string? kind) =>
        kind is not null && kind.Length <= MaxKindLength && KindPattern().IsMatch(kind);

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();

    /// <summary>True for a closing entry (docs/specs/year-end-close.md decision 5); <see cref="Reverse"/> keeps it.</summary>
    public bool Closing { get; }

    /// <summary>
    /// What kind of entry this is, as the posting module names it (ADR 0044), or null; <see cref="Reverse"/> keeps it.
    /// The kernel stores it and gives it no meaning.
    /// </summary>
    public string? Kind { get; }

    /// <summary>The posting date.</summary>
    public DateOnly PostingDate { get; }

    /// <summary>The lines, in the order given.</summary>
    public IReadOnlyList<JournalLine> Lines { get; }

    /// <summary>The document number, or null.</summary>
    public string? DocumentNo { get; }

    /// <summary>The entry text, or null.</summary>
    [AgentVisible(TrustReasons.CompanyText)]
    public string? Description { get; }

    /// <summary>The accounting currency of every line.</summary>
    public Currency Currency => Lines[0].Amount.Currency;

    /// <summary>
    /// The entry that reverses this one (design rule 4: corrections by reversal): the same lines in
    /// the same order with amounts and source amounts negated, the same accounts, dimensions, ledgers
    /// and line texts, posting on <paramref name="postingDate"/>. Each line keeps its original tax
    /// date: its own <see cref="JournalLine.TaxDate"/>, or this entry's posting date when it had none.
    /// Date the reversal with <see cref="PeriodCalendar.FirstOpenOnOrAfter"/> when the original
    /// period may be closed.
    /// </summary>
    /// <param name="postingDate">The reversal's posting date.</param>
    /// <param name="documentNo">The reversal's document number; null keeps this entry's.</param>
    /// <param name="description">The reversal's text; null keeps this entry's.</param>
    public JournalEntry Reverse(DateOnly postingDate, string? documentNo = null, string? description = null) =>
        new(
            postingDate,
            Lines.Select(l => l with
            {
                Amount = new Money(-l.Amount.Amount, l.Amount.Currency),
                SourceAmount = l.SourceAmount is { } source ? new Money(-source.Amount, source.Currency) : null,
                TaxDate = l.TaxDate ?? PostingDate,
            }),
            documentNo ?? DocumentNo,
            description ?? Description,
            Closing,
            Kind);

    /// <summary>Returns why <paramref name="lines"/> cannot form an entry, or null when they can.</summary>
    /// <param name="lines">Candidate lines.</param>
    public static string? Check(IReadOnlyList<JournalLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return "A journal entry needs at least one line.";
        }

        if (lines.Any(l => l is null || string.IsNullOrWhiteSpace(l.Account) || l.Dimensions is null))
        {
            return "Every line needs an account and dimensions.";
        }

        var currency = lines[0].Amount.Currency;
        if (currency.Code is null)
        {
            return "Every line needs an amount with a currency.";
        }

        if (lines.Any(l => l.Amount.Currency != currency))
        {
            return "All lines of an entry must be in one accounting currency.";
        }

        foreach (var ledger in lines.GroupBy(l => l.Ledger, StringComparer.Ordinal))
        {
            var sum = ledger.Sum(l => l.Amount.Amount);
            if (sum != 0)
            {
                return FormattableString.Invariant($"Lines of ledger '{ledger.Key ?? "primary"}' sum to {sum} {currency.Code}, not zero.");
            }
        }

        return null;
    }
}

/// <summary>Thrown when journal lines that do not balance are made into a <see cref="JournalEntry"/>. It is a bug in a posting rule.</summary>
public sealed class UnbalancedEntryException : Exception
{
    /// <summary>Creates the exception.</summary>
    public UnbalancedEntryException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong.</param>
    public UnbalancedEntryException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="innerException">The cause.</param>
    public UnbalancedEntryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Builds a <see cref="JournalEntry"/> from debits and credits given as positive amounts, and can
/// close it with a balancing line, so posting rules are balanced by construction:
/// <code>
/// var entry = new JournalEntryBuilder(date, eur)
///     .Credit("3000", net)
///     .Credit("2400", vat)
///     .BalanceTo("1200")      // debit receivables with the total
///     .Build();
/// </code>
/// </summary>
public sealed class JournalEntryBuilder
{
    private readonly List<JournalLine> _lines = [];
    private readonly DateOnly _postingDate;
    private readonly Currency _currency;
    private string? _documentNo;
    private string? _description;
    private string? _kind;

    /// <summary>Starts an entry.</summary>
    /// <param name="postingDate">The posting date.</param>
    /// <param name="currency">The company's accounting currency.</param>
    public JournalEntryBuilder(DateOnly postingDate, Currency currency)
    {
        _postingDate = postingDate;
        _currency = currency;
    }

    /// <summary>Sets the document number.</summary>
    /// <param name="documentNo">The document number.</param>
    public JournalEntryBuilder DocumentNo(string documentNo)
    {
        _documentNo = documentNo;
        return this;
    }

    /// <summary>Sets the entry text.</summary>
    /// <param name="description">The text.</param>
    public JournalEntryBuilder Description(string description)
    {
        _description = description;
        return this;
    }

    /// <summary>Sets the entry's kind (<see cref="JournalEntry.Kind"/>, ADR 0044).</summary>
    /// <param name="code">The kind, e.g. <c>payments.payment</c>.</param>
    /// <remarks>The form is checked by <see cref="Build"/>, which throws <see cref="ArgumentException"/> for a malformed kind.</remarks>
    public JournalEntryBuilder Kind(string code)
    {
        _kind = code;
        return this;
    }

    /// <summary>Adds a debit line.</summary>
    /// <param name="account">The account.</param>
    /// <param name="amount">A positive amount at currency precision.</param>
    /// <param name="dimensions">Dimensions; null for none.</param>
    /// <param name="taxDate">The tax date when it differs from the posting date.</param>
    /// <param name="sourceAmount">The transaction-currency amount, when different from the accounting currency.</param>
    /// <param name="party">The business partner the line is about; null for none.</param>
    /// <param name="stock">The item and location the line's value belongs to; null for none.</param>
    public JournalEntryBuilder Debit(string account, decimal amount, Dimensions? dimensions = null, DateOnly? taxDate = null, Money? sourceAmount = null, PartyRef? party = null, StockRef? stock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        return Line(new JournalLine(account, new Money(amount, _currency), dimensions ?? Dimensions.None, taxDate, sourceAmount, Party: party, Stock: stock));
    }

    /// <summary>Adds a credit line.</summary>
    /// <param name="account">The account.</param>
    /// <param name="amount">A positive amount at currency precision; it is stored negated.</param>
    /// <param name="dimensions">Dimensions; null for none.</param>
    /// <param name="taxDate">The tax date when it differs from the posting date.</param>
    /// <param name="sourceAmount">The transaction-currency amount (credit sign is the caller's choice), when different from the accounting currency.</param>
    /// <param name="party">The business partner the line is about; null for none.</param>
    /// <param name="stock">The item and location the line's value belongs to; null for none.</param>
    public JournalEntryBuilder Credit(string account, decimal amount, Dimensions? dimensions = null, DateOnly? taxDate = null, Money? sourceAmount = null, PartyRef? party = null, StockRef? stock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        return Line(new JournalLine(account, new Money(-amount, _currency), dimensions ?? Dimensions.None, taxDate, sourceAmount, Party: party, Stock: stock));
    }

    /// <summary>Adds a fully specified line.</summary>
    /// <param name="line">The line.</param>
    public JournalEntryBuilder Line(JournalLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _lines.Add(line);
        return this;
    }

    /// <summary>
    /// Adds one line to <paramref name="account"/> that brings the primary ledger to zero, if it is
    /// not zero already.
    /// </summary>
    /// <param name="account">The balancing account.</param>
    /// <param name="dimensions">Dimensions of the balancing line; null for none.</param>
    /// <param name="party">The business partner of the balancing line, e.g. the customer on receivables; null for none.</param>
    public JournalEntryBuilder BalanceTo(string account, Dimensions? dimensions = null, PartyRef? party = null)
    {
        var sum = _lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount);
        return sum == 0 ? this : Line(new JournalLine(account, new Money(-sum, _currency), dimensions ?? Dimensions.None, Party: party));
    }

    /// <summary>Creates the entry.</summary>
    /// <exception cref="UnbalancedEntryException">The lines do not balance.</exception>
    /// <exception cref="ArgumentException">The kind is malformed.</exception>
    public JournalEntry Build() => new(_postingDate, _lines, _documentNo, _description, kind: _kind);
}
