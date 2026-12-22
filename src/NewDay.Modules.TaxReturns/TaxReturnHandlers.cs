using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// One company's tax lines of one month and one document kind (ADR 0018): the synchronous projection a filing reads,
/// so a posting into the month and a filing of it conflict (spec K30).
/// </summary>
/// <param name="Lines">The lines whose tax date is in the month, in commit order.</param>
/// <param name="Booked">The tax those lines booked on tax accounts, in commit order (spec slice-4/vat-settlement); null for none.</param>
public sealed record TaxReturnLineRow(IReadOnlyList<TaxReturnLine> Lines, IReadOnlyList<TaxBookedAmount>? Booked = null);

/// <summary>The folds of the tax returns module. Pure.</summary>
internal static class TaxReturnFolds
{
    /// <summary>True for a filing that counts: pending, filed by hand or accepted.</summary>
    public static bool Counts(TaxReturnFiling filing) => filing.Status is TaxFilingStatus.Pending or TaxFilingStatus.FiledByHand or TaxFilingStatus.Accepted;

    /// <summary>The last filing that counts, or null.</summary>
    public static TaxReturnFiling? Counting(TaxPeriodState? state) => state?.Filings.LastOrDefault(Counts);

    /// <summary>The fold of a period stream.</summary>
    public static TaxPeriodState? ApplyPeriod(TaxPeriodState? state, Event e) => e switch
    {
        TaxReturnFiled f => With(
            state ?? new TaxPeriodState(f.ReturnCode, f.PeriodStart, f.PeriodEnd, TaxPeriodStatus.Open, [], []),
            new TaxReturnFiling(f.FilingNo, TaxFilingKind.Original, f.Channel, f.Status, null, [], f.Return, f.File, null, []),
            []),
        TaxReturnAmended a when state is not null => With(
            state,
            new TaxReturnFiling(a.FilingNo, TaxFilingKind.Amendment, a.Channel, a.Status, null, [], a.Return, a.File, a.Difference, a.CoveredLateDocuments),
            [.. state.LateDocuments.Where(d => !a.CoveredLateDocuments.Contains(d))]),
        TaxFilingResultRecorded r when state is not null => Recorded(state, r),
        TaxReturnAmendmentDue d when state is not null => state.LateDocuments.Contains(d.Document) ? state : state with { LateDocuments = [.. state.LateDocuments, d.Document] },
        TaxReturnAmendmentNotNeeded n when state is not null => state with { LateDocuments = [.. state.LateDocuments.Where(d => !n.Documents.Contains(d))] },
        TaxReturnSettled s when state is not null => state with
        {
            Settlements = [.. state.Settlements ?? [], new TaxPeriodSettlement(s.FilingNo, s.PostingDate, s.DocumentNo, s.Payable, s.Lines, false)],
        },
        TaxSettlementReversalPending p when state is not null => state with
        {
            Settlements = [.. (state.Settlements ?? []).Select(s => s.FilingNo == p.FilingNo ? s with { ReversalPending = true } : s)],
        },
        TaxSettlementReversed r when state is not null => state with
        {
            Settlements = [.. (state.Settlements ?? []).Select(s => s.FilingNo == r.FilingNo ? s with { Reversed = true, ReversalPending = false } : s)],
        },
        _ => state,
    };

    /// <summary>The row key of <see cref="TaxReturnStreams.PendingReversalsCategory"/>: the company of the period stream.</summary>
    public static string? PendingReversalsKey(StreamId stream, Event e) =>
        e is TaxSettlementReversalPending or TaxSettlementReversed && TaxReturnStreams.CompanyOfKey(stream.Key) is { } company
            ? company.Value.ToString("D", CultureInfo.InvariantCulture)
            : null;

    /// <summary>The fold of a company's pending reversals: a pending reversal is added, a posted reversal removed.</summary>
    public static TaxPendingReversals? ApplyPendingReversals(TaxPendingReversals? row, SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reversals = row?.Reversals ?? [];
        return input.Event switch
        {
            TaxSettlementReversalPending p => new TaxPendingReversals([.. reversals, new TaxPendingReversal(p.ReturnCode, p.PeriodStart, p.FilingNo)]),
            // A reversal that was never pending (posted at once) leaves the row as it is, and creates none.
            TaxSettlementReversed r when reversals.Contains(new TaxPendingReversal(r.ReturnCode, r.PeriodStart, r.FilingNo)) =>
                new TaxPendingReversals([.. reversals.Where(x => x != new TaxPendingReversal(r.ReturnCode, r.PeriodStart, r.FilingNo))]),
            _ => row,
        };
    }

    private static TaxPeriodState With(TaxPeriodState state, TaxReturnFiling filing, IReadOnlyList<TaxDocumentRef> late)
    {
        IReadOnlyList<TaxReturnFiling> filings = [.. state.Filings, filing];
        return state with { Filings = filings, Status = StatusOf(filings), LateDocuments = late };
    }

    private static TaxPeriodState Recorded(TaxPeriodState state, TaxFilingResultRecorded r)
    {
        var index = state.Filings.ToList().FindIndex(f => f.FilingNo == r.FilingNo);
        if (index < 0)
        {
            return state;
        }

        var filing = state.Filings[index];
        var status = r.Outcome switch
        {
            TaxFilingOutcome.Accepted => TaxFilingStatus.Accepted,
            TaxFilingOutcome.Rejected => TaxFilingStatus.Rejected,
            _ => TaxFilingStatus.Failed,
        };
        var updated = filing with { Status = status, Reference = r.Reference, Problems = r.Problems };
        IReadOnlyList<TaxReturnFiling> filings = [.. state.Filings.Select((f, i) => i == index ? updated : f)];
        var late = state.LateDocuments;
        if (!Counts(updated))
        {
            // A void original leaves nothing filed: the next original covers every line, so nothing is late (K38). A
            // void amendment leaves the earlier filing counting: the documents it covered are late again (K40).
            late = filing.Kind == TaxFilingKind.Original
                ? []
                : [.. filing.CoveredLateDocuments, .. state.LateDocuments.Where(d => !filing.CoveredLateDocuments.Contains(d))];
        }

        return state with { Filings = filings, Status = StatusOf(filings), LateDocuments = late };
    }

