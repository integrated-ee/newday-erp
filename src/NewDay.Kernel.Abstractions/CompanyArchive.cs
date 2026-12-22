namespace NewDay.Kernel;

// Archiving a company (spec docs/specs/company-archive.md, #699): the archive record, its two commands, the gate's
// refusal and the helpers the work the system starts on its own uses to leave an archived company out.

/// <summary>
/// Marks a kernel command that the kernel accepts in an archived company (spec company-archive, decision 4): the two
/// archive commands and the two personal-data commands a person sends. Only kernel commands may carry it (CA26).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AllowedInArchivedCompanyAttribute : Attribute
{
    /// <summary>True when <paramref name="commandType"/> itself carries the attribute.</summary>
    /// <param name="commandType">A command type.</param>
    public static bool IsOn(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return IsDefined(commandType, typeof(AllowedInArchivedCompanyAttribute), inherit: false);
    }
}

/// <summary>The state of a company's archive record (<see cref="CompanyArchive.RecordOf"/>).</summary>
/// <param name="Archived">True while the company is archived.</param>
public sealed record CompanyArchiveState(bool Archived);

/// <summary>
/// Archives the company of the command context: it leaves the company list and accepts no further commands from
/// people, agents and plugins until it is unarchived. Nothing is deleted. Archiving an archived company saves nothing.
/// Its reversal is <see cref="UnarchiveCompany"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("company.archive")]
[RequiresReason]
[AllowedInArchivedCompany]
[Label("en", "Archive company"), Label("et", "Arhiveeri ettevõte")]
[Keywords("en", "archive", "hide", "hide company", "close company")]
[Keywords("et", "arhiveeri", "peida", "peida ettevõte", "sulge ettevõte")]
[Hint("en", "Archives the company you are in, whose name is in the top bar: it leaves the company list and nothing in it can be changed until it is unarchived. Nothing is deleted.")]
[Hint("et", "Arhiveerib ettevõtte, milles oled (selle nimi on ülaribal): see kaob ettevõtete loendist ja selles ei saa midagi muuta, kuni see arhiivist taastatakse. Midagi ei kustutata.")]
public sealed record ArchiveCompany(Guid CommandId) : Command(CommandId);

/// <summary>
/// Unarchives the company of the command context. Only a person signed in now may (decision 9; the kernel refuses anyone
/// else, #859). Unarchiving a company that is not archived saves nothing. Its reversal is <see cref="ArchiveCompany"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("company.unarchive")]
[RequiresReason]
[RequiresSignedInPerson(CompanyArchiveErrorCodes.UnarchiveNeedsPerson, "person-required")]
[AllowedInArchivedCompany]
[Label("en", "Unarchive company"), Label("et", "Taasta ettevõte arhiivist")]
[Keywords("en", "unarchive", "restore company", "show company")]
[Keywords("et", "taasta arhiivist", "arhiivist", "näita ettevõtet")]
[Hint("en", "Brings the company you are in, whose name is in the top bar, back from the archive: it is listed again and can be changed again.")]
[Hint("et", "Taastab ettevõtte, milles oled (selle nimi on ülaribal), arhiivist: see on jälle loendis ja selles saab jälle muudatusi teha.")]
public sealed record UnarchiveCompany(Guid CommandId) : Command(CommandId);

/// <summary>
/// A company's archive as data (spec company-archive, Model): one kernel-owned versioned record per company, read
/// through the read context as a value read. No record means not archived.
/// </summary>
public static class CompanyArchive
{
    /// <summary>The record category of the archive records.</summary>
    public const string Category = "company-archive";

    /// <summary>The rows of the archive records read per page.</summary>
    private const int PageSize = 500;

    /// <summary>The archive record of <paramref name="company"/>: <c>company-archive/{company:D}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId RecordOf(CompanyId company) => StreamId.For(Category, company.Value);

