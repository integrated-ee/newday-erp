using System.Globalization;
using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md, Invariants BER101–BER110 (BER100 is <see cref="Ber100GoldenTests"/>). BER101 and the
/// request half of BER109 run over BER100's generated worlds; the others over seeded random sequences of bindings to the
/// toy providers, hints, imports, <c>bank-entry.propose</c>, rejections, accepts, unmatches, posts and reversals in company
/// A, with company B alongside. Every command is simulated before it is executed and both must agree (BER106).
/// </summary>
public sealed class BankRulePropertyTests
{
    // ==== reads tracking =======================================================================================================

    /// <summary>Records the streams a pure function reads through <see cref="IReadContext"/>.</summary>
    private sealed class TrackingReads(IReadContext inner) : IReadContext
    {
        public HashSet<StreamId> Streams { get; } = [];

        public CommandContext Context => inner.Context;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            Streams.Add(stream);
            return inner.Get<TState>(stream);
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class
        {
            Streams.Add(record);
            return inner.GetVersion<TState>(record, version);
        }

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class
        {
            Streams.Add(stream);
            return inner.Use(stream, select);
        }

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => inner.Provide(slot, request);

        public SlotDescription? DescribeSlot(string name) => inner.DescribeSlot(name);
    }

    // ==== BER101 and BER109 (requests) over BER100's worlds ==================================================================

    [Fact]
    public async Task BER101_for_every_gathered_request_the_built_in_answer_passes_both_checks_and_reads_nothing_new()
    {
        // [INVARIANT] BER101, on BER100's worlds 1–60, at the state after their imports, for every open non-duplicate entry.
        var checkedRequests = 0;
        var checkedMatches = 0;
        for (var seed = 1; seed <= 60; seed++)
        {
            var world = BankWorld.Run(seed);
            var kernel = world.Kernel;
            var account = kernel.State<BankAccountState>(BankStreams.Account(Company, Lhv))!;
            var entries = world.Imports.Where(i => i.Result.Committed).SelectMany(i => All<BankEntryImported>(i.Result))
                .Where(e => e.DuplicateOf is null && Entry(kernel, e.EntryId).Status == BankEntryStatus.Open).ToArray();
            foreach (var entry in entries)
            {
                var failure = await kernel.ReadCommittedAsync(P, reads =>
                {
                    var gathered = new TrackingReads(reads);
                    var request = BankProposalFacts.Gather(entry, account, gathered);
                    var result = PendingBank.BuiltIn(request);
                    if (PendingBank.Check(request, result) is { } problem)
                    {
                        return $"the built-in answer fails the slot check: {problem}";
                    }

                    checkedRequests++;
                    if (result.Match is not { } match)
                    {
                        return null;
                    }

                    var validated = new TrackingReads(reads);
                    var errors = BankProposalValidator.Check(entry, account, match, validated);
                    if (errors.Count > 0)
                    {
                        return $"the built-in answer fails the state check: {Json(errors)}";
                    }

                    checkedMatches++;
                    var extra = validated.Streams.Except(gathered.Streams).Select(s => s.ToString()).ToArray();
                    return extra.Length == 0 ? null : $"the state check read what the gatherer did not: {string.Join(", ", extra)}";
                }, Ct);
                Assert.True(failure is null, $"Seed {seed}, entry {entry.StatementId}/{entry.Line}: {failure}");
            }
        }

        Assert.True(checkedRequests >= 300, $"Only {checkedRequests} requests checked.");
        Assert.True(checkedMatches >= 50, $"Only {checkedMatches} built-in matches checked.");
    }