    private static TaxPeriodStatus StatusOf(IReadOnlyList<TaxReturnFiling> filings) => filings.LastOrDefault(Counts)?.Kind switch
    {
        null => TaxPeriodStatus.Open,
        TaxFilingKind.Original => TaxPeriodStatus.Filed,
        _ => TaxPeriodStatus.Amended,
    };

    /// <summary>The month rows a posted document's lines go to.</summary>
    /// <exception cref="ArgumentException">The document has tax lines but its stream is not keyed by a company; the kernel refuses the command (projection-key-valid) rather than lose the lines.</exception>
    public static IReadOnlyList<string> LineKeys(StreamId stream, Event e)
    {
        var lines = TaxReturnLines.From(stream, e);
        if (lines.Count == 0)
        {
            return [];
        }

        var company = TaxReturnStreams.CompanyOfKey(stream.Key)
            ?? throw new ArgumentException($"Stream {stream} of a posted document is not keyed by its company, so its tax lines have no tax month row.", nameof(stream));
        return [.. lines.Select(l => TaxReturnStreams.MonthKey(company, l.TaxDate)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Adds the document's lines of the row's month to the row.</summary>
    public static TaxReturnLineRow ApplyLines(string key, TaxReturnLineRow? row, Event e)
    {
        var month = key[(key.LastIndexOf(':') + 1)..];
        bool InMonth(DateOnly taxDate) => taxDate.ToString("yyyy-MM", CultureInfo.InvariantCulture) == month;
        return new TaxReturnLineRow(
            [.. row?.Lines ?? [], .. TaxReturnLines.From(default, e).Where(l => InMonth(l.TaxDate))],
            [.. row?.Booked ?? [], .. TaxReturnLines.Booked(e).Where(b => InMonth(b.TaxDate))]);
    }
}

/// <summary>The handlers of <c>vat.file-return</c>, <c>vat.amend-return</c> and <c>vat.record-filing-result</c>. Pure.</summary>
internal static partial class TaxReturnHandlers
{
    /// <summary>
    /// What a filing needs. The filer is the finance seller (spec seller-master-data decision 10): the details' legal name
    /// and registration number, or without details the company's name and registration number.
    /// </summary>
    internal sealed record Setup(CompanyState Company, TaxReturnDefinition Definition, TaxFilingChannelInfo Channel, TaxReturnFiler Filer);

    public static Decision File(FileTaxReturn c, IReadContext reads)
    {
        // Only a person signed in now files: the kernel refuses anyone else before this runs ([RequiresSignedInPerson], #813).
        var (setup, errors) = Resolve(c.ReturnCode, c.PeriodStart, c.Channel, reads);
        if (setup is null)
        {
            return Decision.Refuse(errors);
        }

        var company = reads.Context.Company;
        var definition = setup.Definition;
        var stream = TaxReturnStreams.Period(company, definition.Code, c.PeriodStart);
        var state = reads.Get<TaxPeriodState>(stream);
        if (TaxReturnFolds.Counting(state) is not null)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.AlreadyFiled,
                string.Create(CultureInfo.InvariantCulture, $"The {definition.Code} return for the period from {c.PeriodStart:yyyy-MM-dd} is already filed."),
                "periodStart",
                "file-once",
                new SuggestedCommand(Name<AmendTaxReturn>(), "File an amended return for the period instead.")));
        }

        var (taxReturn, booked) = Compute(setup.Company, definition, c.PeriodStart, reads);
        var annexWarnings = AnnexWarnings(setup.Company, definition, c.PeriodStart, reads);
        var (file, formatErrors) = Write(setup, taxReturn, reads);
        if (file is null)
        {
            return Decision.Refuse(formatErrors);
        }

        if (Changed(c.ExpectedHash, file) is { } changed)
        {
            return Decision.Refuse(changed);
        }

        var (confirmed, unconfirmed) = Confirmations(annexWarnings, c.ConfirmedWarnings, Name<FileTaxReturn>());
        if (unconfirmed.Count > 0)
        {
            return Decision.Refuse(unconfirmed);
        }

        var filingNo = (state?.Filings.Count ?? 0) + 1;
        var filed = Decision.Emit(stream, new TaxReturnFiled(
            definition.Code,
            c.PeriodStart,
            taxReturn.End,
            filingNo,
            setup.Channel.Code,
            setup.Channel.Electronic ? TaxFilingStatus.Pending : TaxFilingStatus.FiledByHand,
            setup.Filer,
            taxReturn,
            file,
            confirmed));
        return Warn(BankPostingWarnings(SettleFiling(filed, stream, setup, taxReturn, booked, state, filingNo, Name<FileTaxReturn>(), reads), taxReturn), [.. annexWarnings, .. TaxLateLines.ForPeriod(setup.Company, setup.Definition, c.PeriodStart, reads)]);
    }

    /// <summary>
    /// A warning per bank posting an annex lists under the posting's number because it has no vendor document number
    /// (review of #370): the annex should name the vendor's invoice. Advice only; the filing is accepted.
    /// </summary>
    private static Decision BankPostingWarnings(Decision decision, TaxReturn taxReturn)
    {
        if (decision.Errors.Count > 0)
        {
            return decision;
        }

        var rows = taxReturn.Annexes
            .SelectMany(a => a.Rows.Select(r => (Annex: a.Code, Row: r)))
            .Where(x => x.Row.DocumentKind is TaxDocumentKinds.BankPosting or TaxDocumentKinds.BankPostingReversal && x.Row.ListedNo == x.Row.DocumentNo)
            .DistinctBy(x => (x.Annex, x.Row.DocumentKind, x.Row.DocumentNo));
        foreach (var (annex, row) in rows)
        {
            decision = decision.AndWarn(new TypedError(
                TaxReturnErrors.BankPostingWithoutVendorDocument,
                $"Bank posting {row.DocumentNo} is listed in annex {annex} under its own number: it has no vendor document number.",
                "periodStart",
                "annex-names-vendor-document",
                args: ErrorArgs.Of(("annex", annex), ("documentNo", row.DocumentNo))));
        }

        return decision;
    }

