using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// The due-date invariants of docs/specs/reservation-due-date-numbering-rules.md on random worlds (G-DUE with extra
/// customers and vendors of random payment terms, G-TOY-DUE, random bindings to valid and invalid providers, toy-due-day
/// records, sales and purchase invoices with and without an explicit due date, document dates before the posting date):
/// RDN203, RDN204, RDN210, RDN211, RDN212, RDN213 and RDN214, in memory.
/// <para>
/// The oracle is the spec's Model §2, not a copy of the handler: the built-in answer is DocumentDate + PaymentTermsDays,
/// each toy provider's answer is its definition in <see cref="DueDateToys"/>, and the two checks are the spec's.
/// </para>
/// </summary>
public sealed class DueDatePropertyTests
{
    private const int Seeds = 40;

    private static readonly int[] Terms = [1, 7, 14, 30, 45, 90, 365, 999];

    /// <summary>What the world bound, in order of likelihood; null is no binding record at all.</summary>
    private static readonly string?[] Bindable =
    [
        null, null, RuleBindings.BuiltIn, DueDateToys.MonthEnd, DueDateToys.FixedDay, DueDateToys.Pass, DueDateToys.Before,
        DueDateToys.TooFar, DueDateToys.Throws, DueDateToys.Null, DueDateToys.DefaultDate,
    ];

    /// <summary>A party the world created, with its payment terms (the last value set).</summary>
    private sealed record Party(Guid Id, bool Customer, int Terms, PartyRef Ref);

    /// <summary>One invoice a world posted (or tried to) and what the model says about it.</summary>
    private sealed record Posting(
        Command Command, ExecutionResult Result, Party Party, DateOnly DocumentDate, DateOnly? Given, string? Binding, int? DueDay, InMemoryKernel? Before);

    /// <summary>The model of one generated world while it runs.</summary>
    private sealed class Model
    {
        public string? Binding { get; set; }

        public Dictionary<string, int> DueDays { get; } = new(StringComparer.Ordinal);

        public List<Posting> Postings { get; } = [];

        /// <summary>The customers and vendors the seed created.</summary>
        public List<Command> Parties { get; } = [];
    }

    // ---- the generator ----------------------------------------------------------------------------------------------------

    private static CreateCustomer Customer(Guid id, int i, int terms) =>
        new(Id(), id, $"Klient {i}", EstonianPostingGroups.Domestic, terms, VatTreatment: PartyVatTreatment.Domestic);

    private static CreateVendor Vendor(Guid id, int i, int terms) =>
        new(Id(), id, $"Hankija {i}", EstonianPostingGroups.Domestic, terms, VatTreatment: PartyVatTreatment.Domestic);

    private static Command Invoice(Random rng, Party party, DateOnly document, DateOnly posting, DateOnly? due, ref int vendorNo)
    {
        if (party.Customer)
        {
            return new PostSalesInvoice(
                Id(), party.Id, posting,
                [new SalesLine("Consulting", 1m + rng.Next(5), 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)],
                DocumentDate: document == posting && rng.Next(2) == 0 ? null : document,
                DueDate: due);
        }

        vendorNo++;
        return new PostPurchaseInvoice(
            Id(), party.Id, $"R-{vendorNo}", document, posting,
            [new PurchaseLine("Paper", 1m + rng.Next(5), 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)],
            DueDate: due);
    }