    /// <summary>Whether <paramref name="company"/> is archived; records a value read of <see cref="RecordOf"/>.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    public static bool IsArchived(IReadContext reads, CompanyId company)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Use<CompanyArchiveState, bool>(RecordOf(company), state => state?.Archived ?? false);
    }

    /// <summary>
    /// The refusal of a command in an archived company (<see cref="CompanyArchiveErrorCodes.Archived"/>): no field, rule
    /// <c>company-not-archived</c>, arg <c>command</c>, suggesting <c>company.unarchive</c>.
    /// </summary>
    /// <param name="command">The refused command's contract name.</param>
    public static TypedError ArchivedError(string command) => new(
        CompanyArchiveErrorCodes.Archived,
        $"This company is archived: {command} cannot change anything in it.",
        null,
        "company-not-archived",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(UnarchiveCompany))!, "A person with the company setup role can unarchive the company."),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = command });

    /// <summary>The refusal of archiving a company that no person could unarchive (<see cref="CompanyArchiveErrorCodes.NobodyCanUnarchive"/>).</summary>
    /// <param name="policyRule">The code of the policy rule that lets nobody.</param>
    public static TypedError NobodyCanUnarchiveError(string policyRule) => new(
        CompanyArchiveErrorCodes.NobodyCanUnarchive,
        $"By the policy rule {policyRule} no person can unarchive this company, so it cannot be archived.",
        null,
        "somebody-can-unarchive",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdatePolicy))!, "Let a person unarchive the company, then archive it; the policy cannot be changed while the company is archived."),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["policyRule"] = policyRule });

    /// <summary>The warning that not everybody with the right can unarchive the company alone (<see cref="CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy"/>).</summary>
    /// <param name="policyRule">The code of the policy rule that limits it.</param>
    public static TypedError UnarchiveDependsWarning(string policyRule) => new(
        CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy,
        $"The policy rule {policyRule} limits who can unarchive this company, or asks for a second person. The policy cannot be changed while the company is archived.",
        null,
        "somebody-can-unarchive",
        args: new Dictionary<string, string>(StringComparer.Ordinal) { ["policyRule"] = policyRule });

    /// <summary>
    /// The archived companies of <paramref name="tenant"/>, read from the committed archive records page by page. For
    /// the work the system starts on its own (spec company-archive section 5), which leaves these companies out; a
    /// handler reads <see cref="IsArchived"/> instead.
    /// </summary>
    /// <param name="states">The committed state.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlySet<CompanyId>> ArchivedAsync(IStateStore states, TenantId tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(states);
        var archived = new HashSet<CompanyId>();
        string? after = null;
        while (true)
        {
            var page = await states.ListStatesAsync(tenant, Category, string.Empty, after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.State is CompanyArchiveState { Archived: true } && Guid.TryParse(row.Stream.Key, out var id))
                {
                    archived.Add(new CompanyId(id));
                }
            }

            if (page.Count < PageSize)
            {
                return archived;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// The companies a pass the system starts on its own works in (spec company-archive section 5): <paramref name="items"/>
    /// without those whose company is archived, in their order.
    /// </summary>
    /// <typeparam name="T">The item: a company, or something of one.</typeparam>
    /// <param name="states">The committed state.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="items">The items the pass found.</param>
    /// <param name="companyOf">The company of an item.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<T>> LeaveArchivedOutAsync<T>(
        IStateStore states, TenantId tenant, IEnumerable<T> items, Func<T, CompanyId> companyOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(companyOf);
        var all = items.ToArray();
        if (all.Length == 0)
        {
            return all;
        }

        var archived = await ArchivedAsync(states, tenant, cancellationToken).ConfigureAwait(false);
        return archived.Count == 0 ? all : [.. all.Where(item => !archived.Contains(companyOf(item)))];
    }

    /// <summary>Whether <paramref name="company"/> is archived, read from the committed record (outside a handler).</summary>
    /// <param name="states">The committed state.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<bool> IsArchivedAsync(IStateStore states, TenantId tenant, CompanyId company, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(states);
        return (await states.GetStateAsync(tenant, RecordOf(company), cancellationToken).ConfigureAwait(false))?.State is CompanyArchiveState { Archived: true };
    }
}

