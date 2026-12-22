using NewDay.Kernel;

namespace NewDay.Kernel.Tests.Toy;

// The toy module of docs/specs/global-search.md (#122): two record types and their search sources. toy-part has a code,
// a name and two sealed members (the owner's name, which is a search term, and a postal code, which is not); toy-secret
// has the same card shape and nothing sealed. Shared as source by the kernel, sales, contract and architecture tests.

/// <summary>A part as a command brings it.</summary>
public sealed record SearchPartInput(
    Guid PartId,
    string Code,
    string Name,
    [PersonalData(SearchToyModule.OwnerKind, nameof(PartId))] string? OwnerName = null,
    [PersonalData(SearchToyModule.OwnerKind, nameof(PartId))] string? PostalCode = null);

/// <summary>A part's state; <c>PartId</c> is the subject the sealed members belong to.</summary>
public sealed record SearchPart(
    Guid PartId,
    string Code,
    string Name,
    [PersonalData(SearchToyModule.OwnerKind, nameof(PartId))] string? OwnerName,
    [PersonalData(SearchToyModule.OwnerKind, nameof(PartId))] string? PostalCode);

public sealed record SearchSecretInput(string Code, string Name);

public sealed record SearchSecret(string Code, string Name);

public sealed record SearchPartView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name);

public sealed record SearchSecretView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name);

[ContractName("search-toy.save-parts")]
[Label("en", "Save parts"), Label("et", "Salvesta osad")]
public sealed record SaveSearchParts(Guid CommandId, [Label("en", "Parts"), Label("et", "Osad")] IReadOnlyList<SearchPartInput> Parts) : Command(CommandId);

[ContractName("search-toy.save-secrets")]
[Label("en", "Save secrets"), Label("et", "Salvesta saladused")]
public sealed record SaveSearchSecrets(Guid CommandId, [Label("en", "Secrets"), Label("et", "Saladused")] IReadOnlyList<SearchSecretInput> Secrets) : Command(CommandId);

/// <summary>Always refused: the step that makes a plan fail (GS51).</summary>
[ContractName("search-toy.refuse")]
[Label("en", "Refuse"), Label("et", "Keeldu")]
public sealed record RefuseSearchToy(Guid CommandId) : Command(CommandId);

/// <summary>The toy record types; the parameters vary the source of <c>toy-part</c>.</summary>
/// <param name="version">The version of the toy-part source.</param>
/// <param name="card">Its card; null for the spec's (<see cref="PartCard"/>).</param>
/// <param name="exact">Its own exact read; null for none.</param>
/// <param name="numberTitle">Whether its title is a document number.</param>
/// <param name="withSearch">False registers the record types without search sources (a version before the feature).</param>
/// <param name="personalTerms">Whether the toy-part source declares that its card returns personal terms.</param>
public sealed class SearchToyModule(
    int version = 1,
    Func<StreamId, SearchPart, SearchCard?>? card = null,
    Func<ReadScope, string, CancellationToken, Task<IReadOnlyList<StreamId>>>? exact = null,
    bool numberTitle = false,
    bool withSearch = true,
    bool personalTerms = true) : IModule
{
    public const string PartEntity = "toy-part";

    public const string PartCategory = "toy.part";

    public const string SecretEntity = "toy-secret";

    public const string SecretCategory = "toy.secret";

    public const string OwnerKind = "toy-owner";

    public const string Refused = "search-toy.refused";

    public string Name => "search-toy";

    public static StreamId Part(CompanyId company, string code) =>
        StreamId.For(PartCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(code));

    public static StreamId Secret(CompanyId company, string code) =>
        StreamId.For(SecretCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(code));

    /// <summary>The spec's card: title the code, detail the name; terms the code, the name and the owner's name (personal).</summary>
    public static SearchCard? PartCard(StreamId stream, SearchPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        List<SearchTerm> terms = [new(part.Code, SearchTermKind.Code), new(part.Name, SearchTermKind.Name)];
        if (part.OwnerName is { } owner)
        {
            terms.Add(new SearchTerm(owner, SearchTermKind.Name, Personal: true));
        }

        return new SearchCard(part.Code, part.Name, terms);
    }

    /// <summary>A card without a personal term, though the state has sealed members.</summary>
    public static SearchCard? OpenPartCard(StreamId stream, SearchPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return new SearchCard(part.Code, part.Name, [new(part.Code, SearchTermKind.Code), new(part.Name, SearchTermKind.Name)]);
    }

    /// <summary>GS8's wrong card: the sealed owner's name is declared not personal.</summary>
    public static SearchCard? CardWithSealedTermDeclaredOpen(StreamId stream, SearchPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return new SearchCard(
            part.Code,
            part.Name,
            [new(part.Code, SearchTermKind.Code), new(part.Name, SearchTermKind.Name), new(part.OwnerName ?? "", SearchTermKind.Name, Personal: false)]);
    }

    public static SearchCard? SecretCard(StreamId stream, SearchSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return new SearchCard(secret.Code, secret.Name, [new(secret.Code, SearchTermKind.Code), new(secret.Name, SearchTermKind.Name)]);
    }

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Record<SearchPart>(PartCategory)
            .Record<SearchSecret>(SecretCategory)
            .Handle<SaveSearchParts>((c, reads) => c.Parts.Aggregate(
                Decision.None,
                (decision, p) => decision.AndSave(Part(reads.Context.Company, p.Code), new SearchPart(p.PartId, p.Code, p.Name, p.OwnerName, p.PostalCode))))
            .Handle<SaveSearchSecrets>((c, reads) => c.Secrets.Aggregate(
                Decision.None,
                (decision, s) => decision.AndSave(Secret(reads.Context.Company, s.Code), new SearchSecret(s.Code, s.Name))))
            .Handle<RefuseSearchToy>((_, _) => Decision.Refuse(new TypedError(Refused, "This step is always refused.", null, "always-refused")))
            .RecordRead(RecordReadDefinition.For<SearchPartView>(PartEntity, PartCategory, ReadPartAsync) with { TitleField = "code" })
            .RecordRead(RecordReadDefinition.For<SearchSecretView>(SecretEntity, SecretCategory, ReadSecretAsync) with { TitleField = "code" });
        if (withSearch)
        {
            builder
                .Search(SearchDefinition.For(PartEntity, PartCategory, version, card ?? PartCard) with { Exact = exact, NumberTitle = numberTitle, PersonalTerms = personalTerms })
                .Search(SearchDefinition.For<SearchSecret>(SecretEntity, SecretCategory, 1, SecretCard));
        }
    }

    private static async Task<RecordSnapshot?> ReadPartAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = Part(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: SearchPart part } row
            ? new RecordSnapshot(stream, row.Version, new SearchPartView(part.Code, part.Name))
            : null;
    }

    private static async Task<RecordSnapshot?> ReadSecretAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = Secret(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: SearchSecret secret } row
            ? new RecordSnapshot(stream, row.Version, new SearchSecretView(secret.Code, secret.Name))
            : null;
    }
}
