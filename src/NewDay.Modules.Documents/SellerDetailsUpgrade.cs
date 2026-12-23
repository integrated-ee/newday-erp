using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Documents;

/// <summary>What <see cref="SellerDetailsUpgrade.RunAsync"/> did for a company.</summary>
public enum SellerDetailsUpgradeOutcome
{
    /// <summary>No profile, or a profile without any legacy seller value: nothing to copy.</summary>
    NothingToCopy,

    /// <summary>The company already has finance company details (copied before, or set by a person): nothing done.</summary>
    DetailsExist,

    /// <summary><c>company.set-details</c> committed with the legacy values.</summary>
    Copied,

    /// <summary><c>company.set-details</c> was refused for a reason other than its bank accounts; nothing saved.</summary>
    Refused,

    /// <summary>The upgrade of the company kept failing (an exception, not a refusal) after every attempt of the host runner; nothing saved.</summary>
    Failed,
}

/// <summary>The upgrade of one company by <see cref="SellerDetailsUpgradeHost.RunAllAsync"/>.</summary>
/// <param name="Tenant">The company's tenant, from the audit record of its <c>company.created</c>.</param>
/// <param name="Company">The company.</param>
/// <param name="Result">What happened.</param>
public sealed record SellerDetailsUpgradeRun(TenantId Tenant, CompanyId Company, SellerDetailsUpgradeResult Result);

/// <summary>Settings of <see cref="SellerDetailsUpgradeHost.RunAllAsync"/>.</summary>
/// <param name="PageSize">How many <c>company.created</c> events are read per page; at least 1.</param>
/// <param name="Attempts">How often one company is tried when its attempt throws; at least 1.</param>
/// <param name="RetryDelay">The pause between attempts; null for the default back-off.</param>
/// <param name="LeftOut">Gets every company that has no run because nothing tells its tenant; null when nobody wants to know.</param>
public sealed record SellerDetailsUpgradeHostOptions(int PageSize = 200, int Attempts = 5, TimeSpan? RetryDelay = null, Action<CompanyId>? LeftOut = null);

/// <summary>
/// The start-up step that upgrades every company of every tenant on the PostgreSQL kernel (spec seller-master-data
/// decisions 8 and 13, SM70-SM77): it reads the <c>company.created</c> events page by page, takes each company's tenant
/// from the event's audit record (as the render worker does), orders the companies by tenant and company id, and runs
/// <see cref="SellerDetailsUpgrade.RunAsync"/> as <see cref="Actor"/> for each, retrying a company whose attempt
/// throws; a company that keeps failing is reported <see cref="SellerDetailsUpgradeOutcome.Failed"/> and the others still
/// run. Two servers starting together save at most one details version per company.
/// </summary>
public static class SellerDetailsUpgradeHost
{
    /// <summary>The system actor the upgrade runs as.</summary>
    public static readonly Actor Actor = new("seller-details-upgrade", ActorKind.System);

    /// <summary>
    /// Upgrades every company; returns one run per company, in the order run. A company whose tenant nothing tells has none
    /// (<see cref="SellerDetailsUpgradeHostOptions.LeftOut"/>).
    /// </summary>
    /// <param name="kernel">The PostgreSQL kernel.</param>
    /// <param name="options">Settings; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<SellerDetailsUpgradeRun>> RunAllAsync(NewDay.Kernel.Postgres.PostgresKernel kernel, SellerDetailsUpgradeHostOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        options ??= new SellerDetailsUpgradeHostOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Attempts, 1);

        // Every company, page by page (the company streams, one per company.created), with the tenant of the command that
        // created it (as the render worker finds an event's tenant).
        var companies = new List<(TenantId Tenant, CompanyId Company)>();
        string? after = null;
        while (true)
        {
            var page = await kernel.ListStatesAsync(default, FinanceStreams.CompanyCategory, string.Empty, after, options.PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.State is not CompanyState company)
                {
                    continue;
                }

                var created = (await kernel.ReadStreamAsync(default, row.Stream, cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.Event is CompanyCreated);
                if (created is not null && await kernel.FindTenantAsync(created.CommandId, cancellationToken).ConfigureAwait(false) is { } tenant)
                {
                    companies.Add((tenant, new CompanyId(company.CompanyId)));
                }
                else
                {
                    options.LeftOut?.Invoke(new CompanyId(company.CompanyId));
                }
            }

            if (page.Count < options.PageSize)
            {
                break;
            }

            after = page[^1].Stream.Key;
        }