    /// <summary>
    /// Plays one seed on <paramref name="w"/> as <paramref name="context"/>: creates parties, then 14 steps of binding,
    /// toy-due-day records and invoices. Each invoice is simulated and executed (<see cref="Both"/>: they must agree, read
    /// set included, and the simulation must write nothing). With <paramref name="bindings"/> off nothing is bound.
    /// With <paramref name="keepBefore"/> each invoice keeps a copy of the kernel just before it.
    /// </summary>
    private static Model Play(DueWorld w, int seed, bool bindings, CommandContext context, bool keepBefore = false)
    {
        var rng = new Random(seed);
        var model = new Model();
        var parties = new List<Party>
        {
            new(CustomerC, true, 14, C),
            new(VendorV, false, 14, V),
        };
        for (var i = 0; i < 2; i++)
        {
            var terms = Terms[rng.Next(Terms.Length)];
            var customer = Guid.NewGuid();
            var createCustomer = Customer(customer, i, terms);
            Run(w.Kernel, createCustomer, context);
            model.Parties.Add(createCustomer);
            parties.Add(new(customer, true, terms, SalesStreams.Party(customer)));
            var vendor = Guid.NewGuid();
            terms = Terms[rng.Next(Terms.Length)];
            var createVendor = Vendor(vendor, i, terms);
            Run(w.Kernel, createVendor, context);
            model.Parties.Add(createVendor);
            parties.Add(new(vendor, false, terms, PurchaseStreams.Party(vendor)));
        }

        var vendorNo = 0;
        for (var step = 0; step < 14; step++)
        {
            var roll = rng.Next(10);
            if (bindings && roll == 0)
            {
                var provider = Bindable[rng.Next(Bindable.Length)] ?? RuleBindings.BuiltIn;
                Bind(w, provider, context);
                model.Binding = provider;
                continue;
            }

            if (bindings && roll == 1)
            {
                var party = parties[rng.Next(parties.Count)];
                var day = 1 + rng.Next(31);
                SetDueDay(w, party.Ref, day, context);
                model.DueDays[party.Ref.ToString()!] = day;
                continue;
            }

            var who = parties[rng.Next(parties.Count)];
            var posting = new DateOnly(2026, 11, 3 + rng.Next(27));
            var document = posting.AddDays(-rng.Next(0, 3));
            DateOnly? given = rng.Next(4) == 0 ? document.AddDays(rng.Next(0, 121)) : null;
            var command = Invoice(rng, who, document, posting, given, ref vendorNo);
            var before = keepBefore ? w.Kernel.Replay() : null;
            var (_, executed) = Both(w, command, context);
            model.DueDays.TryGetValue(who.Ref.ToString()!, out var dueDay);
            model.Postings.Add(new(command, executed, who, document, given, model.Binding, dueDay == 0 ? null : dueDay, before));
        }

        if (bindings && model.Binding is null)
        {
            // Every bound world binds at least once, at the end, so the next invoice runs under it.
            var provider = Bindable[3 + rng.Next(Bindable.Length - 3)]!;
            Bind(w, provider, context);
            model.Binding = provider;
            var who = parties[0];
            var command = Invoice(rng, who, Nov5, Nov5, null, ref vendorNo);
            var before = keepBefore ? w.Kernel.Replay() : null;
            var (_, executed) = Both(w, command, context);
            model.DueDays.TryGetValue(who.Ref.ToString()!, out var dueDay);
            model.Postings.Add(new(command, executed, who, Nov5, null, provider, dueDay == 0 ? null : dueDay, before));
        }

        return model;
    }

    // ---- the oracle -------------------------------------------------------------------------------------------------------

    /// <summary>The answer the chain gives for an invoice that asked, or the check it fails (or provider-failed).</summary>
    private static (DateOnly? Due, string? Code, string? Problem) Expected(Posting p)
    {
        var built = p.DocumentDate.AddDays(p.Party.Terms);
        DateOnly? answer = p.Binding switch
        {
            null or RuleBindings.BuiltIn => built,
            DueDateToys.MonthEnd => DueDateToys.MonthEndOf(built),
            DueDateToys.FixedDay => p.DueDay is { } day ? DueDateToys.FixedDayFrom(built, day) : built,
            DueDateToys.Pass => built,
            DueDateToys.Before => p.DocumentDate.AddDays(-1),
            DueDateToys.TooFar => p.DocumentDate.AddDays(1000),
            DueDateToys.Throws => null,
            DueDateToys.Null => null,
            DueDateToys.DefaultDate => default(DateOnly),
            _ => throw new InvalidOperationException(p.Binding),
        };
        if (p.Binding is DueDateToys.Throws or DueDateToys.Null)
        {
            // A throw, and a null result (RBE16, spec amendment 0b1849a3), are provider-failed.
            return (null, KernelErrorCodes.RuleProviderFailed, null);
        }

        if (answer is not { } due || due < p.DocumentDate)
        {
            return (null, KernelErrorCodes.RuleResultInvalid, CheckText[1]);
        }

        return due > p.DocumentDate.AddDays(999) ? (null, KernelErrorCodes.RuleResultInvalid, CheckText[2]) : (due, null, null);
    }