    [Fact]
    public async Task BER109_no_gathered_request_holds_the_counterparty_name_or_the_remittance_text()
    {
        // [INVARIANT] BER109 (requests): on BER100's worlds 1–40 every entry's request, as JSON, contains neither its
        // counterparty name nor its remittance text; tokens appear only as references. A remittance text that is itself
        // one valid token (e.g. "RF17SI7") is put into References by the spec, so for it the request without its
        // References must not hold it (unless it is also the entry's structured reference, a typed field).
        var freeTexts = 0;
        var tokenTexts = 0;
        for (var seed = 1; seed <= 40; seed++)
        {
            var world = BankWorld.Run(seed);
            var account = world.Kernel.State<BankAccountState>(BankStreams.Account(Company, Lhv))!;
            foreach (var entry in world.Imports.Where(i => i.Result.Committed).SelectMany(i => All<BankEntryImported>(i.Result)).Where(e => e.DuplicateOf is null))
            {
                var request = await world.Kernel.ReadCommittedAsync(P, reads => BankProposalFacts.Gather(entry, account, reads), Ct);
                var json = Json(request);
                if (entry.CounterpartyName is { } name)
                {
                    Assert.DoesNotContain(name, json, StringComparison.OrdinalIgnoreCase);
                }

                if (entry.RemittanceText is not { Length: > 3 } text)
                {
                    continue;
                }

                var compact = Compact(text);
                if (request.References.Any(r => Compact(r.Reference) == compact))
                {
                    tokenTexts++;
                    if (request.Reference is null || Compact(request.Reference) != compact)
                    {
                        Assert.DoesNotContain(text, Json(request with { References = [] }), StringComparison.OrdinalIgnoreCase);
                    }
                }
                else
                {
                    freeTexts++;
                    Assert.DoesNotContain(text, json, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        Assert.True(freeTexts >= 200, $"The worlds must give many free remittance texts to check; got {freeTexts}.");
        _ = tokenTexts;
    }

    /// <summary>A text without spaces, upper case: how a reference token compares however the bank spaced it.</summary>
    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    [Fact]
    public void BER109_no_type_reachable_from_the_request_has_a_counterparty_name_or_remittance_text_member()
    {
        // [INVARIANT] BER109 / decision 3, on the types: nothing in the request can carry the text.
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>([typeof(BankEntryProposalRequest)]);
        while (queue.TryDequeue(out var type))
        {
            if (!seen.Add(type) || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
            {
                continue;
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.DoesNotContain(property.Name, new[] { "CounterpartyName", "RemittanceText", "PartyName", "Name" });
                var t = property.PropertyType;
                foreach (var inner in t.IsGenericType ? t.GetGenericArguments() : [t])
                {
                    queue.Enqueue(Nullable.GetUnderlyingType(inner) ?? inner);
                }
            }
        }

        Assert.Contains(typeof(BankOpenItemCandidate), seen);
        Assert.Contains(typeof(BankVendorCandidate), seen);
    }

    // ==== the random sequences ===============================================================================================

    private static readonly string[] Providers =
        [RuleBindings.BuiltIn, BankRuleToys.Pass, BankRuleToys.None, BankRuleToys.Hint, BankRuleToys.OverApply, BankRuleToys.WriteOff, BankRuleToys.Throws, BankRuleToys.ClosedDoc];

    private static readonly string[] ProposeCodes =
    [
        "bank-entry.proposal-invalid", "bank-entry.proposal-document-not-open", "bank-entry.proposal-document-mismatch", "bank-entry.proposal-amount-exceeds-open",
        "bank-entry.proposal-party-not-found", "bank-entry.source-invalid", "bank-entry.external-ref-invalid", BankErrors.EntryNotFound, BankErrors.EntryNotOpen,
        PaymentErrors.PaymentNotFound, BankErrors.EntryPaymentReversed, BankErrors.EntryPaymentAlreadyMatched, BankErrors.EntryDirectionMismatch,
        BankErrors.EntryAmountMismatch, BankErrors.EntryDateMismatch, BankErrors.EntryAccountMismatch, BankErrors.EntryCurrencyMismatch,
    ];

    private static readonly string[] KernelRuleCodes = [KernelErrorCodes.RuleResultInvalid, KernelErrorCodes.RuleProviderFailed, KernelErrorCodes.RuleProviderMissing];

    /// <summary>One run's state the properties need between steps.</summary>
    private sealed class Run(int seed)
    {
        public Random Rng { get; } = new(seed);

        public int Seed { get; } = seed;

        public string Binding { get; set; } = RuleBindings.BuiltIn;

        public List<Guid> Entries { get; } = [];

        public List<string> BankRefs { get; } = [];

        public Dictionary<Guid, BankEntryProposal?> BeforePost { get; } = [];

        public int Statements { get; set; }

        public int Committed { get; set; }

        public int Proposed { get; set; }

        public int NoOps { get; set; }

        public int Refusals { get; set; }

        public T Pick<T>(IReadOnlyList<T> items) => items[Rng.Next(items.Count)];

        public bool Chance(double p) => Rng.NextDouble() < p;
    }

    private static PartyRef? PartyOf(BankProposalKind kind, Guid? id) => id is not { } party ? null : kind switch
    {
        BankProposalKind.RecordMade => PurchaseStreams.Party(party),
        _ => SalesStreams.Party(party),
    };

    /// <summary>Decision 9's equal match: kind, party, payment, and the applications in order (documents ordinal, amounts numeric).</summary>
    private static bool EqualMatch(BankEntryProposal current, ProposeBankEntryMatch command)
    {
        var applications = command.Applications ?? [];
        return current.Kind == command.Kind
            && Equals(current.Party, PartyOf(command.Kind, command.PartyId))
            && current.PaymentNo == command.PaymentNo
            && current.Applications.Count == applications.Count
            && current.Applications.Zip(applications).All(p => string.Equals(p.First.DocumentNo, p.Second.DocumentNo, StringComparison.Ordinal) && p.First.Amount == p.Second.Amount && p.First.WriteOffRemainder == p.Second.WriteOffRemainder);
    }

    private static BankStatementLine RandomLine(Run run, string bankRef)
    {
        var day = new DateOnly(2026, 11, run.Rng.Next(1, 31));
        return run.Rng.Next(8) switch
        {
            0 => new BankStatementLine(Nov10, 434.00m, Nov10, bankRef, null, CustomerName, PayerIban, "13", null),
            1 => new BankStatementLine(Nov12, run.Pick(new[] { 124.00m, 100.00m, 30.00m }), Nov12, bankRef, null, "Mari Maasikas", PayerIban, null, "Arve SI-2, viitenumber 26"),
            2 => new BankStatementLine(Nov20, -1000.00m, Nov20, bankRef, run.Pick(new[] { "PM-1", "PM-2" }), VendorName, IbanA, null, "A-1001"),
            3 => new BankStatementLine(Nov20, -1000.00m, Nov20, bankRef, null, VendorName, IbanA, null, null),
            4 => new BankStatementLine(day, -2.50m, day, bankRef, null, null, null, null, "Teenustasu"),
            5 => new BankStatementLine(day, run.Pick(new[] { 10.00m, 124.00m, 500.00m }), day, bankRef, null, null, null, null, null),
            6 => new BankStatementLine(day, 50.00m, day, bankRef, null, "Acme OÜ", IbanB, "26", "ref 13 2024"),
            _ => new BankStatementLine(day, -run.Pick(new[] { 2.50m, 1000.00m }), day, bankRef, "PM-9", null, IbanC, null, null),
        };
    }

    private static BankProposedMatch RandomHint(Run run) => run.Rng.Next(6) switch
    {
        0 => Received(PendingBank.Custom, Apply("SI-2", 124.00m)),
        1 => Received(PendingBank.Custom, Apply("SI-1", 10.00m), Apply("SI-2", 10.00m)),
        2 => new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, V, null, []),
        3 => Link(PendingBank.Custom, "PM-1"),
        4 => Received(PendingBank.Custom, Apply("PI-1", 1.00m)),
        _ => Received(BankProposalRules.Reference, Apply("SI-1", 1.00m)),
    };

    /// <summary>
    /// A random <c>bank-entry.propose</c> of <paramref name="entry"/>. With <paramref name="repeat"/> (or by chance) and a
    /// current proposal, it proposes that match again: from the current outside source (decision 9's no-op), or from
    /// acme-recon when the current one is the rule's (a no-op only when it was rejected). The external reference stays
    /// random, as decision 9 ignores it.
    /// </summary>
    private static ProposeBankEntryMatch RandomProposal(Run run, Guid entry, BankEntryState state, bool repeat = false)
    {
        var abs = Math.Abs(state.Entry.Amount);
        var externalRef = run.Chance(0.5) ? "RUN-" + run.Rng.Next(1, 4).ToString(CultureInfo.InvariantCulture) : null;
        if (PendingBank.ProposalOf(state) is { } current && (repeat || run.Chance(0.3)))
        {
            return Propose(
                entry, current.Kind, current.Party is { } party ? Guid.Parse(party.Id) : null, current.PaymentNo,
                current.Applications.Count == 0 ? null : [.. current.Applications], PendingBank.SourceOf(current) ?? AcmeSource, externalRef);
        }

        var source = run.Pick(new[] { AcmeSource, AcmeSource, "other-matcher", "bad source" });
        return run.Rng.Next(9) switch
        {
            0 => Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", Math.Min(abs, 434.00m))], source, externalRef),
            1 => Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", Math.Min(abs, 124.00m))], source, externalRef),
            2 => Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, null, source, externalRef),
            3 => Propose(entry, BankProposalKind.RecordMade, VendorV, null, null, source, externalRef),
            4 => Propose(entry, BankProposalKind.RecordMade, VendorV, null, [Apply("PI-1", Math.Min(abs, 1000.00m))], source, externalRef),
            5 => Propose(entry, BankProposalKind.LinkPayment, null, run.Pick(new[] { "PM-1", "PM-2", "PM-9" }), null, source, externalRef),
            6 => Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", abs + 1.00m)], source, externalRef),
            7 => Propose(entry, BankProposalKind.RecordReceived, CustomerD, null, [Apply("SI-1", 1.00m)], source, externalRef),
            _ => Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 1.005m)], source, externalRef),
        };
    }

