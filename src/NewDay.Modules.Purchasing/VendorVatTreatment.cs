using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Proposes a VAT treatment for a vendor (spec <c>docs/specs/vat-treatment-person-only.md</c>, decision 5). The
/// treatment in effect does not change: the proposal is pending until a person accepts it with
/// <c>vendor.accept-vat-treatment</c>, or anyone rejects it. This is how an agent, a plugin or a document-sourced
/// command (e.g. from an inbound e-invoice) asks for a treatment; a person may change it directly with
/// <c>vendor.update</c>. One proposal at a time.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="VatTreatment">The proposed treatment; required. <see cref="PartyVatTreatment.Eu"/> needs a VAT number on the vendor.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.propose-vat-treatment")]
[Label("en", "Propose VAT treatment")]
[Label("et", "Paku käibemaksukohtlemist")]
public sealed record ProposeVendorVatTreatment(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"), Hint("en", "Takes effect once a person accepts it."), Hint("et", "Jõustub, kui inimene selle kinnitab."), RequiredInContract] PartyVatTreatment? VatTreatment,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Accepts a vendor's pending VAT treatment proposal: it becomes the treatment in effect (spec
/// <c>vat-treatment-person-only.md</c>, decision 6). Only a person may accept, and only the version the person looked
/// at, so a proposal swapped in afterwards cannot ride on the acceptance.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ExpectedVersion">The vendor version the person looked at, with the proposal on it; required.</param>
[ContractName("vendor.accept-vat-treatment")]
[Label("en", "Accept VAT treatment")]
[Label("et", "Kinnita käibemaksukohtlemine")]
public sealed record AcceptVendorVatTreatment(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long ExpectedVersion) : Command(CommandId);

/// <summary>Rejects a vendor's pending VAT treatment proposal: it is dropped and the treatment in effect stays (decision 7).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ExpectedVersion">The version the caller looked at; when given and not the current one, the command is refused. Null skips the check.</param>
[ContractName("vendor.reject-vat-treatment")]
[Label("en", "Reject VAT treatment")]
[Label("et", "Lükka käibemaksukohtlemine tagasi")]
public sealed record RejectVendorVatTreatment(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Handlers of the vendor VAT treatment proposal commands (spec <c>vat-treatment-person-only.md</c>, decisions 5-7),
/// the twins of the customer ones; bank accounts are never touched (T67).
/// The proposal is <see cref="VendorState.PendingVatTreatment"/>; only a person's acceptance moves it to
/// <see cref="VendorState.VatTreatment"/>. The actor kind comes from the authenticated session, never the payload.
/// </summary>
internal static class VendorVatTreatmentHandlers
{
    public static Decision Propose(ProposeVendorVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = VendorHandlers.Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        VendorHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (c.VatTreatment is not { } treatment)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorVatTreatmentRequired,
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
        VendorHandlers.CheckVatTreatment(treatment, state.VatNumber, PurchaseRules.Name<UpdateVendor>(), errors);
        if (state.PendingVatTreatment is { } pending)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorVatTreatmentProposalPending,
                FormattableString.Invariant($"Vendor {state.VendorId:D} already has a VAT treatment proposal waiting for a person ({TaxCategoryDefaults.Code(pending)})."),
                "vendorId",
                "one-pending-proposal",
                new SuggestedCommand(PurchaseRules.Name<RejectVendorVatTreatment>(), "Reject the pending proposal first, or have a person accept it.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream, state with { PendingVatTreatment = treatment, Version = state.Version + 1 });
    }

    public static Decision Accept(AcceptVendorVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = VendorHandlers.Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        if (!VendorHandlers.IsPerson(reads))
        {
            // Acting on a person's behalf does not make an agent that person (decision 1).
            errors.Add(VendorHandlers.NeedsPerson(
                FormattableString.Invariant($"Only a signed-in person can accept the VAT treatment proposal of vendor {state.VendorId:D}; an agent, a plugin or the system cannot."),
                null,
                suggestPropose: false));
        }

        VendorHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingVatTreatment is not { } pending)
        {
            errors.Add(NothingPending(state.VendorId));
        }
        else
        {
            // Checked again: the vendor may have changed since the proposal (e.g. its VAT number was cleared).
            VendorHandlers.CheckVatTreatment(pending, state.VatNumber, PurchaseRules.Name<UpdateVendor>(), errors, onFields: false);
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(stream, state with { VatTreatment = state.PendingVatTreatment, PendingVatTreatment = null, Version = state.Version + 1 });
    }

    public static Decision Reject(RejectVendorVatTreatment c, IReadContext reads)
    {
        var (state, stream, refusal) = VendorHandlers.Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        VendorHandlers.CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingVatTreatment is null)
        {
            errors.Add(NothingPending(state.VendorId));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(stream, state with { PendingVatTreatment = null, Version = state.Version + 1 });
    }

    private static TypedError NothingPending(Guid vendorId) => new(
        PurchaseErrors.VendorNoPendingVatTreatment,
        $"Vendor {vendorId:D} has no VAT treatment proposal waiting for a person.",
        "vendorId",
        "proposal-pending");
}
