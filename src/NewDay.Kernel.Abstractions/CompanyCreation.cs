namespace NewDay.Kernel;

/// <summary>
/// Marks a command that creates a company of the tenant, whose id is in the payload (the command's
/// subject). Such a command is authorized tenant-wide, but the REST and MCP gateway runs it in the
/// <em>new company's</em> own context, so whatever the creating module does for a company in its own
/// context happens in the same atomic plan. Finance's <c>company.create</c> opens the company's first
/// fiscal year that way, so a company created through the gateway has accounting periods (and so a
/// posting-date check) from its first posting.
/// <para>
/// The gateway switches the context only for a plan made of this one command; in a longer plan every
/// other step was authorized for the caller's own company, so the plan keeps the caller's context.
/// </para>
/// </summary>
public interface ICreatesCompany
{
    /// <summary>The id of the company the command creates; not empty for a valid command.</summary>
    Guid CompanyId { get; }
}
