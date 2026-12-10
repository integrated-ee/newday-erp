using CsCheck;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Random commands over small key spaces, so they often touch the same streams and sometimes fail.</summary>
public static class Generators
{
    /// <summary>The toy accounts commands pick from.</summary>
    public static IReadOnlyList<string> ToyAccounts { get; } = ["A", "B", "C"];

    /// <summary>The documents ledger commands pick from.</summary>
    public static IReadOnlyList<string> Documents { get; } = ["D1", "D2", "D3", "D4", "D5", "D6"];

    /// <summary>The first days of the months periods are opened for: September to December 2026.</summary>
    public static IReadOnlyList<DateOnly> Months { get; } =
        [new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1), new(2026, 12, 1)];

    /// <summary>
    /// Toy commands, as in the in-memory kernel's property tests, plus deposits large enough for the
    /// policy contributor and occasional series definitions (the toy series is a given, so redefining
    /// it is refused).
    /// </summary>
    public static Gen<Command> Toy { get; } = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(ToyAccounts.ToArray()), (id, a) => (Command)new OpenAccount(id, a, "Name " + a)),
        Gen.Select(Gen.Guid, Gen.OneOf(ToyAccounts.ToArray()), Gen.Int[1, 1_500_000], (id, a, cents) => (Command)new Deposit(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(ToyAccounts.ToArray()), Gen.OneOf(ToyAccounts.ToArray()), Gen.Int[1, 50_000], (id, f, t, cents) => (Command)new Transfer(id, f, t, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(ToyAccounts.ToArray()), Gen.Int[1, 50_000], (id, a, cents) => (Command)new IssueInvoice(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(ToyAccounts.ToArray()), Gen.Int[1, 50_000], (id, a, cents) => (Command)new IssueInvoice(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.Int[0, 300], (id, cents) => (Command)new SetFee(id, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(ToyModule.InvoiceSeries, "other"), (id, code) => (Command)new DefineNumberSeries(id, code, "X-", 2)));

    /// <summary>
    /// Period commands (open, soft-close, close, reopen; sometimes an invalid range or a date no period
    /// starts on), document postings on dates from August 2026 to January 2027, and reversals.
    /// </summary>
    public static Gen<Command> Ledger { get; } = CreateLedger();

    /// <summary>Toy and ledger commands mixed, for the parity property.</summary>
    public static Gen<Command> Mixed { get; } = Gen.OneOf<Command>(Toy, Ledger);

    private static Gen<Command> CreateLedger()
    {
        var month = Gen.OneOf(Months.ToArray());
        var periodStart = Gen.Select(month, Gen.Int[0, 9], (m, k) => k == 0 ? m.AddDays(3) : m);
        var day = Gen.Select(Gen.Int[0, 183], d => new DateOnly(2026, 8, 1).AddDays(d));
        var document = Gen.OneOf(Documents.ToArray());

        var open = Gen.Select(Gen.Guid, month, Gen.Int[0, 9], (id, m, k) =>
            (Command)(k == 0 ? new OpenPeriod(id, m, m.AddDays(-1)) : new OpenPeriod(id, m, m.AddMonths(1).AddDays(-1))));
        var softClose = Gen.Select(Gen.Guid, periodStart, Gen.Int[0, 3], (id, s, mask) => (Command)new SoftClosePeriod(id, s, Allowed(mask)));
        var close = Gen.Select(Gen.Guid, periodStart, (id, s) => (Command)new ClosePeriod(id, s));
        var reopen = Gen.Select(Gen.Guid, periodStart, (id, s) => (Command)new ReopenPeriod(id, s));
        var post = Gen.Select(Gen.Guid, document, day, Gen.Int[1, 100_000], Gen.Int[0, 3], (id, doc, date, cents, t) =>
            (Command)new PostDocument(id, doc, date, cents / 100m, t == 0 ? date.AddDays(-3) : null));
        var reverse = Gen.Select(Gen.Guid, document, (id, doc) => (Command)new ReverseDocument(id, doc));

        return Gen.OneOf<Command>(open, open, softClose, close, close, reopen, post, post, post, reverse, reverse);
    }

    private static string[] Allowed(int mask)
    {
        var allowed = new List<string>();
        if ((mask & 1) != 0)
        {
            allowed.Add(LedgerModule.PostDocumentName);
        }

        if ((mask & 2) != 0)
        {
            allowed.Add(LedgerModule.ReverseDocumentName);
        }

        return [.. allowed];
    }
}