    /// <summary>The command an entry record pre-fills from its current proposal (bank-web BW32, BW33).</summary>
    private static Command? Prefilled(BankEntryState state, BankEntryProposal proposal)
    {
        var entry = state.Entry;
        IReadOnlyList<PaymentApplication>? applications = proposal.Applications.Count == 0 ? null : proposal.Applications;
        return proposal.Kind switch
        {
            BankProposalKind.RecordReceived when proposal.Party is { } party =>
                new RecordReceivedPayment(Id(), Guid.Parse(party.Id), entry.BookingDate, BankGl, entry.Amount, null, entry.Reference, applications, entry.EntryId),
            BankProposalKind.RecordMade when proposal.Party is { } party =>
                new RecordMadePayment(Id(), Guid.Parse(party.Id), entry.BookingDate, BankGl, -entry.Amount, null, entry.Reference, applications, entry.EntryId),
            BankProposalKind.LinkPayment => new MatchBankEntryToPayment(Id(), entry.EntryId, proposal.PaymentNo!),
            _ => null,
        };
    }

    /// <summary>BER103: a stored current proposal passes the slot's checks (rule external aside) and the state check, and its pre-filled command is not refused by a bank-entry check.</summary>
    private static async Task AssertValidWhenStored(BankRuleWorld w, Run run, Guid entryId)
    {
        var state = Entry(w.Kernel, entryId);
        if (PendingBank.ProposalOf(state) is not { } proposal)
        {
            return;
        }

        Assert.Contains(proposal.Rule, RuleCodes);
        var match = new BankProposedMatch(proposal.Kind, proposal.Rule == PendingBank.External ? PendingBank.Custom : proposal.Rule, proposal.Party, proposal.PaymentNo, proposal.Applications);
        Assert.Empty(PendingBank.Problems(state.Entry.Amount, 2, match));
        var account = w.Kernel.State<BankAccountState>(BankStreams.Account(Company, state.Entry.BankAccount))!;
        var errors = await w.Kernel.ReadCommittedAsync(P, reads => BankProposalValidator.Check(state.Entry, account, match, reads), Ct);
        Assert.True(errors.Count == 0, $"Seed {run.Seed}: stored proposal of {entryId} fails the state check: {Json(errors)}");
        if (Prefilled(state, proposal) is { } prefilled)
        {
            var simulated = w.Kernel.Simulate(P, CommandPlan.Of(prefilled));
            Assert.DoesNotContain(simulated.Errors, e => e.Code.StartsWith("bank-entry.", StringComparison.Ordinal));
        }
    }

