using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian pack's check of a party's VAT treatment against its VAT number (spec vat-from-item decision 15, T37):
/// an Estonian VAT number (<c>EE</c> and digits) makes the party domestic for Estonian VAT, so a customer or vendor whose
/// resulting treatment is <c>eu</c> and whose resulting VAT number starts with <c>EE</c> is refused. Only a command
/// that sets the treatment to <c>eu</c>, gives an <c>EE</c> number or restores such a version is refused, never an
/// unrelated change (a rename) of a party stored that way. A proposal of <c>eu</c> is checked against the party's VAT
/// number as an update would be, and an acceptance checks the pending treatment again with no field, since the party may
/// have changed since the proposal (spec vat-treatment-person-only decisions 5 and 6). The core knows no country (design
/// rule 8), so the rule lives here and runs only for a company the Estonian pack was applied to.
/// </summary>
public static class EstonianPartyVatNumbers
{
    /// <summary>
    /// An EU party with an Estonian VAT number. Raised for customers and vendors with a suggestion of their create,
    /// update or propose-treatment command, so the texts name neither.
    /// </summary>
    [Text("en", "A party with an Estonian VAT number is domestic, so it cannot have the EU VAT treatment.")]
    [Text("et", "Eesti KMKR numbriga osapool on kodumaine, seega ei saa tal olla EL-i käibemaksukohtlemist.")]
    [NextStep("en", "Choose the domestic VAT treatment, or add a VAT number from another member state.")]
    [NextStep("et", "Vali kodumaine käibemaksukohtlemine või lisa teise liikmesriigi KMKR number.")]
    public const string EuPartyEstonianVatNumber = "localization.ee.eu-party-estonian-vat-number";

    /// <summary>The rule of <see cref="EuPartyEstonianVatNumber"/>.</summary>
    public const string Rule = "eu-needs-foreign-vat-number";

    /// <summary>True when <paramref name="vatNumber"/> is an Estonian VAT number: it starts with <c>EE</c>, ignoring case and leading spaces.</summary>
    /// <param name="vatNumber">The VAT number, or null.</param>
    public static bool IsEstonian(string? vatNumber) =>
        vatNumber is not null && vatNumber.TrimStart().StartsWith("EE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Registers the validators of <c>customer.create/update/restore-version/propose-vat-treatment/accept-vat-treatment</c>
    /// and the same for vendors.
    /// </summary>
    /// <param name="builder">The module builder.</param>
    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .Validate(new CreateCustomerValidator())
        .Validate(new UpdateCustomerValidator())
        .Validate(new RestoreCustomerValidator())
        .Validate(new ProposeCustomerValidator())
        .Validate(new AcceptCustomerValidator())
        .Validate(new CreateVendorValidator())
        .Validate(new UpdateVendorValidator())
        .Validate(new RestoreVendorValidator())
        .Validate(new ProposeVendorValidator())
        .Validate(new AcceptVendorValidator());

    /// <summary>
    /// The refusal, on <paramref name="field"/>, for a party whose treatment after the command
    /// (<paramref name="treatmentAfter"/>) is EU and whose VAT number after it (<paramref name="vatNumberAfter"/>) is
    /// Estonian; none otherwise or when the Estonian pack is not applied. <paramref name="field"/> is null for an
    /// acceptance, which has no treatment or VAT number member.
    /// </summary>
    private static IEnumerable<TypedError> Check(
        PartyVatTreatment? treatmentAfter, string? vatNumberAfter, string? field, string kind, string command, IReadContext reads)
    {
        if (treatmentAfter != PartyVatTreatment.Eu || !IsEstonian(vatNumberAfter) || !PackApplied(reads))
        {
            return [];
        }

        return
        [
            new TypedError(
                EuPartyEstonianVatNumber,
                $"The {kind} has an Estonian VAT number ({vatNumberAfter!.Trim()}), which makes it domestic for Estonian VAT; the EU treatment would zero-rate or reverse-charge a supply that carries Estonian VAT.",
                field,
                Rule,
                new SuggestedCommand(command, $"Give the {kind} the domestic VAT treatment, or its VAT number in another member state."))
        ];
    }

    /// <summary>
    /// An update is checked only when it sets the treatment to EU (refused on <c>vatTreatment</c>) or gives an Estonian
    /// VAT number (on <c>vatNumber</c>); the party's resulting treatment and number decide.
    /// </summary>
    private static IEnumerable<TypedError> CheckUpdate(
        PartyVatTreatment? givenTreatment, Optional<string?>? givenVatNumber, PartyVatTreatment? storedTreatment, string? storedVatNumber, string kind, string command, IReadContext reads)
    {
        var setsEu = givenTreatment == PartyVatTreatment.Eu;
        var givesEstonianNumber = givenVatNumber is { } number && IsEstonian(number.Value);
        if (!setsEu && !givesEstonianNumber)
        {
            return [];
        }

        return Check(
            givenTreatment ?? storedTreatment,
            givenVatNumber is { } given ? given.Value : storedVatNumber,
            setsEu ? "vatTreatment" : "vatNumber",
            kind,
            command,
            reads);
    }

    /// <summary>
    /// True when a proposal of <paramref name="proposed"/> saves nothing: it is the pending one, or the treatment in effect
    /// with nothing pending (spec vat-treatment-person-only decision 5). Like a rename of a party stored that way, it is
    /// not refused.
    /// </summary>
    private static bool Unchanged(PartyVatTreatment? proposed, PartyVatTreatment? inEffect, PartyVatTreatment? pending) =>
        proposed is not null && (proposed == pending || (pending is null && proposed == inEffect));

    private static bool PackApplied(IReadContext reads) =>
        reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(reads.Context.Company, EstonianLocalizationModule.PackCode)) is not null;