    /// <summary>
    /// The keys of the <see cref="TaxReturnErrors.AnnexIdentifierMissing"/> warnings the command confirms, in the warnings'
    /// order (null when the filing needs none), and one <see cref="TaxReturnErrors.AnnexIdentifierUnconfirmed"/> per
    /// warning it does not (spec issued-numbers-and-annex-warnings decision 10). Keys compare exactly (ordinal); a key no
    /// warning has is ignored.
    /// </summary>
    private static (IReadOnlyList<string>? Confirmed, IReadOnlyList<TypedError> Unconfirmed) Confirmations(
        IReadOnlyList<TypedError> annexWarnings, IReadOnlyList<string>? confirmedWarnings, string command)
    {
        var given = (confirmedWarnings ?? []).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        var needed = new List<string>();
        var unconfirmed = new List<TypedError>();
        foreach (var warning in annexWarnings)
        {
            if (warning.Args?.GetValueOrDefault("confirmKey") is not { } key || needed.Contains(key, StringComparer.Ordinal))
            {
                continue;
            }

            needed.Add(key);
            if (!given.Contains(key))
            {
                var annex = warning.Args.GetValueOrDefault("annex") ?? string.Empty;
                var number = warning.Args.GetValueOrDefault("partyNumber");
                unconfirmed.Add(new TypedError(
                    TaxReturnErrors.AnnexIdentifierUnconfirmed,
                    $"The return leaves a party{(number is null ? "" : $" ({number})")} out of {annex}; confirm it or correct the party's documents first.",
                    "confirmedWarnings",
                    "annex-identifier-confirmed",
                    new SuggestedCommand(command, "Confirm the listed parties on the VAT return and file again."),
                    ErrorArgs.Of(
                        ("annex", annex),
                        ("partyKind", warning.Args.GetValueOrDefault("partyKind")),
                        ("partyId", warning.Args.GetValueOrDefault("partyId")),
                        ("partyNumber", number),
                        ("confirmKey", key))));
            }
        }

        return (needed.Count == 0 ? null : needed, unconfirmed);
    }

    /// <summary>Adds the annex warnings a committed filing confirmed to its result.</summary>
    private static Decision Warn(Decision decision, IReadOnlyList<TypedError> annexWarnings)
    {
        if (decision.Errors.Count > 0)
        {
            return decision;
        }

        foreach (var warning in annexWarnings)
        {
            decision = decision.AndWarn(warning);
        }

        return decision;
    }

