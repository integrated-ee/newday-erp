using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// The numbering invariants of docs/specs/reservation-due-date-numbering-rules.md on random worlds in memory: G-NUM with
/// G-TOY-NUM; random family definitions (members and bases, valid and colliding); random bindings to every toy provider,
/// valid and invalid; toy-series records; and documents of several kinds (customers, sales and purchase orders at MAIN and
/// SHOP, sales and purchase invoices with document dates in other years, credit memos) with random dates and parties.
/// RDN205, RDN206, RDN207, RDN208, RDN209, and the numbering cases of RDN210, RDN212, RDN213 and RDN214.
/// <para>
/// The oracle is the spec's Model §3, not a copy of the kernel: each toy's answer is its definition in G-TOY-NUM, the check
/// is the family shape, an answer other than the default must be a <c>Member</c> the world defined, and the collision rule
/// decides each definition. Concurrency and retries are in <see cref="NumberingPostgresTests"/> (RDN85, RDN90).
/// </para>
/// </summary>
public sealed partial class NumberingPropertyTests
{
    private const int Seeds = 30;

    private static readonly string?[] Bindable =
    [
        RuleBindings.BuiltIn, NumberingToys.Yearly, NumberingToys.Yearly, NumberingToys.ByLocation, NumberingToys.ByLocation, NumberingToys.Pass,
        NumberingToys.OtherKind, NumberingToys.BadSuffix, NumberingToys.Legacy, NumberingToys.Null, NumberingToys.Empty, NumberingToys.Throws,
    ];

    private static readonly string[] MemberCodes = ["SI.2026", "SO.2026", "SO.SHOP", "PO.2026", "PO.SHOP", "PI.2026", "SC.2026", "C.2026", "SO.MAIN"];

    private static readonly string[] ToySeriesValues = ["SO.SHOP", "SO", "SO.2026", "SI.2026", "PO.SHOP", "SO.NOPE", "SO.MAIN"];