    private static (DateOnly Due, DateOnly Document, int? Terms, string No) Posted(ExecutionResult result)
    {
        if (Events<SalesInvoicePosted>(result) is [var s])
        {
            return (s.DueDate, s.DocumentDate, s.PaymentTermsDays, s.No);
        }

        var u = Assert.Single(Events<PurchaseInvoicePosted>(result));
        return (u.DueDate, u.DocumentDate, u.PaymentTermsDays, u.No);
    }

    private static string? Marker(ExecutionResult result) =>
        Events<SalesInvoicePosted>(result) is [var s] ? PendingDueDate.DueDateRuleOf(s) : PendingDueDate.DueDateRuleOf(Assert.Single(Events<PurchaseInvoicePosted>(result)));

    private static bool Asked(Posting p) => p.Given is null;

    private static string Where(int seed, Posting p) => $"seed {seed}, {ContractNameAttribute.Of(p.Command.GetType())} {p.Command.CommandId}, binding {p.Binding ?? "(none)"}";

    // ==== RDN203 ==============================================================================================================

    /// <summary>The event of a committed invoice as JSON, with <c>dueDateRule</c> removed when null and the payment terms removed.</summary>
    private static string Comparable(ExecutionResult result)
    {
        var posted = result.Events.Select(e => e.Event).Single(e => e is SalesInvoicePosted or PurchaseInvoicePosted);
        var node = JsonNode.Parse(Json(posted))!.AsObject();
        if (node.TryGetPropertyValue("dueDateRule", out var marker) && marker is null)
        {
            node.Remove("dueDateRule");
        }

        node.Remove("paymentTermsDays");
        return node.ToJsonString();
    }

