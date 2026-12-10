using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using static NewDay.Host.Tests.Identity.IdentityGivens;
using KernelMembershipStatus = global::NewDay.Kernel.MembershipStatus;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/inventory.md "Membership, a kernel seam" and the review of PR #472 (#194, M3): the host answers the
/// <c>company.member</c> slot and the <c>person</c> lookup from its identity membership records. Tested black-box through
/// the kernel (the slot as a command's read context sees it, the lookup as the catalog serves it). No database.
/// </summary>
public sealed class CompanyMemberProviderTests
{
    private static readonly TenantId OtherTenantId = new(new Guid("00000000-0000-4000-8000-0000000000f2"));

    /// <summary>The identity commands of another tenant (tenant-level: empty company).</summary>
    private static readonly CommandContext OtherTenant = Tenant with { Tenant = OtherTenantId };

    /// <summary>Active, a role only in C2.</summary>
    private static readonly Guid OnlyC2 = Q;

    /// <summary>Active, a tenant-wide role (no company list).</summary>
    private static readonly Guid TenantWide = new("00000000-0000-4000-8000-00000000b003");

    /// <summary>Was a member for C1, revoked.</summary>
    private static readonly Guid Revoked = new("00000000-0000-4000-8000-00000000b004");

    /// <summary>A member for C1 in the other tenant only.</summary>
    private static readonly Guid Foreign = new("00000000-0000-4000-8000-00000000b005");