    private static async Task Step(BankRuleWorld w, Run run)
    {
        var open = run.Entries.Where(e => Entry(w.Kernel, e).Status == BankEntryStatus.Open).ToArray();
        switch (run.Rng.Next(10))
        {
            case 0:
            {
                run.Binding = run.Pick(Providers);
                Bind(w, run.Binding);
                break;
            }

            case 1:
                SetHint(w, run.BankRefs.Count > 0 && run.Chance(0.8) ? run.Pick(run.BankRefs) : "N" + run.Rng.Next(100), RandomHint(run));
                break;

            case 2:
            case 3:
                await Import(w, run);
                break;

            case 4:
            case 5:
            case 6:
                if (run.Entries.Count > 0)
                {
                    var entry = open.Length > 0 && run.Chance(0.85) ? run.Pick(open) : run.Pick(run.Entries);
                    await ProposeStep(w, run, entry);
                }

                break;

            case 7:
                if (open.Length > 0)
                {
                    var entry = run.Pick(open);
                    if (run.Chance(0.5))
                    {
                        var (_, rejected) = Both(w, P, new RejectBankEntryProposal(Id(), entry, "random"));
                        if (rejected.Committed && run.Chance(0.6))
                        {
                            // Decision 9: proposing the rejected match again decides nothing.
                            await ProposeStep(w, run, entry, repeat: true);
                        }
                    }
                    else if (PendingBank.ProposalOf(Entry(w.Kernel, entry)) is { } proposal && Prefilled(Entry(w.Kernel, entry), proposal) is { } accept)
                    {
                        Both(w, P, accept);
                    }
                }

                break;

            case 8:
            {
                var matched = run.Entries.Where(e => Entry(w.Kernel, e).Status == BankEntryStatus.Matched).ToArray();
                if (matched.Length > 0)
                {
                    Both(w, P, new UnmatchBankEntry(Id(), run.Pick(matched)));
                }

                break;
            }

            default:
            {
                var posted = run.Entries.Where(e => Entry(w.Kernel, e).Status == BankEntryStatus.Posted).ToArray();
                if (posted.Length > 0 && run.Chance(0.5))
                {
                    var entry = run.Pick(posted);
                    var (_, reversed) = Both(w, P, Reverse(entry, Nov30));
                    if (reversed.Committed)
                    {
                        // BER110 / BW24 as amended: post then reverse restores the current proposal.
                        Assert.Equal(Json(run.BeforePost[entry]), Json(PendingBank.ProposalOf(Entry(w.Kernel, entry))));
                        Assert.Equal(BankEntryStatus.Open, Entry(w.Kernel, entry).Status);
                    }
                }
                else if (open.Length > 0)
                {
                    var entry = run.Pick(open);
                    var before = PendingBank.ProposalOf(Entry(w.Kernel, entry));
                    var (_, post) = Both(w, P, Post(entry, To(FinancialCosts)));
                    if (post.Committed)
                    {
                        run.BeforePost[entry] = before;
                    }
                }

                break;
            }
        }
    }

