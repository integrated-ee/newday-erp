using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>What the CRM module says about a contact as a data subject (spec personal-data decision 1): a person contact is a natural person.</summary>
internal sealed class ContactPersonalData : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
{
    public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads) =>
        request.Kind == "contact" && reads.Get<ContactState>(CrmStreams.Contact(reads.Context.Company, request.Id)) is { } contact
            ? new PersonalDataSubjectFacts(previous?.NaturalPerson == true || contact.Kind == ContactKind.Person, previous?.Linked ?? [])
            : previous;
}