    [Fact]
    public void RDN203_with_no_binding_every_invoice_without_a_due_date_is_due_document_date_plus_terms_and_posts_todays_event()
    {
        // [INVARIANT] RDN203. "Today's" event is the one the same command gives with the explicit due date
        // DocumentDate + PaymentTermsDays (the explicit path is unchanged, decision 14): a twin world runs each command that
        // way in lockstep, with the same command ids. The events must be equal except paymentTermsDays (set when the due date
        // was not given, as today) and dueDateRule (absent or null here). Every journal line, number and amount is compared.
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var w = World();
            var twin = World();
            var model = Play(w, seed, bindings: false, P);
            foreach (var p in model.Postings)
            {
                Assert.True(p.Result.Committed, $"{Where(seed, p)}: {Json(p.Result.Errors)}");
                var (due, document, terms, _) = Posted(p.Result);
                Assert.Equal(p.DocumentDate, document);
                if (p.Given is { } given)
                {
                    Assert.Equal(given, due);
                    Assert.Null(terms);
                    continue;
                }

                Assert.True(due == p.DocumentDate.AddDays(p.Party.Terms), $"{Where(seed, p)}: due {due}, terms {p.Party.Terms}");
                Assert.Equal(p.Party.Terms, terms);
                Assert.DoesNotContain("\"dueDateRule\":\"", Json(p.Result.Events.Select(e => e.Event)), StringComparison.Ordinal);
            }

            // The twin: the same givens and the same commands, each invoice with its due date given as the built-in's.
            foreach (var party in model.Parties)
            {
                Run(twin.Kernel, party);
            }

            foreach (var p in model.Postings)
            {
                var explicitDue = p.DocumentDate.AddDays(p.Party.Terms);
                var command = p.Command switch
                {
                    PostSalesInvoice s => (Command)(s with { DueDate = s.DueDate ?? explicitDue }),
                    PostPurchaseInvoice u => u with { DueDate = u.DueDate ?? explicitDue },
                    _ => throw new InvalidOperationException(),
                };
                var twinResult = twin.Kernel.Execute(P, CommandPlan.Of(command));
                Assert.True(twinResult.Committed, Json(twinResult.Errors));
                Assert.Equal(Comparable(twinResult), Comparable(p.Result));
            }
        }
    }

    // ==== RDN204, RDN211, RDN214 ==============================================================================================

    [Fact]
    public void RDN204_211_214_every_due_date_is_checked_markers_are_derived_and_every_invoice_commits_or_is_refused_with_a_known_code()
    {
        // [INVARIANT] RDN204 (posted ≥ document date; one the rule gave ≤ document date + 999; an explicit one exactly as
        // given), RDN211 (dueDateRule is R exactly when the rule was asked and the binding named R, not built-in) and RDN214
        // (never an exception; refusals only with the kernel's rule codes, check text included; review m2's toy.null and
        // toy.default-date among them). Gapless numbers follow: refusals draw none.
        var refusedSeen = 0;
        var markedSeen = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var w = World();
            var model = Play(w, seed, bindings: true, P);
            var committedSales = 0;
            var committedPurchases = 0;
            foreach (var p in model.Postings)
            {
                if (Asked(p))
                {
                    var (due, code, problem) = Expected(p);
                    if (code is not null)
                    {
                        refusedSeen++;
                        Assert.False(p.Result.Committed, $"{Where(seed, p)} must be refused");
                        var error = RuleRefusal(p.Result, code, p.Binding!);
                        if (problem is not null)
                        {
                            Assert.Equal(problem, ArgOf(error, "problem"));
                        }

                        Assert.Single(p.Result.Errors);
                        continue;
                    }

                    Assert.True(p.Result.Committed, $"{Where(seed, p)}: {Json(p.Result.Errors)}");
                    var posted = Posted(p.Result);
                    Assert.True(posted.Due == due, $"{Where(seed, p)}: due {posted.Due}, expected {due}");
                    Assert.InRange(posted.Due, p.DocumentDate, p.DocumentDate.AddDays(999));
                    Assert.Equal(p.Party.Terms, posted.Terms);
                    var expectedMarker = p.Binding is null or RuleBindings.BuiltIn ? null : p.Binding;
                    Assert.True(expectedMarker == Marker(p.Result), $"{Where(seed, p)}: marker {Marker(p.Result)}");
                    markedSeen += expectedMarker is null ? 0 : 1;
                }
                else
                {
                    Assert.True(p.Result.Committed, $"{Where(seed, p)}: {Json(p.Result.Errors)}");
                    var posted = Posted(p.Result);
                    Assert.Equal(p.Given, posted.Due);
                    Assert.True(posted.Due >= p.DocumentDate);
                    Assert.Null(posted.Terms);
                    Assert.Null(Marker(p.Result));
                }

                committedSales += p.Result.Committed && p.Command is PostSalesInvoice ? 1 : 0;
                committedPurchases += p.Result.Committed && p.Command is PostPurchaseInvoice ? 1 : 0;
            }

            Assert.Equal(committedSales, w.Kernel.LastSequence(Company, "SI"));
            Assert.Equal(committedPurchases, w.Kernel.LastSequence(Company, "PI"));
        }

        Assert.True(refusedSeen >= 10, $"the generator produced only {refusedSeen} rule refusals");
        Assert.True(markedSeen >= 10, $"the generator produced only {markedSeen} marked invoices");
    }

    // ==== RDN210 ==============================================================================================================

    [Fact]
    public void RDN210_every_invoice_that_asked_has_the_binding_and_its_providers_reads_in_its_read_set_and_one_that_did_not_has_neither()
    {
        // [INVARIANT] RDN210, with decision 14: an explicit due date reads no binding.
        var fixedDayReads = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var w = World();
            var model = Play(w, seed, bindings: true, P);
            foreach (var p in model.Postings.Where(p => p.Result.Committed))
            {
                var reads = Reads(p.Result);
                if (!Asked(p))
                {
                    Assert.False(ReadsBinding(p.Result, Company), $"{Where(seed, p)} gave its due date, so it must not read the binding");
                    Assert.DoesNotContain(reads, r => r.StartsWith(DueDateToys.DueDayCategory + "/", StringComparison.Ordinal));
                    continue;
                }

                Assert.True(ReadsBinding(p.Result, Company), $"{Where(seed, p)} asked the rule, so its read set must hold {BindingOf(Company)}");
                if (p.Binding == DueDateToys.FixedDay)
                {
                    var stream = DueDateToys.DueDayOf(Company, p.Party.Ref).ToString();
                    Assert.Contains(reads, r => r.StartsWith(stream + "@", StringComparison.Ordinal));
                    fixedDayReads++;
                }
            }
        }

        Assert.True(fixedDayReads >= 3, $"the generator produced only {fixedDayReads} invoices under toy.fixed-day");
    }

    // ==== RDN212 ==============================================================================================================

    [Fact]
    public void RDN212_re_simulating_each_committed_invoice_at_its_read_versions_gives_the_same_decision_markers_included()
    {
        // [INVARIANT] RDN212. Simulate equals execute is checked on every invoice by Play (Both). Here: the decided command
        // from the audit, simulated on a copy of the world taken just before it, gives the same events, markers and reads.
        var compared = 0;
        for (var seed = 1; seed <= 15; seed++)
        {
            var w = World();
            var model = Play(w, seed, bindings: true, P, keepBefore: true);
            foreach (var p in model.Postings.Where(p => p.Result.Committed))
            {
                var decided = Assert.Single(w.Kernel.Audit, a => a.CommandId == p.Command.CommandId).Command;
                var again = p.Before!.Simulate(P, CommandPlan.Of(decided));
                Assert.Equal(Json(p.Result.Events.Select(e => e.Event)), Json(again.Events.Select(e => e.Event)));
                Assert.Equal(Marker(p.Result), Marker(again));
                Assert.Equal(Reads(p.Result).Order(StringComparer.Ordinal), Reads(again).Order(StringComparer.Ordinal));
                compared += Asked(p) && Marker(p.Result) is not null ? 1 : 0;
            }
        }

        Assert.True(compared >= 5, $"only {compared} marked invoices were re-simulated");
    }

    // ==== RDN213 ==============================================================================================================

    [Fact]
    public void RDN213_bindings_and_toy_records_in_company_A_never_change_company_Bs_due_dates()
    {
        // [INVARIANT] RDN213: B (no binding) posts the same invoices with the same results whether or not A first ran a
        // bound world; every one of B's invoices is due DocumentDate + terms, unmarked.
        for (var seed = 1; seed <= 10; seed++)
        {
            var quiet = World(withB: true);
            var busy = World(withB: true);
            Play(busy, seed, bindings: true, P);
            Bind(busy, DueDateToys.MonthEnd);
            SetDueDay(busy, C, 25);

            var inQuiet = Play(quiet, 1000 + seed, bindings: false, InB);
            var inBusy = Play(busy, 1000 + seed, bindings: false, InB);

            Assert.Equal(inQuiet.Postings.Count, inBusy.Postings.Count);
            foreach (var (q, b) in inQuiet.Postings.Zip(inBusy.Postings))
            {
                Assert.True(b.Result.Committed, $"seed {seed}: {Json(b.Result.Errors)}");
                var (qDue, _, _, qNo) = Posted(q.Result);
                var (bDue, _, bTerms, bNo) = Posted(b.Result);
                Assert.Equal((qDue, qNo), (bDue, bNo));
                Assert.Null(Marker(b.Result));
                if (Asked(b))
                {
                    Assert.Equal(b.DocumentDate.AddDays(b.Party.Terms), bDue);
                    Assert.Equal(b.Party.Terms, bTerms);
                    Assert.True(ReadsBinding(b.Result, CompanyB));
                    Assert.False(ReadsBinding(b.Result, Company));
                }
            }
        }
    }
}