    public static Decision Amend(AmendTaxReturn c, IReadContext reads)
    {
        // Only a person signed in now amends: the kernel refuses anyone else before this runs ([RequiresSignedInPerson], #813).
        var (setup, errors) = Resolve(c.ReturnCode, c.PeriodStart, c.Channel, reads);
        if (setup is null)
        {
            return Decision.Refuse(errors);
        }

        var company = reads.Context.Company;
        var definition = setup.Definition;
        var stream = TaxReturnStreams.Period(company, definition.Code, c.PeriodStart);
        var state = reads.Get<TaxPeriodState>(stream);
        if (state is null || TaxReturnFolds.Counting(state) is not { } counting)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.NotFiled,
                string.Create(CultureInfo.InvariantCulture, $"The {definition.Code} return for the period from {c.PeriodStart:yyyy-MM-dd} has not been filed; there is nothing to amend."),
                "periodStart",
                "amend-filed-only",
                new SuggestedCommand(Name<FileTaxReturn>(), "File the period's return.")));
        }

        if (state.Filings.FirstOrDefault(f => f.Status == TaxFilingStatus.Pending) is { } pending)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.FilingPending,
                string.Create(CultureInfo.InvariantCulture, $"Filing {pending.FilingNo} of the period is waiting for the answer of channel {pending.Channel}."),
                "periodStart",
                "one-filing-at-a-time"));
        }

        // The whole new return, compared with the last counting filing; nothing filed is edited (spec K23).
        var (taxReturn, booked) = Compute(setup.Company, definition, c.PeriodStart, reads);
        var annexWarnings = AnnexWarnings(setup.Company, definition, c.PeriodStart, reads);
        var difference = TaxReturnCalculator.Difference(counting.Return, taxReturn);
        if (!TaxReturnCalculator.NeedsAmendment(difference))
        {
            return state.LateDocuments.Count == 0
                ? Decision.None
                : Decision.Emit(stream, new TaxReturnAmendmentNotNeeded(definition.Code, c.PeriodStart, state.LateDocuments));
        }

        var (file, formatErrors) = Write(setup, taxReturn, reads);
        if (file is null)
        {
            return Decision.Refuse(formatErrors);
        }

        if (Changed(c.ExpectedHash, file) is { } changed)
        {
            return Decision.Refuse(changed);
        }

        var (confirmed, unconfirmed) = Confirmations(annexWarnings, c.ConfirmedWarnings, Name<AmendTaxReturn>());
        if (unconfirmed.Count > 0)
        {
            return Decision.Refuse(unconfirmed);
        }

        var filingNo = state.Filings.Count + 1;
        var amended = Decision.Emit(stream, new TaxReturnAmended(
            definition.Code,
            c.PeriodStart,
            taxReturn.End,
            filingNo,
            counting.FilingNo,
            setup.Channel.Code,
            setup.Channel.Electronic ? TaxFilingStatus.Pending : TaxFilingStatus.FiledByHand,
            setup.Filer,
            taxReturn,
            difference,
            state.LateDocuments,
            file,
            confirmed));
        return Warn(BankPostingWarnings(SettleFiling(amended, stream, setup, taxReturn, booked, state, filingNo, Name<AmendTaxReturn>(), reads), taxReturn), [.. annexWarnings, .. TaxLateLines.ForPeriod(setup.Company, setup.Definition, c.PeriodStart, reads)]);
    }

    public static Decision RecordResult(RecordTaxFilingResult c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.System)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.FilingResultSystemOnly,
                "Only the filing worker records a channel's answer.",
                rule: "channel-receipts-only"));
        }

        var state = IsReturnCode(c.ReturnCode) ? reads.Get<TaxPeriodState>(TaxReturnStreams.Period(reads.Context.Company, c.ReturnCode, c.PeriodStart)) : null;
        var filing = state?.Filings.FirstOrDefault(f => f.FilingNo == c.FilingNo);
        if (state is null || filing is null)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.FilingNotFound,
                string.Create(CultureInfo.InvariantCulture, $"The {c.ReturnCode} period from {c.PeriodStart:yyyy-MM-dd} has no filing {c.FilingNo}."),
                "filingNo",
                "filing-exists"));
        }

        if (filing.Status != TaxFilingStatus.Pending)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.FilingNotPending,
                string.Create(CultureInfo.InvariantCulture, $"Filing {c.FilingNo} is {filing.Status}, not waiting for an answer."),
                "filingNo",
                "result-once"));
        }

        var stream = TaxReturnStreams.Period(reads.Context.Company, state.ReturnCode, state.Start);
        var recorded = Decision.Emit(stream, new TaxFilingResultRecorded(state.ReturnCode, state.Start, c.FilingNo, c.Outcome, c.Reference, c.Problems ?? []));

        // A void filing reverses its own settlement in the same command (spec slice-4/vat-settlement V21-V24); when no
        // open date is left for it, the answer still commits and the reversal waits (spec durable-filing-answer DF1).
        if (c.Outcome == TaxFilingOutcome.Accepted
            || (state.Settlements ?? []).All(s => s.FilingNo != c.FilingNo || s.Reversed || s.ReversalPending)
            || reads.Get<CompanyState>(FinanceStreams.Company(reads.Context.Company)) is not { } company)
        {
            return recorded;
        }

        return TaxSettlements.Reverse(recorded, stream, state, c.FilingNo, Name<RecordTaxFilingResult>(), CurrencyOf(company), reads, deferWhenNoOpenDate: true);
    }

    /// <summary>
    /// <c>vat.post-settlement-reversal</c> (spec durable-filing-answer DF2–DF7): posts the pending reversal of a void
    /// filing's settlement on the first open date on or after the settlement's posting date. Checks no accounts.
    /// </summary>
    public static Decision PostReversal(PostTaxSettlementReversal c, IReadContext reads)
    {
        if (PendingReversal(c.ReturnCode, c.PeriodStart, c.FilingNo, reads) is not { } pending)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.ReversalNotPending,
                string.Create(CultureInfo.InvariantCulture, $"Filing {c.FilingNo} of the {c.ReturnCode} period from {c.PeriodStart:yyyy-MM-dd} has no settlement reversal waiting to be posted."),
                "filingNo",
                "reversal-pending-only"));
        }

        var stream = TaxReturnStreams.Period(reads.Context.Company, pending.State.ReturnCode, pending.State.Start);
        return TaxSettlements.Reverse(Decision.None, stream, pending.State, c.FilingNo, Name<PostTaxSettlementReversal>(), CurrencyOf(pending.Company), reads, deferWhenNoOpenDate: false);
    }

    /// <summary>
    /// The pending reversal <c>vat.post-settlement-reversal</c> would post (the one predicate of its handler and of
    /// <see cref="PendingReversalReactor"/>): the period's state, the settlement whose reversal is pending and the
    /// company; null when there is nothing to post (an invalid return code, no such period or filing, a reversal not
    /// pending, no company).
    /// </summary>
    internal static (TaxPeriodState State, TaxPeriodSettlement Settlement, CompanyState Company)? PendingReversal(string returnCode, DateOnly periodStart, int filingNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        return IsReturnCode(returnCode)
            && reads.Get<TaxPeriodState>(TaxReturnStreams.Period(company, returnCode, periodStart)) is { } state
            && state.Settlements?.FirstOrDefault(s => s.FilingNo == filingNo) is { ReversalPending: true, Reversed: false } settlement
            && reads.Get<CompanyState>(FinanceStreams.Company(company)) is { } companyState
                ? (state, settlement, companyState)
                : null;
    }

    /// <summary>
    /// Posts a company's pending settlement reversals once an accounting period opens, reopens or is soft-closed listing
    /// the reversing command (spec
    /// durable-filing-answer DF2–DF5): one <c>vat.post-settlement-reversal</c> per pending reversal whose posting date
    /// now exists, with an id derived from the company, the tax period and the filing. A reversal that still has no
    /// open date stays pending, and the opening is never refused for it.
    /// </summary>
    internal sealed class PendingReversalReactor : ISyncReactor<PeriodOpened>, ISyncReactor<PeriodReopened>, ISyncReactor<PeriodSoftClosed>
    {
        public IEnumerable<Command> React(PeriodOpened @event, IReadContext reads) => Postable(reads);

        public IEnumerable<Command> React(PeriodReopened @event, IReadContext reads) => Postable(reads);

        // A soft-close that lists vat.post-settlement-reversal gives the reversal a date too (the same predicate).
        public IEnumerable<Command> React(PeriodSoftClosed @event, IReadContext reads) => Postable(reads);

        private static Command[] Postable(IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            // A version read of the row: an opening and a concurrently recorded answer conflict, so no reversal is left
            // pending while a date for it exists (spec durable-filing-answer DF29a).
            if (company.Value == Guid.Empty || reads.Get<TaxPendingReversals>(TaxReturnStreams.PendingReversals(company)) is not { Reversals.Count: > 0 } pending)
            {
                return [];
            }

            var name = Name<PostTaxSettlementReversal>();
            return
            [
                .. pending.Reversals
                    .Where(p => PendingReversal(p.ReturnCode, p.PeriodStart, p.FilingNo, reads) is { } posting
                        && TaxSettlements.ReversalDateOf(company, posting.Settlement.PostingDate, name, reads) is not null)
                    .Select(p => new PostTaxSettlementReversal(ReversalCommandId(reads.Context.Tenant, company, p), p.ReturnCode, p.PeriodStart, p.FilingNo)),
            ];
        }
    }

    /// <summary>The derived id of the <c>vat.post-settlement-reversal</c> of one pending reversal.</summary>
    internal static Guid ReversalCommandId(TenantId tenant, CompanyId company, TaxPendingReversal reversal) => DerivedIds.For(
        tenant,
        "tax-settlement-reversal",
        company.Value.ToString("D", CultureInfo.InvariantCulture),
        reversal.ReturnCode,
        reversal.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        reversal.FilingNo.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Adds the settlement of a filing that counts, when the return has a settlement setup (spec slice-4/vat-settlement):
    /// the same decision with the settlement added, or the refusal (the preview names it, spec vat-returns-web VR18).
    /// </summary>
    internal static Decision SettleFiling(
        Decision filed,
        StreamId stream,
        Setup setup,
        TaxReturn taxReturn,
        IReadOnlyList<TaxBookedAmount> booked,
        TaxPeriodState? state,
        int filingNo,
        string commandName,
        IReadContext reads)
    {
        var settlement = reads.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(reads.Context.Company, setup.Company.Country, setup.Definition.Code));
        return settlement is null
            ? filed
            : TaxSettlements.Settle(filed, stream, settlement, taxReturn, booked, state, filingNo, commandName, CurrencyOf(setup.Company), reads);
    }

    internal static Currency CurrencyOf(CompanyState company) => new(company.BaseCurrency, company.BaseCurrencyDecimals);

    /// <summary>The filer from the seller read (recorded reads of the company and its details).</summary>
    internal static TaxReturnFiler Filer(CompanyState company, IReadContext reads)
    {
        var seller = CompanySellers.Read(reads, reads.Context.Company);
        return new TaxReturnFiler(seller?.Name ?? company.Name, seller is null ? company.RegistrationNo : seller.RegistrationNumber, company.Country, company.BaseCurrency);
    }

    /// <summary>The company, the definition and the channel of a filing, or every problem found.</summary>
    private static (Setup? Setup, IReadOnlyList<TypedError> Errors) Resolve(string returnCode, DateOnly periodStart, string? channelCode, IReadContext reads)
    {
        var (company, definition, found) = ResolveDefinition(returnCode, periodStart, reads);
        if (company is null || definition is null)
        {
            return (null, found);
        }

        var errors = new List<TypedError>(found);
        var code = string.IsNullOrWhiteSpace(channelCode) ? TaxFilingChannels.Manual : channelCode.Trim();
        var channel = Channels(company, definition, reads).FirstOrDefault(ch => string.Equals(ch.Code, code, StringComparison.Ordinal));
        if (channel is null)
        {
            errors.Add(new TypedError(
                TaxReturnErrors.ChannelUnknown,
                $"No filing channel '{code}' carries the {definition.Code} return (format {definition.Format}); use '{TaxFilingChannels.Manual}' to file by hand.",
                "channel",
                "channel-carries-format"));
        }

        return errors.Count > 0 ? (null, errors) : (new Setup(company, definition, channel!, Filer(company, reads)), []);
    }

    /// <summary>
    /// The company and the versions of a return offered to it, or the problem found: no company, or a return not offered to
    /// it (<see cref="TaxReturnErrors.ReturnUnknown"/>, field <c>returnCode</c>; the company is returned with it).
    /// </summary>
    internal static (CompanyState? Company, TaxReturnVersionSet? Set, IReadOnlyList<TypedError> Errors) ResolveReturn(string returnCode, IReadContext reads)
    {
        var company = reads.Get<CompanyState>(FinanceStreams.Company(reads.Context.Company));
        if (company is null)
        {
            return (null, null, [new TypedError(
                FinanceErrors.CompanyNotFound,
                "The company of this context has not been created.",
                rule: "company-exists",
                suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."))]);
        }

        var returns = TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, company.Country)));
        var set = returns.FirstOrDefault(r => string.Equals(r.Code, returnCode, StringComparison.Ordinal));
        return set is not null
            ? (company, set, [])
            : (company, null, [new TypedError(
                TaxReturnErrors.ReturnUnknown,
                $"No tax return '{returnCode}' is offered to a company in {company.Country}; returns offered: {string.Join(", ", returns.Select(r => r.Code))}.",
                "returnCode",
                "return-offered")]);
    }

    /// <summary>
    /// The company and the definition of a period, or the problems found: no company, a return not offered to it
    /// (<see cref="TaxReturnErrors.ReturnUnknown"/>), a date that starts no period or a period before the definition
    /// applies. With problems of the period only, the company and the definition are returned with them.
    /// </summary>
    internal static (CompanyState? Company, TaxReturnDefinition? Definition, IReadOnlyList<TypedError> Errors) ResolveDefinition(string returnCode, DateOnly periodStart, IReadContext reads)
    {
        var (company, set, problems) = ResolveReturn(returnCode, reads);
        if (company is null || set is null)
        {
            return (company, null, problems);
        }

        // The period's version (spec vat-returns-history decision 1); before the first period, the first version.
        var definition = TaxReturnVersions.At(set, periodStart);
        if (!TaxReturnCalculator.IsPeriodStart(definition, periodStart))
        {
            return (company, definition, [new TypedError(
                TaxReturnErrors.PeriodStartInvalid,
                string.Create(CultureInfo.InvariantCulture, $"{periodStart:yyyy-MM-dd} is not the first day of a {definition.Code} period ({definition.PeriodMonths} month(s) from 1 January)."),
                "periodStart",
                "period-start")]);
        }

        if (periodStart < set.FirstPeriod)
        {
            return (company, definition, [new TypedError(
                TaxReturnErrors.PeriodBeforeDefinition,
                string.Create(CultureInfo.InvariantCulture, $"The {definition.Code} return applies to periods from {set.FirstPeriod:yyyy-MM-dd}."),
                "periodStart",
                "period-in-definition")]);
        }

        return (company, definition, []);
    }

    /// <summary>The channels of the company that carry the definition's format, in the slot's order (<c>manual</c> first).</summary>
    internal static IReadOnlyList<TaxFilingChannelInfo> Channels(CompanyState company, TaxReturnDefinition definition, IReadContext reads) =>
    [
        .. reads.Provide(TaxReturnSlots.Channels, new TaxFilingChannelRequest(reads.Context.Company, company.Country))
            .Where(ch => ch.Formats is null || ch.Formats.Contains(definition.Format, StringComparer.Ordinal)),
    ];

    /// <summary>The period's return of <paramref name="definition"/> from the tax lines of its months, with the tax those lines booked.</summary>
    internal static (TaxReturn Return, IReadOnlyList<TaxBookedAmount> Booked) Compute(CompanyState company, TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads)
    {
        var (lines, booked) = Lines(definition, periodStart, reads);
        var pairs = InternalCorrections(definition, lines, reads);
        return (TaxReturnCalculator.Calculate(definition, periodStart, lines, PartyTreatment(company.Country, reads), company.BaseCurrencyDecimals, pairs), booked);
    }

    /// <summary>
    /// The parties the annexes of the period's return leave out for want of an identifier
    /// (<see cref="TaxReturnCalculator.AnnexWarnings"/>), each with its record's number.
    /// </summary>
    internal static IReadOnlyList<TypedError> AnnexWarnings(CompanyState company, TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads) =>
        WithPartyNumbers(PartiesLeftOut(company, definition, periodStart, reads), reads);

    /// <summary>
    /// The customer and vendor records the period's <see cref="AnnexWarnings"/> name, each once; none for a period that has
    /// no return. For a read that loads them before it computes the warnings.
    /// </summary>
    internal static IReadOnlyList<StreamId> WarnedParties(string returnCode, DateOnly periodStart, IReadContext reads)
    {
        var (company, definition, problems) = ResolveDefinition(returnCode, periodStart, reads);
        if (company is null || definition is null || problems.Count > 0)
        {
            return [];
        }

        return
        [
            .. PartiesLeftOut(company, definition, periodStart, reads)
                .Select(w => PartyStream(w.Args?.GetValueOrDefault("partyKind"), w.Args?.GetValueOrDefault("partyId"), reads))
                .OfType<StreamId>()
                .Distinct(),
        ];
    }

    /// <summary>The annex warnings by the parties' kind and id only: no customer or vendor record is read.</summary>
    private static IReadOnlyList<TypedError> PartiesLeftOut(CompanyState company, TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads)
    {
        var (lines, _) = Lines(definition, periodStart, reads);
        var pairs = InternalCorrections(definition, lines, reads);
        return TaxReturnCalculator.AnnexWarnings(definition, periodStart, lines, PartyTreatment(company.Country, reads), company.BaseCurrencyDecimals, pairs);
    }

    /// <summary>
    /// The annex warnings with each party's record number (<c>partyNumber</c>), read from the customer or vendor record (a
    /// recorded read, only of warned parties); a party without a record or number is left without one (spec
    /// command-warnings section 7).
    /// </summary>
    internal static IReadOnlyList<TypedError> WithPartyNumbers(IReadOnlyList<TypedError> warnings, IReadContext reads) =>
        [.. warnings.Select(w => w.Code == TaxReturnErrors.AnnexIdentifierMissing && w.Args is { } args
            && args.GetValueOrDefault("partyKind") is { } kind && args.GetValueOrDefault("partyId") is { } id
            && PartyRecord(kind, id, reads) is { Number: { Length: > 0 } number }
                ? TaxReturnCalculator.AnnexWarning(
                    args.GetValueOrDefault("annex") ?? string.Empty,
                    kind,
                    id,
                    number,
                    args.GetValueOrDefault("amount") ?? string.Empty,
                    args.GetValueOrDefault("threshold") ?? string.Empty,
                    args.GetValueOrDefault("documents") ?? string.Empty,
                    args.GetValueOrDefault("confirmKey") ?? string.Empty)
                : w)];

    /// <summary>The number and current name of a customer or vendor record; null when there is none.</summary>
    internal static (string? Number, string Name)? PartyRecord(string kind, string id, IReadContext reads) => (kind, PartyStream(kind, id, reads)) switch
    {
        (SalesStreams.CustomerPartyKind, { } stream) when reads.Get<CustomerState>(stream) is { } customer => (customer.Number, customer.Name),
        (PurchaseStreams.VendorPartyKind, { } stream) when reads.Get<VendorState>(stream) is { } vendor => (vendor.Number, vendor.Name),
        _ => null,
    };

    /// <summary>The stream of a customer or vendor record; null for another kind or an id that is none.</summary>
    private static StreamId? PartyStream(string? kind, string? id, IReadContext reads) => !Guid.TryParse(id, out var partyId) ? null : kind switch
    {
        SalesStreams.CustomerPartyKind => SalesStreams.Customer(reads.Context.Company, partyId),
        PurchaseStreams.VendorPartyKind => PurchaseStreams.Vendor(reads.Context.Company, partyId),
        _ => null,
    };

    /// <summary>
    /// Whether the period's return declares anything (<see cref="TaxReturnCalculator.Declares"/>), reading the credit memos'
    /// internal-correction marks only when it matters: leaving pairs out removes annex rows and never changes a box, so
    /// only a return with no box amount and some annex row is computed again with the pairs.
    /// </summary>
    internal static bool Declares(string country, int decimals, TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads)
    {
        var (lines, _) = Lines(definition, periodStart, reads);
        var treatment = PartyTreatment(country, reads);
        var plain = TaxReturnCalculator.Calculate(definition, periodStart, lines, treatment, decimals);
        if (!TaxReturnCalculator.Declares(plain) || plain.Boxes.Any(b => b.Amount != 0m) || !OmitsInternalPairs(definition))
        {
            return TaxReturnCalculator.Declares(plain);
        }

        return TaxReturnCalculator.Declares(TaxReturnCalculator.Calculate(definition, periodStart, lines, treatment, decimals, InternalCorrections(definition, lines, reads)));
    }

    /// <summary>True when the definition has a per-document annex that leaves marked internal correction pairs out.</summary>
    internal static bool OmitsInternalPairs(TaxReturnDefinition definition) =>
        definition.Annexes.Any(a => a.InternalPairs == TaxReturnInternalPairs.Omit && a.Grouping == TaxReturnAnnexGrouping.PerDocument);

    /// <summary>The tax lines of the period's months and the tax they booked.</summary>
    private static (List<TaxReturnLine> Lines, List<TaxBookedAmount> Booked) Lines(TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads)
    {
        var company = reads.Context.Company;
        var end = TaxReturnCalculator.PeriodEnd(definition, periodStart);
        var lines = new List<TaxReturnLine>();
        var booked = new List<TaxBookedAmount>();
        for (var month = periodStart; month <= end; month = month.AddMonths(1))
        {
            foreach (var category in TaxReturnStreams.LineCategories)
            {
                if (reads.Get<TaxReturnLineRow>(StreamId.For(category, TaxReturnStreams.MonthKey(company, month))) is { } row)
                {
                    lines.AddRange(row.Lines);
                    booked.AddRange(row.Booked ?? []);
                }
            }
        }

        return (lines, booked);
    }

    /// <summary>
    /// The marked internal correction pairs among the credit memos of <paramref name="lines"/> (spec annex-internal-pairs
    /// decision 2), read from each credit memo's stream, which the mark writes (so a mark and a filing conflict). Only
    /// for the directions in which the definition has an annex that leaves them out; none otherwise.
    /// </summary>
    internal static IReadOnlyList<TaxReturnInternalCorrection> InternalCorrections(TaxReturnDefinition definition, IEnumerable<TaxReturnLine> lines, IReadContext reads)
    {
        var directions = definition.Annexes
            .Where(a => a.InternalPairs == TaxReturnInternalPairs.Omit && a.Grouping == TaxReturnAnnexGrouping.PerDocument)
            .Select(a => a.Direction)
            .ToHashSet();
        if (directions.Count == 0)
        {
            return [];
        }

        var company = reads.Context.Company;
        var pairs = new List<TaxReturnInternalCorrection>();
        var creditMemos = lines
            .Where(l => (l.DocumentKind == TaxDocumentKinds.SalesCreditMemo && directions.Contains(TaxDirection.Sales))
                || (l.DocumentKind == TaxDocumentKinds.PurchaseCreditMemo && directions.Contains(TaxDirection.Purchase)))
            .Select(l => new TaxDocumentRef(l.DocumentKind, l.DocumentNo))
            .Distinct();
        foreach (var memo in creditMemos)
        {
            var invoiceNo = memo.Kind == TaxDocumentKinds.SalesCreditMemo
                ? reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, memo.No)) is { InternalCorrection: true, CreditMemo.InvoiceNo: { } sales } ? sales : null
                : reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(company, memo.No)) is { InternalCorrection: true, CreditMemo.InvoiceNo: { } purchase } ? purchase : null;
            if (invoiceNo is not null)
            {
                var invoiceKind = memo.Kind == TaxDocumentKinds.SalesCreditMemo ? TaxDocumentKinds.SalesInvoice : TaxDocumentKinds.PurchaseInvoice;
                pairs.Add(new TaxReturnInternalCorrection(new TaxDocumentRef(invoiceKind, invoiceNo), memo));
            }
        }

        return pairs;
    }

    /// <summary>The treatment of a party whose lines recorded none, from the party-treatment slot.</summary>
    internal static Func<TaxReturnParty, PartyVatTreatment?> PartyTreatment(string country, IReadContext reads)
    {
        var company = reads.Context.Company;
        return party => reads.Provide(TaxSlots.PartyTreatment, new PartyTreatmentRequest(company, country, party.VatNumber, party.RegistrationNumber));
    }

    /// <summary>The file the definition's format writes, or the format's errors.</summary>
    internal static (TaxReturnFile? File, IReadOnlyList<TypedError> Errors) Write(Setup setup, TaxReturn taxReturn, IReadContext reads)
    {
        var format = reads.Provide(TaxReturnSlots.Format, new TaxReturnFormatRequest(setup.Definition.Format));
        if (format is null)
        {
            return (null, [new TypedError(
                TaxReturnErrors.FormatUnknown,
                $"The format {setup.Definition.Format} of the {setup.Definition.Code} return is not installed.",
                "returnCode",
                "format-installed")]);
        }

        var result = format.Write(new TaxReturnFormatInput(setup.Definition, taxReturn, setup.Filer));
        return result.Errors.Count > 0 || result.File is null
            ? (null, result.Errors.Count > 0 ? result.Errors : [new TypedError(TaxReturnErrors.FormatUnknown, $"The format {format.Code} wrote no file.", "returnCode", "format-installed")])
            : (result.File, []);
    }

    private static TypedError? Changed(string? expectedHash, TaxReturnFile file) =>
        string.IsNullOrWhiteSpace(expectedHash) || string.Equals(expectedHash.Trim(), file.Hash, StringComparison.Ordinal)
            ? null
            : new TypedError(
                TaxReturnErrors.ReturnChanged,
                $"The return's file changed since it was previewed (now {file.Hash}): something was posted into the period meanwhile.",
                "expectedHash",
                "filed-as-previewed",
                new SuggestedCommand(Name<FileTaxReturn>(), "Simulate the filing again, check the return and file the new file."));

    private static bool IsReturnCode(string? code) => code is not null && ReturnCodePattern().IsMatch(code);

    internal static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    [GeneratedRegex("^[A-Z0-9-]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReturnCodePattern();
}

/// <summary>
/// Adds <c>vat.amendment-due</c> to a posting whose document puts tax lines into a period that has a counting filing
/// (spec K20–K22, K28, K29): the posting is never refused for it (open question 1). Reading the period records it in
/// the posting's read set, so a filing that commits meanwhile reruns the posting (K30).
/// </summary>
/// <typeparam name="TCommand">The posting command.</typeparam>
internal sealed class AmendmentDueContributor<TCommand> : IContributor<TCommand>
    where TCommand : Command
{
    public Contribution Contribute(TCommand command, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        var documents = decision.Events
            .Select(e => (Document: TaxReturnLines.DocumentOf(e.Event), Lines: TaxReturnLines.From(e.Stream, e.Event)))
            .Where(d => d.Document is not null && d.Lines.Count > 0)
            .ToArray();
        if (documents.Length == 0)
        {
            return Contribution.None;
        }

        var company = reads.Context.Company;
        if (reads.Get<CompanyState>(FinanceStreams.Company(company)) is not { } state)
        {
            return Contribution.None;
        }

        var returns = TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(company, state.Country)));
        var treatment = TaxReturnHandlers.PartyTreatment(state.Country, reads);
        var events = new List<EmittedEvent>();
        foreach (var (document, lines) in documents)
        {
            foreach (var set in returns)
            {
                // Only where the version of the line's period selects it (spec vat-returns-web: a late domestic invoice
                // raises no EU sales list amendment; vat-returns-history decision 2: each period its own version).
                var starts = lines
                    .Select(l => (Line: l, Start: TaxReturnVersions.PeriodStartOf(set, l.TaxDate)))
                    .Where(x => x.Start >= set.FirstPeriod
                        && TaxReturnVersions.For(set.Versions, set.Code, x.Start) is { } version
                        && TaxReturnCalculator.Selects(version, x.Line, treatment))
                    .Select(x => x.Start)
                    .Distinct()
                    .Order();
                foreach (var start in starts)
                {
                    var stream = TaxReturnStreams.Period(company, set.Code, start);
                    if (reads.Get<TaxPeriodState>(stream) is { } period && TaxReturnFolds.Counting(period) is not null && !period.LateDocuments.Contains(document!))
                    {
                        events.Add(new EmittedEvent(stream, new TaxReturnAmendmentDue(set.Code, start, document!)));
                    }
                }
            }
        }

        return events.Count == 0 ? Contribution.None : new Contribution(events, [], []);
    }
}