        var runs = new List<SellerDetailsUpgradeRun>();
        foreach (var (tenant, company) in companies.OrderBy(c => c.Tenant.Value).ThenBy(c => c.Company.Value))
        {
            var context = new CommandContext(tenant, company, Actor);
            SellerDetailsUpgradeResult? result = null;
            for (var attempt = 1; result is null; attempt++)
            {
                try
                {
                    result = await SellerDetailsUpgrade.RunAsync(kernel, kernel, context, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested && attempt < options.Attempts)
                {
                    await Task.Delay(options.RetryDelay ?? TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Kept failing: reported, nothing saved; its postings wait for details (decision 13).
                    result = new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.Failed, [], []);
                }
            }

            runs.Add(new SellerDetailsUpgradeRun(tenant, company, result));
        }

        return runs;
    }

    /// <summary>
    /// True when the company still has a legacy seller in its document profile (any seller value) and no company details:
    /// the upgrade has not copied it, so issuing waits (spec seller-master-data decision 13, SM77). Records the reads.
    /// </summary>
    /// <param name="reads">The read context of the posting.</param>
    internal static bool WaitsForDetails(IReadContext reads)
    {
        var company = reads.Context.Company;
        return reads.Use<CompanyDetails, bool>(FinanceStreams.CompanyDetails(company), d => d is null)
            && reads.Use<CompanyDocumentProfile, bool>(DocumentStreams.CompanyProfile(company), SellerDetailsUpgrade.HasLegacySeller);
    }

    /// <summary>Refuses issuing a document while <see cref="WaitsForDetails"/> (spec SM77, SM22).</summary>
    internal sealed class IssueGuard : ICommandValidator<Sales.PostSalesInvoice>, ICommandValidator<Sales.PostSalesCreditMemo>
    {
        public IEnumerable<TypedError> Validate(Sales.PostSalesInvoice command, IReadContext reads) => Check(reads);

        public IEnumerable<TypedError> Validate(Sales.PostSalesCreditMemo command, IReadContext reads) => Check(reads);

        private static IEnumerable<TypedError> Check(IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            return WaitsForDetails(reads)
                ?
                [
                    new TypedError(
                        DocumentErrors.SellerDetailsRequired,
                        "The company's seller data (VAT number, address, bank accounts) is still only in the old document profile; documents are issued once the company details are set.",
                        rule: "seller-details-set",
                        suggestion: new SuggestedCommand("company.set-details", "Set the company details.")),
                ]
                : [];
        }
    }
}

/// <summary>The result of the upgrade for one company.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="LeftOutBankAccounts">Legacy IBANs not copied because the company has no such bank account or it is blocked.</param>
/// <param name="Errors">The refusal's errors when <see cref="SellerDetailsUpgradeOutcome.Refused"/>; else empty.</param>
public sealed record SellerDetailsUpgradeResult(
    SellerDetailsUpgradeOutcome Outcome,
    IReadOnlyList<string> LeftOutBankAccounts,
    IReadOnlyList<TypedError> Errors);

/// <summary>
/// The one-time copy of the seller fields of a legacy document profile into the finance company details (spec
/// docs/specs/slice-4/seller-master-data.md decision 8, SM50–SM56). It issues the normal <c>company.set-details</c>
/// command, so validation, history and audit are as for any change; it never writes a record itself.
/// </summary>
public static class SellerDetailsUpgrade
{
    /// <summary>
    /// The command that copies <paramref name="profile"/>'s legacy seller fields, or null when the company has details or
    /// the profile has no seller value. Legal name and registration number come from <paramref name="company"/>; the
    /// legacy address text becomes the street. The command id is derived from the tenant and company, so the same data
    /// gives the same command. Pure.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The company.</param>
    /// <param name="company">The company's state.</param>
    /// <param name="profile">The company's document profile, or null.</param>
    /// <param name="details">The company's finance details, or null.</param>
    public static SetCompanyDetails? Plan(TenantId tenant, CompanyId companyId, CompanyState company, CompanyDocumentProfile? profile, CompanyDetails? details)
    {
        ArgumentNullException.ThrowIfNull(company);
        if (details is not null || profile is null)
        {
            return null;
        }

        var ibans = (profile.BankAccounts ?? [])
            .Select(a => Text(a?.Iban))
            .OfType<string>()
            .DistinctBy(iban => string.Concat(iban.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant(), StringComparer.Ordinal)
            .ToArray();
        var address = Text(profile.Address);
        var vatNumber = Text(profile.VatNumber);
        var email = Text(profile.Email);
        var phone = Text(profile.Phone);
        var website = Text(profile.Website);
        if (!HasLegacySeller(profile))
        {
            return null;
        }

        return new SetCompanyDetails(
            CommandId(tenant, companyId),
            company.Name,
            company.RegistrationNo,
            vatNumber,
            address is null ? null : new PostalAddress(address),
            email,
            phone,
            website,
            ibans,
            ExpectedVersion: 0); // "no details yet": a person's save meanwhile is never overwritten (review decision 11)
    }

    /// <summary>True when <paramref name="profile"/> holds any legacy seller value (address, VAT number, contacts, bank accounts).</summary>
    /// <param name="profile">The document profile, or null.</param>
    public static bool HasLegacySeller(CompanyDocumentProfile? profile) =>
        profile is not null
        && (Text(profile.Address) is not null
            || Text(profile.VatNumber) is not null
            || Text(profile.Email) is not null
            || Text(profile.Phone) is not null
            || Text(profile.Website) is not null
            || (profile.BankAccounts ?? []).Any(a => Text(a?.Iban) is not null));

    /// <summary>
    /// Runs the upgrade for the context's company: reads its state, profile and details, executes <see cref="Plan"/>'s
    /// command, and when bank accounts are refused as not found or blocked, retries once without them.
    /// </summary>
    /// <param name="kernel">The kernel to execute on.</param>
    /// <param name="state">The committed state.</param>
    /// <param name="context">The context: the tenant, the company and the actor of the upgrade.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<SellerDetailsUpgradeResult> RunAsync(IKernel kernel, IStateStore state, CommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Company;
        var details = await GetAsync<CompanyDetails>(state, context.Tenant, FinanceStreams.CompanyDetails(company), cancellationToken).ConfigureAwait(false);
        if (details is not null)
        {
            return new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.DetailsExist, [], []);
        }