    private static async Task Import(BankRuleWorld w, Run run)
    {
        run.Statements++;
        var statementId = $"R-{run.Statements}";
        var lines = new List<BankStatementLine>();
        for (var i = 0; i < run.Rng.Next(1, 5); i++)
        {
            var bankRef = run.BankRefs.Count > 0 && run.Chance(0.15) ? run.Pick(run.BankRefs) : $"{statementId}-{i + 1}";
            lines.Add(RandomLine(run, bankRef));
        }

        var command = Statement(statementId, 0m, [.. lines]);
        var before = Snapshot(w.Kernel);
        var (_, result) = Both(w, P, command);
        if (!result.Committed)
        {
            // BER102: refused with a code of Errors or a refusal it would give today, and nothing written.
            run.Refusals++;
            Assert.All(result.Errors, e => Assert.True(
                KernelRuleCodes.Contains(e.Code) || e.Code.StartsWith("bank-statement.", StringComparison.Ordinal) || e.Code.StartsWith("bank-account.", StringComparison.Ordinal),
                $"Seed {run.Seed}: an import was refused with {e.Code}"));
            Assert.Equal(before, Snapshot(w.Kernel));
            return;
        }

        run.Committed++;
        var imported = All<BankEntryImported>(result);
        foreach (var entry in imported)
        {
            run.Entries.Add(entry.EntryId);
            if (entry.BankReference is { } reference && !run.BankRefs.Contains(reference))
            {
                run.BankRefs.Add(reference);
            }

            if (entry.DuplicateOf is not null)
            {
                Assert.Null(entry.Proposal);
                continue;
            }

            // BER107: the binding, and the hint the provider read, are in the read set.
            Assert.True(HasRead(result, RuleBindings.RecordOf(Company, Slot)), $"Seed {run.Seed}: the binding is not in the import's read set.");
            if (run.Binding == BankRuleToys.Hint && entry.BankReference is { } hinted)
            {
                Assert.True(HasRead(result, BankRuleToys.HintOf(Company, hinted)), $"Seed {run.Seed}: toy.hint's read of {hinted} is not in the read set.");
            }

            if (entry.Proposal is { } proposal)
            {
                // BER104: the marker is derived from the binding at the import's read versions; no input sets Source.
                Assert.Equal(run.Binding == RuleBindings.BuiltIn ? null : run.Binding, PendingBank.ProviderOf(proposal));
                Assert.Null(PendingBank.SourceOf(proposal));
                Assert.Null(PendingBank.ExternalRefOf(proposal));
                Assert.NotEqual(PendingBank.External, proposal.Rule);
                await AssertValidWhenStored(w, run, entry.EntryId);
            }
        }
    }