    private static readonly DateOnly Nov2 = new(2026, 11, 2);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>Invites and accepts one person with these roles; each person has their own email and identity.</summary>
    private static void Member(InMemoryKernel kernel, CommandContext context, Guid person, string name, IReadOnlyList<RoleGrant> roles)
    {
        var invitation = Guid.NewGuid();
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}@example.com";
        Ok(kernel, context, new InvitePerson(NewId(), invitation, email, Nov13, roles, name));
        Ok(kernel, context, AcceptMari(invitation: invitation, person: person, email: email, displayName: name, identity: new LinkedIdentity(EntraIssuer, person.ToString("D"))));
    }

    /// <summary>
    /// Tenant "default": Mari (P) Accountant for C1 and the inventory givens' company, OnlyC2 Accountant for C2, TenantWide Admin everywhere, Revoked
    /// (was Accountant for C1). Tenant "other": Foreign, Accountant for C1.
    /// </summary>
    private static InMemoryKernel Members(params IModule[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. more, new IdentityModule()]));
        foreach (var command in RolesAndSets())
        {
            Ok(kernel, Tenant, command);
        }

        // Identity names are unique across tenants in this kernel, so the other tenant has its own set and role.
        Ok(kernel, OtherTenant, new DefinePermissionSet(NewId(), "OtherBookkeeping", ["customer.*"]));
        Ok(kernel, OtherTenant, new DefineRole(NewId(), "OtherAccountant", ["OtherBookkeeping"]));

        Member(kernel, Tenant, P, "Mari Maasikas", [new RoleGrant("Accountant", [C1, TestContexts.Default.Company.Value])]);
        Member(kernel, Tenant, OnlyC2, "Olga Only", [new RoleGrant("Accountant", [C2])]);
        Member(kernel, Tenant, TenantWide, "Tiit Tenant", [new RoleGrant("Admin")]);
        Member(kernel, Tenant, Revoked, "Rein Revoked", [new RoleGrant("Accountant", [C1])]);
        Ok(kernel, Tenant, new RevokeMembership(NewId(), Revoked));
        Member(kernel, OtherTenant, Foreign, "Frida Foreign", [new RoleGrant("OtherAccountant", [C1])]);
        return kernel;
    }

    private static Task<CompanyMembership?> AskAsync(InMemoryKernel kernel, string person, TenantId? tenant = null) =>
        kernel.ReadCommittedAsync(
            TestContexts.Default with { Tenant = tenant ?? TestContexts.Default.Tenant, Company = new CompanyId(C1) },
            reads => reads.Provide(KernelSlots.CompanyMember, new CompanyMemberRequest(new CompanyId(C1), person)),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_active_member_covering_the_company_is_Active()
    {
        var kernel = Members();
        Assert.Equal(new CompanyMembership(P.ToString("D"), KernelMembershipStatus.Active), await AskAsync(kernel, P.ToString("D")));
        Assert.Equal(new CompanyMembership(TenantWide.ToString("D"), KernelMembershipStatus.Active), await AskAsync(kernel, TenantWide.ToString("D")));
    }

    [Fact]
    public async Task A_revoked_member_is_Revoked()
    {
        var kernel = Members();
        Assert.Equal(new CompanyMembership(Revoked.ToString("D"), KernelMembershipStatus.Revoked), await AskAsync(kernel, Revoked.ToString("D")));
    }

    [Fact]
    public async Task A_member_whose_roles_are_only_in_another_company_falls_through()
    {
        var kernel = Members();
        Assert.Null(await AskAsync(kernel, OnlyC2.ToString("D")));
    }

    [Fact]
    public async Task Another_tenants_membership_falls_through()
    {
        var kernel = Members();
        Assert.Null(await AskAsync(kernel, Foreign.ToString("D")));

        // Control: in its own tenant the same person is an active member for C1.
        Assert.Equal(KernelMembershipStatus.Active, (await AskAsync(kernel, Foreign.ToString("D"), OtherTenantId))?.Status);
    }

    [Theory]
    [InlineData("ANNA")]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-4000-8000-00000000b0")]
    public async Task A_person_id_that_is_not_a_GUID_falls_through(string person)
    {
        var kernel = Members();
        Assert.Null(await AskAsync(kernel, person));
    }

    [Fact]
    public async Task An_unknown_GUID_falls_through()
    {
        var kernel = Members();
        Assert.Null(await AskAsync(kernel, Guid.NewGuid().ToString("D")));
    }

    // --- the person lookup -------------------------------------------------------------------------------------------

    private static async Task<string[]> PersonIdsAsync(InMemoryKernel kernel, TenantId tenant, Guid company, string text = "")
    {
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == KernelSlots.PersonLookup);
        Assert.Equal("person", lookup.Entity);
        var options = await lookup.SearchAsync(
            new ReadScope(tenant, new CompanyId(company), kernel, kernel, kernel.Explainer()),
            new LookupRequest(text, LookupDefinition.DefaultLimit, new Dictionary<string, string>()),
            TestContext.Current.CancellationToken);
        return [.. options.Select(o => o.Id).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task The_person_lookup_lists_only_active_members_covering_the_company()
    {
        var kernel = Members();

        Assert.Equal(new[] { P.ToString("D"), TenantWide.ToString("D") }.Order(StringComparer.Ordinal), await PersonIdsAsync(kernel, TestContexts.Default.Tenant, C1));
        Assert.Equal(new[] { OnlyC2.ToString("D"), TenantWide.ToString("D") }.Order(StringComparer.Ordinal), await PersonIdsAsync(kernel, TestContexts.Default.Tenant, C2));
    }

    [Fact]
    public async Task The_person_lookup_drops_another_tenants_records_and_matches_by_name()
    {
        var kernel = Members();

        Assert.DoesNotContain(Foreign.ToString("D"), await PersonIdsAsync(kernel, TestContexts.Default.Tenant, C1));
        Assert.Equal(new[] { Foreign.ToString("D") }, await PersonIdsAsync(kernel, OtherTenantId, C1));
        Assert.Equal(new[] { P.ToString("D") }, await PersonIdsAsync(kernel, TestContexts.Default.Tenant, C1, "Mari"));
    }

    // --- a count reads its counters' memberships -----------------------------------------------------------------------

    [Fact]
    public void A_posted_counts_audit_read_set_contains_the_counters_membership_streams()
    {
        // The membership is read with Get, so a revocation committed while the count is in flight invalidates it and the
        // kernel reruns the count on the new state (spec: "a revocation racing a count reruns the count").
        var company = TestContexts.Default.Company;
        var kernel = Members(new FinanceModule(), new LedgerModule(), new PaymentsModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        var mari = TestContexts.Default with { Actor = new Actor(P.ToString("D"), ActorKind.Person) };
        foreach (var command in new Command[]
        {
            new global::NewDay.Modules.Finance.CreateCompany(NewId(), company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(NewId(), EstonianLocalizationModule.PackCode),
            new CreateItem(NewId(), "WIDGET", "Widget", "PCS", "GOODS"),
            new CreateLocation(NewId(), "SHOP", "Shop"),
            new PostStockReceipt(NewId(), Nov2, "SHOP", [new StockReceiptLine("WIDGET", 5m, 10m)]),
        })
        {
            Ok(kernel, mari, command);
        }

        var count = new PostStockCount(NewId(), Nov30, "SHOP", Nov30, [P.ToString("D"), TenantWide.ToString("D")], "Month-end count", [new StockCountLine("WIDGET", 4m)]);
        Ok(kernel, mari, count);

        var reads = Assert.Single(kernel.Audit, a => a.CommandId == count.CommandId).Reads.Select(r => r.Stream).ToArray();
        Assert.Contains(IdentityStreams.Membership(P), reads);
        Assert.Contains(IdentityStreams.Membership(TenantWide), reads);
        Assert.DoesNotContain(IdentityStreams.Membership(OnlyC2), reads);
    }

    [Fact]
    public void A_count_by_a_counter_whose_membership_was_revoked_is_refused()
    {
        var company = TestContexts.Default.Company;
        var kernel = Members(new FinanceModule(), new LedgerModule(), new PaymentsModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        var admin = TestContexts.Default with { Actor = new Actor(TenantWide.ToString("D"), ActorKind.Person) };
        foreach (var command in new Command[]
        {
            new global::NewDay.Modules.Finance.CreateCompany(NewId(), company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(NewId(), EstonianLocalizationModule.PackCode),
            new CreateItem(NewId(), "WIDGET", "Widget", "PCS", "GOODS"),
            new CreateLocation(NewId(), "SHOP", "Shop"),
            new PostStockReceipt(NewId(), Nov2, "SHOP", [new StockReceiptLine("WIDGET", 5m, 10m)]),
        })
        {
            Ok(kernel, admin, command);
        }

        var result = kernel.Execute(admin, CommandPlan.Of(new PostStockCount(NewId(), Nov30, "SHOP", Nov30, [Revoked.ToString("D")], "Month-end count", [new StockCountLine("WIDGET", 4m)])));
        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "count.person-not-member" && e.Field == "countedBy[0]");
    }
}
