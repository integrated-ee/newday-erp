namespace NewDay.Kernel;

/// <summary>
/// The kernel's handlers of archiving a company (spec <c>docs/specs/company-archive.md</c> §1): pure functions of the
/// command and the read context. Both act on the company of the context; repeating either saves nothing; only a person
/// unarchives; the generic restore of the record is refused.
/// </summary>
internal static class CompanyArchiveHandlers
{
    public static Decision Archive(ArchiveCompany c, IReadContext reads) => Change(reads, archived: true);

    public static Decision Unarchive(UnarchiveCompany c, IReadContext reads)
    {
        // Decision 9: an agent (also one acting for a person), a plugin or the system never reopens a company.
        return reads.Context.Actor.Kind == ActorKind.Person
            ? Change(reads, archived: false)
            : Decision.Refuse(new TypedError(
                CompanyArchiveErrorCodes.UnarchiveNeedsPerson, "Only a person can unarchive a company.", rule: "person-required"));
    }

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