    private static async Task ProposeStep(BankRuleWorld w, Run run, Guid entryId, bool repeat = false)
    {
        var before = Entry(w.Kernel, entryId);
        var current = PendingBank.ProposalOf(before);
        var command = RandomProposal(run, entryId, before, repeat);
        var snapshot = Snapshot(w.Kernel);
        var (_, result) = Both(w, Acme, command);
        if (!result.Committed)
        {
            run.Refusals++;
            Assert.All(result.Errors, e => Assert.Contains(e.Code, ProposeCodes));
            Assert.Equal(snapshot, Snapshot(w.Kernel));
            return;
        }

        var after = Entry(w.Kernel, entryId);

        // BER105: never matched or posted by a proposal alone.
        Assert.Equal((before.Status, before.PaymentNo, before.PostingNo), (after.Status, after.PaymentNo, after.PostingNo));
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);

        // BER105: idempotent and sticky.
        var nothing = current is not null && EqualMatch(current, command) && (PendingBank.SourceOf(current) == command.Source || before.ProposalRejected);
        if (nothing)
        {
            run.NoOps++;
            Assert.Empty(result.Events);
            Assert.Equal(Json(before), Json(after));
            return;
        }

        run.Proposed++;
        var proposed = One<BankEntryProposed>(result);
        Assert.Single(result.Events);
        Assert.Equal(AcmeRecon, proposed.ProposedBy);
        Assert.False(after.ProposalRejected);