    [GeneratedRegex("^[A-Za-z0-9_-]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex Suffix();

    /// <summary>Model §3 Collision: Person = Q, or one equals the other followed by one or more ASCII digits.</summary>
    public static bool Collide(string p, string q) =>
        p == q || DigitsAfter(p, q) || DigitsAfter(q, p);

    private static bool DigitsAfter(string longer, string shorter) =>
        longer.Length > shorter.Length && longer.StartsWith(shorter, StringComparison.Ordinal) && longer[shorter.Length..].All(char.IsAsciiDigit);

    /// <summary>One numbered command and what the model expects of it.</summary>
    private sealed record Numbered(
        Command Command, ExecutionResult Result, string Kind, string Default, string? Binding, string? Location, string? Expected, string? Code, string? Problem, InMemoryKernel? Before);

    /// <summary>One definition and what the model expected of it.</summary>
    private sealed record Definition(DefineNumberSeries Command, ExecutionResult Result, string? Code);

    /// <summary>The model of a world while it runs.</summary>
    private sealed class Model
    {
        public List<(string Code, string Prefix, NumberSeriesKind Kind)> Series { get; } = [];

        public string? Binding { get; set; }

        public Dictionary<string, string> ToySeries { get; } = new(StringComparer.Ordinal);

        public List<Numbered> Numbered { get; } = [];

        public List<Definition> Definitions { get; } = [];

        public List<string> InvoicesToCredit { get; } = [];
    }

    // ---- the oracle -------------------------------------------------------------------------------------------------------

    private static string? Answer(Model m, NumberSeriesRequest r)
    {
        var previous = r.DefaultSeries;
        return m.Binding switch
        {
            null or RuleBindings.BuiltIn or NumberingToys.Pass => previous,
            NumberingToys.Yearly => NumberingToys.YearlyOf(r, previous),
            NumberingToys.ByLocation => r.LocationCode is { } l && m.ToySeries.TryGetValue(l, out var s) ? s : previous,
            NumberingToys.OtherKind => "PM",
            NumberingToys.BadSuffix => previous + ".a b",
            NumberingToys.Legacy => r.DocumentKind == "sales.invoice" ? "SI.OLD" : previous,
            NumberingToys.Empty => "",
            NumberingToys.Null or NumberingToys.Throws => null,
            _ => throw new InvalidOperationException(m.Binding),
        };
    }

    /// <summary>The series the command must draw from, or the refusal code and problem.</summary>
    private static (string? Series, string? Code, string? Problem) Expect(Model m, NumberSeriesRequest r)
    {
        var answer = Answer(m, r);
        if (answer is null)
        {
            return (null, KernelErrorCodes.RuleProviderFailed, null);
        }

        var d = r.DefaultSeries;
        if (answer != d && !(answer.StartsWith(d + ".", StringComparison.Ordinal) && Suffix().IsMatch(answer[(d.Length + 1)..])))
        {
            return (null, KernelErrorCodes.RuleResultInvalid, PendingNumbering.FamilyCheck);
        }

        if (answer != d && !m.Series.Any(s => s.Code == answer && s.Kind == NumberSeriesKind.Member))
        {
            return (null, KernelErrorCodes.RuleResultInvalid, PendingNumbering.NotCheckedMember);
        }

        return (answer, null, null);
    }

    private static string? ExpectDefine(Model m, string code, string prefix)
    {
        if (m.Series.Any(s => s.Code == code))
        {
            return NumberSeriesErrorCodes.Exists;
        }

        var member = code.Contains('.', StringComparison.Ordinal);
        return m.Series.Any(s => (member || s.Kind == NumberSeriesKind.Member) && Collide(s.Prefix, prefix)) ? PendingNumbering.PrefixCollides : null;
    }

    // ---- the generator ----------------------------------------------------------------------------------------------------

    private static (Command Command, NumberSeriesRequest Request) NextDocument(Random rng, Model m, ref int n)
    {
        n++;
        var posting = Nov(3 + rng.Next(25));
        var location = rng.Next(2) == 0 ? Main : Shop;
        switch (rng.Next(m.InvoicesToCredit.Count > 0 ? 7 : 6))
        {
            case 0:
                return (CreateSo(C1, posting, location, SoLine(W, 1m, 20.00m)),
                    new(Company, "sales.order", "SO", "sales.create-order", posting, null, CustomerParty(C1), location, null));
            case 1:
                return (CreatePo(OrdersTestData.V1, posting, location, PoLine(W, 1m, 10.00m)),
                    new(Company, "purchase.order", "PO", "purchase.create-order", posting, null, Party(OrdersTestData.V1), location, null));
            case 2:
            case 3:
                DateOnly? document = rng.Next(4) switch { 0 => new DateOnly(2025, 12, 30), 1 => posting.AddDays(-1), _ => null };
                return (V1Invoice(posting, documentDate: document),
                    new(Company, "sales.invoice", "SI", "sales.post-invoice", document ?? posting, posting, CustomerParty(C1), null, null));
            case 4:
                var invoiceDate = rng.Next(5) == 0 ? new DateOnly(2025, 12, 29) : posting.AddDays(-rng.Next(3));
                return (new PostPurchaseInvoice(Id(), OrdersTestData.V1, "R-" + n, invoiceDate, posting, [Unmatched("Paper", 1m, 100.00m, OtherExpense)]),
                    new(Company, "purchase.invoice", "PI", "purchase.post-invoice", invoiceDate, posting, Party(OrdersTestData.V1), null, null));
            case 5:
                return (NewCustomer(Guid.NewGuid(), "Klient " + n, "3" + n.ToString("D7", System.Globalization.CultureInfo.InvariantCulture)),
                    new(Company, "customer", "C", "customer.create", null, null, null, null, null));
            default:
                var invoice = m.InvoicesToCredit[rng.Next(m.InvoicesToCredit.Count)];
                var date = Nov(29);
                return (SalesCreditMemo(invoice, date),
                    new(Company, "sales.credit-memo", "SC", "sales.post-credit-memo", date, date, CustomerParty(C1), null, null));
        }
    }

    /// <summary>
    /// Plays one seed: optionally a legacy SI.OLD (seeded before the index, as a company created before this change), then 30
    /// steps of bindings, toy-series records, definitions and documents. Every command is simulated and executed
    /// (<see cref="Both"/>: equal, read sets and numbers included; the simulation writes nothing).
    /// </summary>
    private static (NumWorld World, Model Model) Play(int seed, bool bindings, bool keepBefore = false)
    {
        var rng = new Random(seed);
        var legacy = bindings && seed % 3 == 0;
        var w = World(indexed: !legacy);
        if (legacy)
        {
            w.Kernel.Seed(NumberSeries.Definition(Company, "SI.OLD"), new NumberSeriesDefined("SI.OLD", "OLD-", 0, 0));
            w.Kernel.DefineNumberSeries(new NumberSeriesDefinition("SI.OLD", "OLD-", 0), company: Company);
            Index(w.Kernel, Company);
        }

        var m = new Model();
        foreach (var s in Prefixes(w)!.Series)
        {
            m.Series.Add((s.Code, s.Prefix, s.Kind));
        }

        if (bindings)
        {
            // A bound world starts with about half the family members defined (prefixes no other series has), so documents
            // under toy.yearly and toy.by-location really draw from members; later definitions add more, or collide.
            foreach (var code in MemberCodes.Where(_ => rng.Next(2) == 0))
            {
                var command = Define(code, code.Replace('.', '-') + "-");
                var expected = ExpectDefine(m, code, command.Prefix);
                var (_, result) = Both(w, command);
                m.Definitions.Add(new(command, result, expected));
                if (result.Committed && expected is null)
                {
                    m.Series.Add((code, command.Prefix, NumberSeriesKind.Member));
                }
            }
        }

        var n = 0;
        for (var step = 0; step < 30; step++)
        {
            // A bound world binds first, so its documents run under a provider from the start.
            var roll = bindings && step == 0 ? 0 : rng.Next(12);
            if (bindings && roll == 0)
            {
                var provider = Bindable[rng.Next(Bindable.Length)]!;
                Bind(w, provider);
                m.Binding = provider;
            }
            else if (bindings && roll == 1)
            {
                var location = rng.Next(2) == 0 ? Main : Shop;
                var series = ToySeriesValues[rng.Next(ToySeriesValues.Length)];
                SetSeries(w, location, series);
                m.ToySeries[location] = series;
            }
            else if (roll is 2 or 3)
            {
                var member = roll == 2 || rng.Next(3) > 0;
                var code = member ? MemberCodes[rng.Next(MemberCodes.Length)] : "B" + rng.Next(4);
                string[] prefixes = [code.Replace('.', '-') + "-", "SI-", "PO-7", "SO-SHOP-", "Q" + rng.Next(3), "Q", "OLD-1"];
                // Half the time the prefix no other series has, so members get defined and drawn from (RDN206, RDN209).
                var prefix = rng.Next(2) == 0 ? prefixes[0] : prefixes[rng.Next(prefixes.Length)];
                var command = Define(code, prefix);
                var expected = ExpectDefine(m, code, prefix);
                var (_, result) = Both(w, command);
                m.Definitions.Add(new(command, result, expected));
                if (result.Committed && expected is null)
                {
                    m.Series.Add((code, prefix, member ? NumberSeriesKind.Member : NumberSeriesKind.Base));
                }
            }
            else
            {
                var (command, request) = NextDocument(rng, m, ref n);
                var (series, code, problem) = Expect(m, request);
                var before = keepBefore ? w.Kernel.Replay() : null;
                var (_, result) = Both(w, command);
                m.Numbered.Add(new(command, result, request.DocumentKind, request.DefaultSeries, m.Binding, request.LocationCode, series, code, problem, before));
                if (result.Committed && command is PostSalesInvoice)
                {
                    m.InvoicesToCredit.Add(Drawn(result).Value);
                }
                else if (result.Committed && command is PostSalesCreditMemo credit)
                {
                    m.InvoicesToCredit.Remove(credit.InvoiceNo);
                }
            }
        }

        return (w, m);
    }

    private static string Where(int seed, Numbered d) => $"seed {seed}, {d.Kind} under {d.Binding ?? "(none)"}";

    // ==== RDN205 ==============================================================================================================

    [Fact]
    public void RDN205_unbound_every_document_draws_its_sites_default_series_in_sequence()
    {
        // [INVARIANT] RDN205. Members are defined in these worlds too: an unbound company never draws from them.
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var (w, m) = Play(seed, bindings: false);
            foreach (var d in m.Numbered)
            {
                Assert.True(d.Result.Committed, $"{Where(seed, d)}: {Json(d.Result.Errors)}");
                Assert.Equal(d.Default, Drawn(d.Result).Series);
                Assert.Contains(BindingOf(Company) + "@0", Reads(d.Result));
                Assert.False(ReadsPrefixes(d.Result, Company), $"{Where(seed, d)}: an unbound draw reads no prefixes record");
            }

            AssertGapless(w, m, seed);
        }
    }

    // ==== RDN206, RDN207, RDN209, RDN210, RDN214 ==============================================================================

    [Fact]
    public void RDN206_207_209_210_214_under_every_binding_draws_follow_the_model_and_are_gapless_unique_and_in_the_family()
    {
        // [INVARIANT] RDN206 (gapless and unique per series), RDN207 (unique in the company), RDN209 (the series is the default
        // or a listed Member, never Legacy), RDN210 (binding, toy-series and prefixes reads), RDN214 (committed or refused with
        // the expected code; never an exception; toy.null and toy.empty included).
        var members = 0;
        var refusals = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var (w, m) = Play(seed, bindings: true);
            var record = Prefixes(w)!;
            foreach (var d in m.Numbered)
            {
                if (d.Code is not null)
                {
                    refusals++;
                    Assert.False(d.Result.Committed, $"{Where(seed, d)} must be refused {d.Code}");
                    var error = RuleRefusal(d.Result, d.Code, d.Binding!);
                    Assert.Single(d.Result.Errors);
                    if (d.Problem is not null)
                    {
                        Assert.StartsWith(d.Problem, ArgOf(error, "problem"), StringComparison.Ordinal);
                    }

                    continue;
                }

                Assert.True(d.Result.Committed, $"{Where(seed, d)}: {Json(d.Result.Errors)}");
                var drawn = Drawn(d.Result);
                Assert.True(d.Expected == drawn.Series, $"{Where(seed, d)}: drew {drawn.Series}, expected {d.Expected}");
                var entry = record.Series.Single(s => s.Code == drawn.Series);
                Assert.NotEqual(NumberSeriesKind.Legacy, entry.Kind);
                Assert.True(drawn.Series == d.Default || entry.Kind == NumberSeriesKind.Member, $"{Where(seed, d)}: {drawn.Series} is not a member");
                Assert.Equal(NumberSeries.Format(entry.Prefix, w.Kernel.Find(drawn.Series)!.Width, drawn.Sequence), drawn.Value);
                Assert.Contains(BindingOf(Company) + "@", string.Join(" ", Reads(d.Result)), StringComparison.Ordinal);
                Assert.Equal(drawn.Series != d.Default, ReadsPrefixes(d.Result, Company));
                if (d.Binding == NumberingToys.ByLocation && d.Location is { } location)
                {
                    Assert.Contains(Reads(d.Result), r => r.StartsWith(NumberingToys.SeriesOf(Company, location) + "@", StringComparison.Ordinal));
                }

                members += drawn.Series != d.Default ? 1 : 0;
            }

            AssertGapless(w, m, seed);
            var values = m.Numbered.Where(d => d.Result.Committed).Select(d => Drawn(d.Result).Value).ToArray();
            Assert.Equal(values.Length, values.Distinct(StringComparer.Ordinal).Count());
        }

        Assert.True(members >= 15, $"the generator drew only {members} numbers from members");
        Assert.True(refusals >= 15, $"the generator produced only {refusals} rule refusals");
    }