/// <summary>Stable error codes of archiving a company. Never rename a shipped code.</summary>
public static class CompanyArchiveErrorCodes
{
    /// <summary>
    /// The command names an archived company. No field; rule <c>company-not-archived</c>; arg <c>command</c>; suggests
    /// <c>company.unarchive</c>. HTTP 422.
    /// </summary>
    [Text("en", "This company is archived: {command:command} cannot change anything in it.")]
    [Text("et", "See ettevõte on arhiveeritud: {command:command} ei saa selles midagi muuta.")]
    [NextStep("en", "A person with the company setup role can unarchive the company.")]
    [NextStep("et", "Ettevõtte seadistamise rolliga inimene saab ettevõtte arhiivist taastada.")]
    public const string Archived = "company.archived";

    /// <summary>
    /// Someone other than a person signed in now unarchives a company: the kernel's refusal of <c>company.unarchive</c>
    /// (<see cref="RequiresSignedInPersonAttribute"/>, #859). No field; rule <c>person-required</c>; no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can unarchive a company.")]
    [Text("et", "Ettevõtet saab arhiivist taastada ainult sisse loginud inimene.")]
    [NextStep("en", "Ask a person with the company setup role to do it.")]
    [NextStep("et", "Palu seda teha ettevõtte seadistamise rolliga inimesel.")]
    public const string UnarchiveNeedsPerson = "company.unarchive-needs-person";

    /// <summary>The archive record is not set back with <c>record.restore-version</c>. Field <c>record</c>; suggests <c>company.archive</c>.</summary>
    [Text("en", "A company's archive is not set back to an earlier version; archive or unarchive the company instead.")]
    [Text("et", "Ettevõtte arhiveerimist ei taastata varasemast versioonist; arhiveeri ettevõte või taasta see hoopis arhiivist.")]
    [NextStep("en", "Archive or unarchive the company.")]
    [NextStep("et", "Arhiveeri ettevõte või taasta see arhiivist.")]
    public const string RestoreNotSupported = "company.archive-restore-not-supported";

    /// <summary>
    /// The company's policy lets no person unarchive it, so it is not archived (#994). No field; rule
    /// <c>somebody-can-unarchive</c>; arg <c>policyRule</c>, the rule's code; suggests <c>policy.update</c>.
    /// </summary>
    [Text("en", "By the policy rule {policyRule} nobody could unarchive this company, so it cannot be archived.")]
    [Text("et", "Poliitika reegli {policyRule} järgi ei saaks keegi seda ettevõtet arhiivist taastada, seega ei saa seda arhiveerida.")]
    [NextStep("en", "Change the policy so that a person can unarchive the company, then archive it.")]
    [NextStep("et", "Muuda poliitikat nii, et inimene saab ettevõtte arhiivist taastada, ja arhiveeri see siis.")]
    public const string NobodyCanUnarchive = "company.nobody-can-unarchive";

    /// <summary>
    /// A warning of <c>company.archive</c>: the policy asks for a second person to unarchive the company, or lets only some
    /// (#994). No field; rule <c>somebody-can-unarchive</c>; arg <c>policyRule</c>, the rule's code.
    /// </summary>
    [Text("en", "The policy rule {policyRule} limits who can unarchive this company, or asks for a second person. The policy cannot be changed while the company is archived.")]
    [Text("et", "Poliitika reegel {policyRule} piirab, kes saab selle ettevõtte arhiivist taastada, või nõuab teist inimest. Arhiveeritud ettevõtte poliitikat ei saa muuta.")]
    [NextStep("en", "Check that the people it needs have the company setup role.")]
    [NextStep("et", "Kontrolli, et vajalikel inimestel on ettevõtte seadistamise roll.")]
    public const string UnarchiveDependsOnPolicy = "company.unarchive-depends-on-policy";
}