        // BER104: Source set exactly when bank-entry.propose stored it; then the rule is external and Provider null.
        Assert.Equal((PendingBank.External, (string?)null, command.Source, command.ExternalRef), (proposed.Proposal.Rule, PendingBank.ProviderOf(proposed.Proposal), PendingBank.SourceOf(proposed.Proposal), PendingBank.ExternalRefOf(proposed.Proposal)));
        await AssertValidWhenStored(w, run, entryId);
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 40)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task BER102_to_BER110_random_sequences_of_bindings_imports_proposals_and_bank_commands(int seed)
    {
        // [INVARIANT] BER102 (checked or refused; a refused import writes nothing), BER103 (valid when stored), BER104 (the
        // marker is derived), BER105 (idempotent and sticky; never matched by a proposal alone), BER106 (simulate is
        // execute, every step; replay is stable, at the end), BER107 (binding and provider reads in the read set), BER108
        // (company B untouched), BER109 (indexes and rule codes), BER110 (an entry is cleared at most once; post then
        // reverse restores the current proposal).
        var run = new Run(seed);
        var w = World();
        AddCompanyB(w);
        Given(w.Kernel, InB, S1());
        var companyBStates = Json(new[] { 1, 2, 3, 4 }.Select(l => w.Kernel.State<BankEntryState>(BankStreams.Entry(CompanyB, BankEntries.Id(Tenant, CompanyB, Lhv, S1Id, l)))).ToArray());
        await Import(w, run);

        for (var step = 0; step < 30; step++)
        {
            await Step(w, run);
        }

        // BER108
        Assert.Equal(companyBStates, Json(new[] { 1, 2, 3, 4 }.Select(l => w.Kernel.State<BankEntryState>(BankStreams.Entry(CompanyB, BankEntries.Id(Tenant, CompanyB, Lhv, S1Id, l)))).ToArray()));
        Assert.NotNull(w.Kernel.State<BankEntryState>(BankStreams.Entry(CompanyB, BankEntries.Id(Tenant, CompanyB, Lhv, S1Id, 1))));

        // BER110: cleared at most once at any time: matched and unmatched alternate per entry.
        foreach (var entry in run.Entries)
        {
            var depth = 0;
            foreach (var e in w.Kernel.Log.Where(e => e.Stream == BankStreams.Entry(Company, entry)).Select(e => e.Event))
            {
                depth += e switch
                {
                    BankEntryMatched => 1,
                    BankEntryPostedToAccount => 1,
                    BankEntryUnmatched => -1,
                    BankEntryPostingReversed => -1,
                    _ => 0,
                };
                Assert.InRange(depth, 0, 1);
            }
        }

        // BER106: replay rebuilds identical entry states.
        var replayed = w.Kernel.Replay();
        foreach (var entry in run.Entries)
        {
            Assert.Equal(Json(Entry(w.Kernel, entry)), Json(Entry(replayed, entry)));
        }

        // BER109: no list index holds an external ref, a counterparty name or IBAN; every current rule is one of six codes.
        var store = new IndexKeyStore(w.Kernel);
        await store.ReadEveryBankListAsync(w.Kernel);
        foreach (var text in new[] { "RUN-", AcmeSource, "other-matcher", CustomerName, VendorName, "Maasikas", PayerIban, IbanA, IbanB, IbanC })
        {
            Assert.DoesNotContain(store.Keys, k => k.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        Assert.All(run.Entries.Select(e => PendingBank.ProposalOf(Entry(w.Kernel, e))).OfType<BankEntryProposal>(), p => Assert.Contains(p.Rule, RuleCodes));
    }

    [Fact]
    public async Task BER102_to_BER110_the_random_sequences_reach_every_case()
    {
        // The sequences are not vacuous: over the 40 seeds there are committed imports, refused imports, saved proposals,
        // proposals that decide nothing, and refused proposals.
        int committed = 0, proposed = 0, noOps = 0, refusals = 0;
        for (var seed = 1; seed <= 40; seed++)
        {
            var run = new Run(seed);
            var w = World();
            await Import(w, run);
            for (var step = 0; step < 30; step++)
            {
                await Step(w, run);
            }

            committed += run.Committed;
            proposed += run.Proposed;
            noOps += run.NoOps;
            refusals += run.Refusals;
        }

        Assert.True(committed >= 40, $"committed imports {committed}");
        Assert.True(proposed >= 40, $"saved proposals {proposed}");
        Assert.True(noOps >= 5, $"proposals that decided nothing {noOps}");
        Assert.True(refusals >= 40, $"refusals {refusals}");
    }
}