/// <summary>
/// Adds <c>vat.amendment-due</c> to a mark or unmark of an internal correction (spec annex-internal-pairs decision 9):
/// when the invoice and the credit memo fall in one period of a return that has a per-document annex leaving marked
/// pairs out and a counting filing, the credit memo becomes a late document of that period. A pair that spans two
/// periods changes no annex, so it raises nothing. A command that wrote nothing adds nothing.
/// </summary>
/// <typeparam name="TCommand">The mark or unmark command.</typeparam>
internal sealed class InternalCorrectionAmendmentDueContributor<TCommand> : IContributor<TCommand>
    where TCommand : Command
{
    public Contribution Contribute(TCommand command, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        var marks = decision.Events
            .Select(e => e.Event switch
            {
                SalesInternalCorrectionMarked m => Sales(m.InvoiceNo, m.CreditMemoNo),
                SalesInternalCorrectionUnmarked u => Sales(u.InvoiceNo, u.CreditMemoNo),
                PurchaseInternalCorrectionMarked m => Purchase(m.InvoiceNo, m.CreditMemoNo),
                PurchaseInternalCorrectionUnmarked u => Purchase(u.InvoiceNo, u.CreditMemoNo),
                _ => null,
            })
            .OfType<Pair>()
            .ToArray();
        if (marks.Length == 0 || reads.Get<CompanyState>(FinanceStreams.Company(company)) is not { } state)
        {
            return Contribution.None;
        }

        var returns = TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(company, state.Country)));
        var treatment = TaxReturnHandlers.PartyTreatment(state.Country, reads);
        var events = new List<EmittedEvent>();
        foreach (var mark in marks)
        {
            var lines = Lines(mark, company, reads);
            if (lines.Count == 0)
            {
                continue;
            }

            foreach (var set in returns)
            {
                // A pair that spans two periods changes no annex; one period's version decides (vat-returns-history decision 2).
                var starts = lines.Select(l => TaxReturnVersions.PeriodStartOf(set, l.TaxDate)).Distinct().ToArray();
                if (starts.Length != 1 || starts[0] < set.FirstPeriod || TaxReturnVersions.For(set.Versions, set.Code, starts[0]) is not { } definition)
                {
                    continue;
                }

                // Only where an annex that leaves pairs out covers a line of the pair (review m3): an exempt sale or a
                // natural person's documents are on no such annex, so the mark changes nothing filed.
                if (!definition.Annexes.Any(a =>
                    a.InternalPairs == TaxReturnInternalPairs.Omit
                    && a.Grouping == TaxReturnAnnexGrouping.PerDocument
                    && a.Direction == mark.Direction
                    && lines.Any(l => TaxReturnCalculator.Covers(a, l, treatment))))
                {
                    continue;
                }

                var stream = TaxReturnStreams.Period(company, set.Code, starts[0]);
                if (reads.Get<TaxPeriodState>(stream) is { } period && TaxReturnFolds.Counting(period) is not null)
                {
                    events.Add(new EmittedEvent(stream, new TaxReturnAmendmentDue(set.Code, starts[0], mark.CreditMemo)));
                }
            }
        }

        return events.Count == 0 ? Contribution.None : new Contribution(events, [], []);
    }

    private static Pair Sales(string invoiceNo, string creditMemoNo) =>
        new(TaxDirection.Sales, new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, invoiceNo), new TaxDocumentRef(TaxDocumentKinds.SalesCreditMemo, creditMemoNo));

    private static Pair Purchase(string invoiceNo, string creditMemoNo) =>
        new(TaxDirection.Purchase, new TaxDocumentRef(TaxDocumentKinds.PurchaseInvoice, invoiceNo), new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, creditMemoNo));

    /// <summary>Every tax line of both documents of the pair, as posted.</summary>
    private static IReadOnlyList<TaxReturnLine> Lines(Pair pair, CompanyId company, IReadContext reads)
    {
        Event?[] posted = pair.Direction == TaxDirection.Sales
            ?
            [
                reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, pair.Invoice.No))?.Invoice,
                reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, pair.CreditMemo.No))?.CreditMemo,
            ]
            :
            [
                reads.Get<PurchaseInvoiceState>(PurchaseStreams.Invoice(company, pair.Invoice.No))?.Invoice,
                reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(company, pair.CreditMemo.No))?.CreditMemo,
            ];
        return [.. posted.OfType<Event>().SelectMany(e => TaxReturnLines.From(default, e))];
    }

    private sealed record Pair(TaxDirection Direction, TaxDocumentRef Invoice, TaxDocumentRef CreditMemo);
}

/// <summary>Answers <see cref="TaxReturnSlots.PeriodStatus"/> from the period's stream.</summary>
internal sealed class PeriodStatusProvider : IChainedProvider<TaxPeriodStatusRequest, TaxPeriodStatus>
{
    public TaxPeriodStatus Provide(TaxPeriodStatusRequest request, TaxPeriodStatus previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        // Only the status is used, so a late document listed meanwhile does not invalidate the read.
        return reads.Use<TaxPeriodState, TaxPeriodStatus?>(TaxReturnStreams.Period(request.Company, request.ReturnCode, request.PeriodStart), s => s?.Status) ?? previous;
    }
}