    /// <summary>RDN206: per series, the committed sequences are first…n with no gap and no duplicate, and the counter is n.</summary>
    private static void AssertGapless(NumWorld w, Model m, int seed)
    {
        foreach (var group in m.Numbered.Where(d => d.Result.Committed).Select(d => Drawn(d.Result)).GroupBy(d => d.Series, StringComparer.Ordinal))
        {
            var sequences = group.Select(d => d.Sequence).ToArray();
            var first = sequences[0];
            Assert.True(
                sequences.SequenceEqual(Enumerable.Range(0, sequences.Length).Select(i => first + i)),
                $"seed {seed}: series {group.Key} drew [{string.Join(", ", sequences)}]");
            Assert.Equal(first + sequences.Length - 1, w.Kernel.LastSequence(Company, group.Key));
        }
    }

    // ==== RDN208 ==============================================================================================================

    [Fact]
    public void RDN208_no_member_prefix_collides_with_any_other_and_the_record_lists_every_defined_series_once()
    {
        // [INVARIANT] RDN208, and each random definition's outcome is the collision rule's (Model §3).
        var collisions = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var (w, m) = Play(seed, bindings: seed % 2 == 0);
            foreach (var d in m.Definitions)
            {
                if (d.Code is null)
                {
                    Assert.True(d.Result.Committed, $"seed {seed}: {d.Command.Code} {d.Command.Prefix}: {Json(d.Result.Errors)}");
                }
                else
                {
                    Assert.False(d.Result.Committed, $"seed {seed}: {d.Command.Code} {d.Command.Prefix} must be refused {d.Code}");
                    Assert.Equal(d.Code, Assert.Single(d.Result.Errors).Code);
                    collisions += d.Code == PendingNumbering.PrefixCollides ? 1 : 0;
                }
            }

            var record = Prefixes(w)!;
            Assert.True(record.Indexed);
            var codes = record.Series.Select(s => s.Code).ToArray();
            Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(DefinitionCodes(w.Kernel, Company), codes.Order(StringComparer.Ordinal));
            foreach (var member in record.Series.Where(s => s.Kind == NumberSeriesKind.Member))
            {
                var other = record.Series.FirstOrDefault(s => s.Code != member.Code && Collide(s.Prefix, member.Prefix));
                Assert.True(other is null, $"seed {seed}: member {member.Code} ({member.Prefix}) collides with {other?.Code} ({other?.Prefix})");
            }

            Assert.Equal(m.Series.Select(s => s.Code + "|" + s.Prefix + "|" + s.Kind), Entries(record));
        }

