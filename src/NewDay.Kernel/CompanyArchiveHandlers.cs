namespace NewDay.Kernel;

/// <summary>
/// The kernel's handlers of archiving a company (spec <c>docs/specs/company-archive.md</c> §1): pure functions of the
/// command and the read context. Both act on the company of the context; repeating either saves nothing; the generic
/// restore of the record is refused. Only a person signed in now unarchives (decision 9): the plan runner refuses anyone
/// else before the handler runs (<see cref="RequiresSignedInPersonAttribute"/>, #859).
/// </summary>
internal static class CompanyArchiveHandlers
{
    /// <summary>Archives the company, unless its policy lets no person unarchive it again (erratum #994).</summary>
    public static Decision Archive(ArchiveCompany c, IReadContext reads)
    {
        var decision = Change(reads, archived: true);
        if (decision.Records.Count == 0)
        {
            return decision;
        }

        var rules = reads.Get<PolicyState>(Policies.Record(reads.Context.Company))?.Rules ?? [];
        var (nobody, notEverybody) = UnarchiveRules.Of(rules);
        if (notEverybody is not null && !SecondPerson.IsRequired(reads, reads.Context.Company))
        {
            // Spec second-person-setting decision 11: whoever asks may then approve the unarchiving too.
            (nobody, notEverybody) = UnarchiveRules.Of(rules, secondPersonRequired: false);
        }

        return nobody is not null ? Decision.Refuse(CompanyArchive.NobodyCanUnarchiveError(nobody.Code))
            : notEverybody is not null ? decision.AndWarn(new TypedError(
                CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy,
                $"The policy rule {notEverybody.Code} limits who can unarchive this company, or asks for a second person. The policy cannot be changed while the company is archived.",
                rule: "somebody-can-unarchive",
                args: ErrorArgs.Of(("policyRule", notEverybody.Code))))
            : decision;
    }

    public static Decision Unarchive(UnarchiveCompany c, IReadContext reads) => Change(reads, archived: false);

    /// <summary>Refuses <c>record.restore-version</c> of an archive record: it would bypass the person-only rule (CA12, decision 14).</summary>
    public static Decision RefuseRestore() => Decision.Refuse(new TypedError(
        CompanyArchiveErrorCodes.RestoreNotSupported,
        "A company's archive is not set back to an earlier version; archive the company (company.archive) or unarchive it (company.unarchive) instead.",
        "record",
        "archive-changes-by-command",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(ArchiveCompany))!, "Archive or unarchive the company with its own commands.")));

    private static Decision Change(IReadContext reads, bool archived)
    {
        var company = reads.Context.Company;
        if (company.Value == Guid.Empty)
        {
            // CA7: in-process with no company; over REST and MCP the access check answers first.
            return Decision.Refuse(new TypedError(
                AccessErrorCodes.CompanyRequired,
                "Archiving acts on one company; send the command in the company to archive or unarchive.",
                "companyId",
                "company-required"));
        }

        // The record of the context's own tenant and company, never one named in a payload (decision 6, CA11).
        var record = CompanyArchive.RecordOf(company);
        var current = reads.Get<CompanyArchiveState>(record)?.Archived ?? false;
        return current == archived ? Decision.None : Decision.Save(record, new CompanyArchiveState(archived));
    }
}