    private static string Name<TCommand>()
        where TCommand : Command =>
        ContractNameAttribute.Of(typeof(TCommand)) ?? throw new InvalidOperationException($"{typeof(TCommand).Name} has no contract name.");

    private sealed class CreateCustomerValidator : ICommandValidator<CreateCustomer>
    {
        public IEnumerable<TypedError> Validate(CreateCustomer command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.VatTreatment, command.VatNumber, "vatTreatment", "customer", Name<CreateCustomer>(), reads);
        }
    }

    private sealed class UpdateCustomerValidator : ICommandValidator<UpdateCustomer>
    {
        public IEnumerable<TypedError> Validate(UpdateCustomer command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<CustomerState>(SalesStreams.Customer(reads.Context.Company, command.CustomerId)) is { } state
                ? CheckUpdate(command.VatTreatment, command.VatNumber, state.VatTreatment, state.VatNumber, "customer", Name<UpdateCustomer>(), reads)
                : []; // the handler refuses the unknown customer
        }
    }

    private sealed class RestoreCustomerValidator : ICommandValidator<RestoreCustomerVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreCustomerVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            var stream = SalesStreams.Customer(reads.Context.Company, command.CustomerId);
            return reads.Get<CustomerState>(stream) is { } state && command.Version >= 1 && command.Version <= state.Version
                && reads.GetVersion<CustomerState>(stream, command.Version) is { } old
                ? Check(old.VatTreatment, old.VatNumber, "version", "customer", Name<UpdateCustomer>(), reads)
                : []; // the handler refuses an unknown customer or version
        }
    }

    private sealed class ProposeCustomerValidator : ICommandValidator<ProposeCustomerVatTreatment>
    {
        public IEnumerable<TypedError> Validate(ProposeCustomerVatTreatment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<CustomerState>(SalesStreams.Customer(reads.Context.Company, command.CustomerId)) is { } state
                && !Unchanged(command.VatTreatment, state.VatTreatment, state.PendingVatTreatment)
                ? Check(command.VatTreatment, state.VatNumber, "vatTreatment", "customer", Name<ProposeCustomerVatTreatment>(), reads)
                : []; // the handler refuses the unknown customer; a proposal that saves nothing changes nothing
        }
    }

    private sealed class AcceptCustomerValidator : ICommandValidator<AcceptCustomerVatTreatment>
    {
        public IEnumerable<TypedError> Validate(AcceptCustomerVatTreatment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<CustomerState>(SalesStreams.Customer(reads.Context.Company, command.CustomerId)) is { } state
                ? Check(state.PendingVatTreatment, state.VatNumber, null, "customer", Name<UpdateCustomer>(), reads)
                : []; // the handler refuses the unknown customer
        }
    }

    private sealed class CreateVendorValidator : ICommandValidator<CreateVendor>
    {
        public IEnumerable<TypedError> Validate(CreateVendor command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.VatTreatment, command.VatNumber, "vatTreatment", "vendor", Name<CreateVendor>(), reads);
        }
    }

    private sealed class UpdateVendorValidator : ICommandValidator<UpdateVendor>
    {
        public IEnumerable<TypedError> Validate(UpdateVendor command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<VendorState>(PurchaseStreams.Vendor(reads.Context.Company, command.VendorId)) is { } state
                ? CheckUpdate(command.VatTreatment, command.VatNumber, state.VatTreatment, state.VatNumber, "vendor", Name<UpdateVendor>(), reads)
                : []; // the handler refuses the unknown vendor
        }
    }

    private sealed class RestoreVendorValidator : ICommandValidator<RestoreVendorVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreVendorVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            var stream = PurchaseStreams.Vendor(reads.Context.Company, command.VendorId);
            return reads.Get<VendorState>(stream) is { } state && command.Version >= 1 && command.Version <= state.Version
                && reads.GetVersion<VendorState>(stream, command.Version) is { } old
                ? Check(old.VatTreatment, old.VatNumber, "version", "vendor", Name<UpdateVendor>(), reads)
                : []; // the handler refuses an unknown vendor or version
        }
    }

    private sealed class ProposeVendorValidator : ICommandValidator<ProposeVendorVatTreatment>
    {
        public IEnumerable<TypedError> Validate(ProposeVendorVatTreatment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<VendorState>(PurchaseStreams.Vendor(reads.Context.Company, command.VendorId)) is { } state
                && !Unchanged(command.VatTreatment, state.VatTreatment, state.PendingVatTreatment)
                ? Check(command.VatTreatment, state.VatNumber, "vatTreatment", "vendor", Name<ProposeVendorVatTreatment>(), reads)
                : []; // the handler refuses the unknown vendor; a proposal that saves nothing changes nothing
        }
    }

    private sealed class AcceptVendorValidator : ICommandValidator<AcceptVendorVatTreatment>
    {
        public IEnumerable<TypedError> Validate(AcceptVendorVatTreatment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Get<VendorState>(PurchaseStreams.Vendor(reads.Context.Company, command.VendorId)) is { } state
                ? Check(state.PendingVatTreatment, state.VatNumber, null, "vendor", Name<UpdateVendor>(), reads)
                : []; // the handler refuses the unknown vendor
        }
    }
}
