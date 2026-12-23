using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking;

/// <summary>
/// An outside matcher proposes the match of one open bank entry (docs/specs/bank-entry-rules.md decision 7). Posts
/// nothing: a person or agent accepts it by running the pre-filled payment or link command.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The open bank entry.</param>
/// <param name="Kind">Record a payment received or made, or link a payment.</param>
/// <param name="PartyId">The customer (payment received) or vendor (payment made); none for a link.</param>
/// <param name="PaymentNo">The payment to link; none otherwise.</param>
/// <param name="Applications">The open items to apply, with amounts; none for a link or a payment on account.</param>
/// <param name="Source">Which system proposes: 1–50 letters, digits, dots, underscores or hyphens. A label only. Required
/// in the contract; the empty default exists only so the optional members before it can be left out.</param>
/// <param name="ExternalRef">That system's run or item id: 1–100 letters, digits or <c>. _ : / # -</c>; optional. A label only.</param>
[ContractName("bank-entry.propose")]
[Label("en", "Propose match")]
[Label("et", "Tee sobitamise ettepanek")]
[Hint("en", "Proposes how an open bank entry should be matched. It posts nothing; a person or agent accepts it by running the pre-filled payment or link command.")]
[Hint("et", "Pakub, kuidas avatud pangakanne sobitada. See ei kirjenda midagi; inimene või agent kinnitab ettepaneku, käivitades eeltäidetud makse- või sidumiskäsu.")]
public sealed record ProposeBankEntryMatch(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne"), Reference(BankReadNames.Entry)] Guid EntryId,
    [Label("en", "Proposal kind"), Label("et", "Ettepaneku liik")] BankProposalKind Kind,
    [Label("en", "Party"), Label("et", "Osapool")] Guid? PartyId = null,
    [Label("en", "Payment no."), Label("et", "Makse nr")] string? PaymentNo = null,
    [Label("en", "Applications"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication>? Applications = null,
    [Label("en", "Source system"), Label("et", "Lähtesüsteem"), RequiredInContract] string Source = "",
    [Label("en", "External reference"), Label("et", "Väline viide")] string? ExternalRef = null) : Command(CommandId);

/// <summary>An outside proposal replaced an entry's current proposal and cleared a rejection (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="Proposal">The proposal: rule <c>external</c>, with its source and external reference.</param>
/// <param name="ProposedBy">Who saved it, set by the system.</param>
[ContractName("bank.entry-proposed")]
[Label("en", "Match proposed")]
[Label("et", "Sobitamise ettepanek tehtud")]
public sealed record BankEntryProposed(Guid EntryId, BankEntryProposal Proposal, Actor ProposedBy) : Event;

/// <summary>
/// <c>bank-entry.propose</c> and the import's ask of <c>bank.entry-proposal</c> (docs/specs/bank-entry-rules.md). Pure.
/// </summary>
internal static class BankEntryProposing
{
    /// <summary>The most characters of <c>source</c>.</summary>
    public const int MaxSource = 50;

    /// <summary>The most characters of <c>externalRef</c>.</summary>
    public const int MaxExternalRef = 100;

    /// <summary>The rule's English title, for messages.</summary>
    public const string RuleTitle = "Bank match proposal";

    private static string Slot => BankSlots.EntryProposal.Name;

    /// <summary>
    /// The proposal of an open, non-duplicate entry being imported (*Model*, Effect at import): gathers the request, asks
    /// the rule, runs the state check and marks the bound provider. A failed state check is the refusal (decision 6),
    /// returned in <paramref name="refusal"/>; a refusal of the kernel's is thrown out of the handler.
    /// </summary>
    public static BankEntryProposal? AtImport(BankEntryImported entry, BankAccountState account, IReadContext reads, out TypedError? refusal)
    {
        refusal = null;
        var request = BankProposalFacts.Gather(entry, account, reads);
        var result = reads.Provide(BankSlots.EntryProposal, request);
        if (result?.Match is not { } match)
        {
            return null;
        }

        var provider = reads.Get<RuleBindingState>(RuleBindings.RecordOf(reads.Context.Company, Slot))?.Provider;
        var bound = provider is null || provider == RuleBindings.BuiltIn ? null : provider;
        if (BankProposalValidator.Check(entry, account, match, reads) is [var first, ..])
        {
            var name = bound ?? RuleBindings.BuiltIn;
            refusal = new TypedError(
                KernelErrorCodes.RuleResultInvalid,
                $"The company's rule {RuleTitle} ({Slot}) got an answer from {name} that is not valid: {first.Message} Choose another provider or the built-in rule.",
                rule: "rule-result-valid",
                suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(SetRuleBinding))!, $"Bind {Slot} to another provider or to {RuleBindings.BuiltIn}."),
                args: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["slot"] = Slot,
                    ["provider"] = name,
                    ["problem"] = first.Message,
                    ["statementId"] = entry.StatementId,
                    ["line"] = entry.Line.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
            return null;
        }

        return new BankEntryProposal(match.Kind, match.Rule, match.Party, match.PaymentNo, match.Applications ?? [], bound);
    }

    /// <summary><c>bank-entry.propose</c> (*Model*, steps 1–7).</summary>
    public static Decision Propose(ProposeBankEntryMatch c, IReadContext reads)
    {
        // 1. The company.
        if (BankRules.Company(reads) is not { } company)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        // 2. The outside text: id-shaped labels (decision 11).
        var errors = new List<TypedError>();
        if (!IsId(c.Source, MaxSource, allowMore: false))
        {
            errors.Add(new TypedError(
                BankErrors.ProposalSourceInvalid,
                $"The source is 1–{MaxSource} letters, digits, dots, underscores or hyphens.",
                "source",
                "source-shape",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = "50" }));
        }

        if (c.ExternalRef is not null && !IsId(c.ExternalRef, MaxExternalRef, allowMore: true))
        {
            errors.Add(new TypedError(
                BankErrors.ProposalExternalRefInvalid,
                $"The external reference is 1–{MaxExternalRef} letters, digits or the characters . _ : / # -.",
                "externalRef",
                "external-ref-shape",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = "100" }));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // 3. The entry.
        var stream = BankStreams.Entry(reads.Context.Company, c.EntryId);
        var state = reads.Get<BankEntryState>(stream);
        if (state is null)
        {
            return Decision.Refuse(BankPostingHandlers.EntryNotFound(c.EntryId));
        }

        if (state.Status != BankEntryStatus.Open)
        {
            return Decision.Refuse(BankPostingHandlers.EntryNotOpen(state, "entryId"));
        }

        // 4. The shape of the match (checks 1 and 3–6; the rule is always external).
        var entry = state.Entry;
        var party = c.PartyId is not { } id ? null
            : c.Kind == BankProposalKind.RecordMade ? PurchaseStreams.Party(id)
            : SalesStreams.Party(id);
        var match = new BankProposedMatch(c.Kind, BankProposalRules.Custom, party, c.PaymentNo, c.Applications ?? []);
        var decimals = BankRules.Decimals(entry.Currency, company, reads) ?? 2;
        var problems = BankProposalRules.Problems(entry.Amount, decimals, match).Where(p => p.Check != 2).ToArray();
        if (problems.Length > 0)
        {
            return Decision.Refuse([.. problems.Select(p => new TypedError(
                BankErrors.ProposalInvalid,
                "The proposal does not fit the entry: " + p.Text,
                p.Field,
                RuleOf(p.Check),
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["problem"] = p.Text }))]);
        }

        // 5. The state check, on the command's fields.
        var account = BankRules.Account(entry.BankAccount, reads);
        if (account is null)
        {
            return Decision.Refuse(BankRules.AccountNotFound(entry.BankAccount, "entryId"));
        }

        if (BankProposalValidator.Check(entry, account, match, reads) is { Count: > 0 } invalid)
        {
            return Decision.Refuse(invalid);
        }

        // 6. Idempotency (decision 9): the same match and source, or a rejected match again, decides nothing.
        var proposal = new BankEntryProposal(c.Kind, BankProposalRules.External, party, c.PaymentNo, c.Applications ?? [], null, c.Source, c.ExternalRef);
        if (BankEntries.ProposalOf(state) is { } current
            && SameMatch(current, proposal)
            && (state.ProposalRejected || string.Equals(current.Source, c.Source, StringComparison.Ordinal)))
        {
            return Decision.None;
        }

        // 7. The event.
        return Decision.Emit(stream, new BankEntryProposed(c.EntryId, proposal, reads.Context.Actor));
    }

    /// <summary>The same kind, party and payment, and the same applications in the same order (documents ordinal, amounts numeric).</summary>
    private static bool SameMatch(BankEntryProposal a, BankEntryProposal b) =>
        a.Kind == b.Kind
        && a.Party == b.Party
        && string.Equals(a.PaymentNo, b.PaymentNo, StringComparison.Ordinal)
        && a.Applications.Count == b.Applications.Count
        && a.Applications.Zip(b.Applications).All(p =>
            string.Equals(p.First.DocumentNo, p.Second.DocumentNo, StringComparison.Ordinal)
            && p.First.Amount == p.Second.Amount
            && p.First.WriteOffRemainder == p.Second.WriteOffRemainder);

    private static string RuleOf(int check) => check switch
    {
        1 => "kind-fits-direction",
        3 => "party-fits-kind",
        4 => "link-names-payment",
        5 => "applications-valid",
        _ => "applications-within-entry",
    };

    /// <summary>
    /// True for 1–<paramref name="max"/> characters of ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, and with
    /// <paramref name="allowMore"/> also <c>:</c>, <c>/</c> and <c>#</c>.
    /// </summary>
    private static bool IsId(string? text, int max, bool allowMore) =>
        text is { Length: > 0 } && text.Length <= max
        && text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' || (allowMore && ch is ':' or '/' or '#'));
}