        Assert.True(collisions >= 15, $"the generator produced only {collisions} colliding definitions");
    }

    // ==== RDN212 ==============================================================================================================

    [Fact]
    public void RDN212_re_simulating_each_committed_document_at_its_read_versions_gives_the_same_number()
    {
        // [INVARIANT] RDN212, second half (the first half, simulate equals execute, is checked on every command by Play).
        var compared = 0;
        for (var seed = 1; seed <= 8; seed++)
        {
            var (w, m) = Play(seed, bindings: true, keepBefore: true);
            foreach (var d in m.Numbered.Where(d => d.Result.Committed))
            {
                var decided = Assert.Single(w.Kernel.Audit, a => a.CommandId == d.Command.CommandId).Command;
                var again = d.Before!.Simulate(Person, CommandPlan.Of(decided));
                Assert.Equal(Outcome(d.Result), Outcome(again));
                compared++;
            }
        }

        Assert.True(compared >= 40, $"only {compared} documents were re-simulated");
    }

    // ==== RDN213 ==============================================================================================================

    [Fact]
    public void RDN213_bindings_members_and_toy_records_in_company_A_never_change_company_Bs_numbers()
    {
        // [INVARIANT] RDN213: B, unbound, numbers the same documents the same way whether or not A is busy.
        for (var seed = 1; seed <= 6; seed++)
        {
            var quiet = World(withB: true);
            var busy = World(withB: true, more: [Define("SI.2026", "SI-2026-"), Define("SO.SHOP", "SO-SHOP-")]);
            Bind(busy, NumberingToys.Yearly);
            SetSeries(busy, Shop, "SO.SHOP");
            var rng = new Random(seed);
            for (var i = 0; i < 8; i++)
            {
                var posting = Nov(3 + rng.Next(25));
                Command command = rng.Next(3) switch
                {
                    0 => V1Invoice(posting),
                    1 => OrderAt(rng.Next(2) == 0 ? Main : Shop, posting),
                    _ => NewCustomer(Guid.NewGuid(), "Klient " + i, "4" + i.ToString("D7", System.Globalization.CultureInfo.InvariantCulture)),
                };
                busy.Kernel.Execute(Person, CommandPlan.Of(command));
                var q = Commit(quiet, command with { CommandId = Id() }, InB);
                var b = Commit(busy, command with { CommandId = Id() }, InB);
                Assert.Equal((Drawn(q).Series, Drawn(q).Value), (Drawn(b).Series, Drawn(b).Value));
                Assert.DoesNotContain(Reads(b), r => r.StartsWith(BindingOf(Company), StringComparison.Ordinal));
            }

            Assert.Equal(0, quiet.Spy.AllCalls);
        }
    }
}
