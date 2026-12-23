using NewDay.Kernel;

namespace NewDay.Modules.Sales;

/// <summary>
/// What the sales module says about a customer as a data subject (spec personal-data decision 1): a natural person when
/// marked so, or, unmarked, when it has neither a registration number nor a VAT number. Customers are per company, so
/// the customer is looked up in the company the command runs in.
/// </summary>
internal sealed class CustomerPersonalData : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
{
    public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads) =>
        request.Kind == SalesStreams.CustomerPartyKind && reads.Get<CustomerState>(SalesStreams.Customer(reads.Context.Company, request.Id)) is { } customer
            ? new PersonalDataSubjectFacts(
                previous?.NaturalPerson == true || (customer.NaturalPerson ?? (customer.RegistrationNumber is null && customer.VatNumber is null)),
                previous?.Linked ?? [])
            : previous;
}