        var companyState = await GetAsync<CompanyState>(state, context.Tenant, FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false);
        var profile = await GetAsync<CompanyDocumentProfile>(state, context.Tenant, DocumentStreams.CompanyProfile(company), cancellationToken).ConfigureAwait(false);
        if (companyState is null || Plan(context.Tenant, company, companyState, profile, null) is not { } command)
        {
            return new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.NothingToCopy, [], []);
        }

        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);
        if (result.Committed)
        {
            return new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.Copied, [], []);
        }

        if (Conflicted(result))
        {
            return new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.DetailsExist, [], []);
        }

        // Bank accounts the company does not have (or has blocked) are left out and reported; the rest is copied. The
        // first attempt committed nothing, so the retry may use the same derived command id.
        var ibans = command.BankAccounts ?? [];
        var leftOut = new HashSet<int>();
        foreach (var error in result.Errors)
        {
            if (error.Code is FinanceErrors.CompanyBankAccountNotFound or FinanceErrors.CompanyBankAccountBlocked
                && BankAccountIndex(error.Field) is { } index
                && index < ibans.Count)
            {
                leftOut.Add(index);
            }
        }

        if (leftOut.Count == 0)
        {
            return new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.Refused, [], result.Errors);
        }

        var retry = command with { BankAccounts = [.. ibans.Where((_, i) => !leftOut.Contains(i))] };
        var retried = await kernel.ExecuteAsync(context, CommandPlan.Of(retry), cancellationToken).ConfigureAwait(false);
        string[] left = [.. ibans.Where((_, i) => leftOut.Contains(i))];
        return retried.Committed
            ? new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.Copied, left, [])
            : Conflicted(retried)
                ? new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.DetailsExist, [], [])
                : new SellerDetailsUpgradeResult(SellerDetailsUpgradeOutcome.Refused, left, retried.Errors);
    }

    /// <summary>True when the copy was refused because details exist by now (its expected version 0 no longer holds).</summary>
    private static bool Conflicted(ExecutionResult result) =>
        result.Errors.Any(e => e.Code == FinanceErrors.CompanyDetailsVersionConflict);

    /// <summary>The command id of the copy: derived from the tenant and the company (spec SM56), a reserved UUID version 8.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    public static Guid CommandId(TenantId tenant, CompanyId company) =>
        DerivedIds.For(tenant, "seller-details-upgrade", company.Value.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>The index of a <c>bankAccounts[i]</c> field, or null.</summary>
    private static int? BankAccountIndex(string? field) =>
        field is not null
        && field.StartsWith("bankAccounts[", StringComparison.Ordinal)
        && field.EndsWith(']')
        && int.TryParse(field.AsSpan("bankAccounts[".Length, field.Length - "bankAccounts[".Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : null;

    private static async Task<TState?> GetAsync<TState>(IStateStore state, TenantId tenant, StreamId stream, CancellationToken cancellationToken)
        where TState : class =>
        (await state.GetStateAsync(tenant, stream, cancellationToken).ConfigureAwait(false))?.State as TState;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
