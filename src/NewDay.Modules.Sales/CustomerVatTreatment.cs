using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Proposes a VAT treatment for a customer (spec <c>docs/specs/vat-treatment-person-only.md</c>, decision 5). The
/// treatment in effect does not change: the proposal is pending until a person accepts it with
/// <c>customer.accept-vat-treatment</c>, or anyone rejects it. This is how an agent, a plugin or a document-sourced
/// command asks for a treatment; a person may change it directly with <c>customer.update</c>. One proposal at a time.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="VatTreatment">The proposed treatment; required. <see cref="PartyVatTreatment.Eu"/> needs a VAT number on the customer.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("customer.propose-vat-treatment")]
[Label("en", "Propose VAT treatment")]
[Label("et", "Paku käibemaksukohtlemist")]
public sealed record ProposeCustomerVatTreatment(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Takes effect once a person accepts it."), Hint("et", "Jõustub, kui inimene selle kinnitab."), RequiredInContract] PartyVatTreatment? VatTreatment,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Accepts a customer's pending VAT treatment proposal: it becomes the treatment in effect (spec
/// <c>vat-treatment-person-only.md</c>, decision 6). Only a person may accept, and only the version the person looked
/// at, so a proposal swapped in afterwards cannot ride on the acceptance.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="ExpectedVersion">The customer version the person looked at, with the proposal on it; required.</param>
[ContractName("customer.accept-vat-treatment")]
[Label("en", "Accept VAT treatment")]
[Label("et", "Kinnita käibemaksukohtlemine")]
public sealed record AcceptCustomerVatTreatment(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long ExpectedVersion) : Command(CommandId);

/// <summary>Rejects a customer's pending VAT treatment proposal: it is dropped and the treatment in effect stays (decision 7).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("customer.reject-vat-treatment")]
[Label("en", "Reject VAT treatment")]
[Label("et", "Lükka käibemaksukohtlemine tagasi")]
public sealed record RejectCustomerVatTreatment(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Handlers of the customer VAT treatment proposal commands (spec <c>vat-treatment-person-only.md</c>, decisions 5-7).
/// The proposal is <see cref="CustomerState.PendingVatTreatment"/>; only a person's acceptance moves it to
/// <see cref="CustomerState.VatTreatment"/>. The actor kind comes from the authenticated session, never the payload.
/// </summary>
internal static class CustomerVatTreatmentHandlers
{
    public static Decision Propose(ProposeCustomerVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.CustomerId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CustomerHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (c.VatTreatment is not { } treatment)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerVatTreatmentRequired,
                "A proposal names the VAT treatment: domestic, eu or non-eu.",
                "vatTreatment",
                "vat-treatment-required"));
            return Decision.Refuse(errors);
        }

        // The same as the pending proposal, or as the treatment in effect with nothing pending, changes nothing: it is
        // accepted and saves nothing, unchecked, as a localization's validator leaves it too.
        var unchanged = state.PendingVatTreatment == treatment || (state.PendingVatTreatment is null && state.VatTreatment == treatment);
        if (unchanged)
        {
            return errors.Count > 0 ? Decision.Refuse(errors) : Decision.None;
        }

        // Checked as an update to that treatment would be, so a proposal that could never be accepted is refused now.
        CustomerHandlers.CheckVatTreatment(treatment, state.VatNumber, SalesRules.Name<UpdateCustomer>(), errors);
        if (state.PendingVatTreatment is { } pending)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerVatTreatmentProposalPending,
                FormattableString.Invariant($"Customer {state.CustomerId:D} already has a VAT treatment proposal waiting for a person ({TaxCategoryDefaults.Code(pending)})."),
                "customerId",
                "one-pending-proposal",
                new SuggestedCommand(SalesRules.Name<RejectCustomerVatTreatment>(), "Reject the pending proposal first, or have a person accept it.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream, state with { PendingVatTreatment = treatment, Version = state.Version + 1 });
    }

    public static Decision Accept(AcceptCustomerVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.CustomerId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        if (!CustomerHandlers.IsPerson(reads))
        {
            // Acting on a person's behalf does not make an agent that person (decision 1).
            errors.Add(CustomerHandlers.NeedsPerson(
                FormattableString.Invariant($"Only a signed-in person can accept the VAT treatment proposal of customer {state.CustomerId:D}; an agent, a plugin or the system cannot."),
                null,
                suggestPropose: false));
        }

        CustomerHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingVatTreatment is not { } pending)
        {
            errors.Add(NothingPending(state.CustomerId));
        }
        else
        {
            // Checked again: the customer may have changed since the proposal (e.g. its VAT number was cleared).
            CustomerHandlers.CheckVatTreatment(pending, state.VatNumber, SalesRules.Name<UpdateCustomer>(), errors, onFields: false);
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(stream, state with { VatTreatment = state.PendingVatTreatment, PendingVatTreatment = null, Version = state.Version + 1 });
    }

    public static Decision Reject(RejectCustomerVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.CustomerId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CustomerHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingVatTreatment is null)
        {
            errors.Add(NothingPending(state.CustomerId));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(stream, state with { PendingVatTreatment = null, Version = state.Version + 1 });
    }

    /// <summary>The customer's current state and record, or the refusal when the company or the customer does not exist.</summary>
    private static (CustomerState? State, StreamId Stream, Decision? Refusal) Current(Guid customerId, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return (null, default, Decision.Refuse(SalesRules.CompanyNotFound()));
        }

        var stream = SalesStreams.Customer(reads.Context.Company, customerId);
        var state = reads.Get<CustomerState>(stream);
        return state is null
            ? (null, stream, Decision.Refuse(SalesRules.CustomerNotFound(customerId, "customerId")))
            : (state, stream, null);
    }

    private static TypedError NothingPending(Guid customerId) => new(
        SalesErrors.CustomerNoPendingVatTreatment,
        $"Customer {customerId:D} has no VAT treatment proposal waiting for a person.",
        "customerId",
        "proposal-pending");
}
