using NewDay.Kernel;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// What the purchasing module says about a vendor as a data subject (spec personal-data decision 1): a natural person
/// when marked so, or, unmarked, when it has neither a registration number nor a VAT number (a sole trader with a
/// registry code is marked). Vendors are per company: the vendor is looked up in the command's company.
/// </summary>
internal sealed class VendorPersonalData : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
{
    public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads) =>
        request.Kind == PurchaseStreams.VendorPartyKind && reads.Get<VendorState>(PurchaseStreams.Vendor(reads.Context.Company, request.Id)) is { } vendor
            ? new PersonalDataSubjectFacts(
                previous?.NaturalPerson == true || (vendor.NaturalPerson ?? (vendor.RegistrationNumber is null && vendor.VatNumber is null)),
                previous?.Linked ?? [])
            : previous;
}
