using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// What the projects module says about a resource as a data subject (spec personal-data decision 1): a resource whose
/// time is recorded is a person.
/// </summary>
internal sealed class ResourcePersonalData : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
{
    public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads) =>
        request.Kind == "resource" && reads.Get<ResourceState>(ProjectStreams.Resource(reads.Context.Company, request.Id)) is not null
            ? new PersonalDataSubjectFacts(true, previous?.Linked ?? [])
            : previous;
}
