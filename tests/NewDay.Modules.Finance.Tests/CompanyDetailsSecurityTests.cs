using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md decisions 12 and 14 (SM6b, SM6c, SM8, SM8a, SM8b), from the review of
/// #282: what documents print about the seller is a fraud target (a changed IBAN or VAT number on an invoice), so only a
/// person changes the company details, and a change of the VAT number or the bank accounts needs a recent sign-in
/// (the kernel's step-up rule); a change of the address alone does not. In-process system actors (the upgrade, seeds)
/// are not callers of the API and are exempt. Set-back re-checks the bank accounts like a set.
/// </summary>
public sealed class CompanyDetailsSecurityTests
{
    private const string IbanA = "GB82WEST12345698765432";

    private const string IbanC = "NL91ABNA0417164300";

    private static readonly StreamId Details = FinanceStreams.CompanyDetails(Company);

    private static PutTestBankAccount PutA(bool blocked = false) => new(Id(), "WEST", "Westbank", IbanA, "WESTGB22", blocked);

    private static PutTestBankAccount PutC() => new(Id(), "ABN", "ABN Amro", IbanC, "ABNANL2A");

    private static SetCompanyDetails D1(params string[] bankAccounts) =>
        new(Id(), "Demo Ltd", "12345678", "XX123456789", new PostalAddress("Main street 5", PostalCode: "10117", City: "Capital"), "billing@demo.example", null, null, bankAccounts);

    private static InMemoryKernel Kernel(params Command[] given)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), new TestBankAccountsModule());
        foreach (var command in new Command[] { NewCompany() }.Concat(given))
        {
            var result = kernel.Execute(Fresh(kernel), CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Setup {ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    private static CommandContext Fresh(InMemoryKernel kernel) => TestContexts.SignedIn(kernel.UtcNow);

    /// <summary>The person, signed in 20 minutes ago (outside the 15-minute window).</summary>
    private static CommandContext Stale(InMemoryKernel kernel) => TestContexts.SignedIn(kernel.UtcNow.AddMinutes(-20));

    private static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command) => kernel.Execute(context, CommandPlan.Of(command));

    private static long Version(InMemoryKernel kernel) => kernel.State<CompanyDetails>(Details)?.Version ?? 0;

    private static void AssertStepUp(ExecutionResult result)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.RecentSignInRequired, "recent-sign-in"), (error.Code, error.Rule));
    }

    // --- SM8: only people ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    public void SM8_an_agent_or_plugin_never_changes_the_company_details_not_even_the_address(ActorKind kind)
    {
        // [SCENARIO] SM8: set, address-only change and set-back are all refused for a non-person, even signed in.
        var kernel = Kernel(PutA(), D1(IbanA), D1(IbanA) with { Address = new PostalAddress("Harbour road 1") });
        var actor = TestContexts.SignedIn(kernel.UtcNow, TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = kind == ActorKind.Agent ? TestContexts.Default.Actor : null });

        var set = Run(kernel, actor, D1(IbanA) with { Address = new PostalAddress("Other road 2") });
        var restore = Run(kernel, actor, new RestoreCompanyDetailsVersion(Id(), 1));
        var simulated = kernel.Simulate(actor, CommandPlan.Of(D1(IbanA) with { Address = new PostalAddress("Other road 2") }));

        foreach (var result in new[] { set, restore, simulated })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((FinanceErrors.CompanyDetailsNeedsPerson, "person-required"), (error.Code, error.Rule));
        }

        Assert.Equal(2, Version(kernel));
    }

    [Fact]
    public void SM8_an_agent_on_behalf_of_a_person_is_refused_too()
    {
        // [SCENARIO] SM8: acting for a person does not make an agent a person.
        var kernel = Kernel(PutA());

        var result = Run(kernel, TestContexts.SignedIn(kernel.UtcNow, TestContexts.AgentForUser), D1(IbanA));

        Assert.Equal(FinanceErrors.CompanyDetailsNeedsPerson, Assert.Single(result.Errors).Code);
        Assert.Equal(0, Version(kernel));
    }

    // --- SM8a: step-up for the VAT number and the bank accounts ---------------------------------------------------------

    [Fact]
    public void SM8a_changing_the_vat_number_or_the_bank_accounts_needs_a_recent_sign_in()
    {
        // [SCENARIO] SM8a
        var kernel = Kernel(PutA(), PutC(), D1(IbanA));

        AssertStepUp(Run(kernel, Stale(kernel), D1(IbanA) with { VatNumber = "XX999999999" }));
        AssertStepUp(Run(kernel, Stale(kernel), D1(IbanA) with { VatNumber = null }));
        AssertStepUp(Run(kernel, Stale(kernel), D1(IbanC)));
        AssertStepUp(Run(kernel, Stale(kernel), D1(IbanA, IbanC)));
        AssertStepUp(Run(kernel, Stale(kernel), D1()));
        AssertStepUp(Run(kernel, TestContexts.Default, D1(IbanC)));
        AssertStepUp(kernel.Simulate(Stale(kernel), CommandPlan.Of(D1(IbanC))));
        Assert.Equal(1, Version(kernel));

        var fresh = Run(kernel, Fresh(kernel), D1(IbanC) with { VatNumber = "XX999999999" });

        Assert.True(fresh.Committed, KernelJson.Canonical(fresh.Errors));
        Assert.Equal(2, Version(kernel));
    }

    [Fact]
    public void SM8a_changing_only_the_address_or_contacts_needs_no_recent_sign_in()
    {
        // [SCENARIO] SM8a: also when the same VAT number and IBAN are typed differently (compared as stored).
        var kernel = Kernel(PutA(), D1(IbanA));

        var stale = Run(kernel, Stale(kernel), D1(IbanA) with { Address = new PostalAddress("Harbour road 22", City: "Capital"), Email = "moved@demo.example" });
        var unknownSignIn = Run(kernel, TestContexts.Default, D1("gb82 west 1234 5698 7654 32") with { VatNumber = "xx 1234 56789", Phone = "+00 1" });

        Assert.True(stale.Committed, KernelJson.Canonical(stale.Errors));
        Assert.True(unknownSignIn.Committed, KernelJson.Canonical(unknownSignIn.Errors));
        Assert.Equal(3, Version(kernel));
    }

    [Fact]
    public void SM8a_the_first_details_need_a_recent_sign_in_when_they_name_a_vat_number_or_a_bank_account()
    {
        // [SCENARIO] SM8a: from no details, a VAT number or an IBAN is a change.
        var kernel = Kernel(PutA());

        AssertStepUp(Run(kernel, Stale(kernel), D1(IbanA) with { VatNumber = null }));
        AssertStepUp(Run(kernel, Stale(kernel), D1()));
        var addressOnly = Run(kernel, Stale(kernel), D1() with { VatNumber = null });

        Assert.True(addressOnly.Committed, KernelJson.Canonical(addressOnly.Errors));
        Assert.Equal(1, Version(kernel));
    }

    [Fact]
    public void SM8a_a_set_back_to_another_vat_number_or_bank_accounts_needs_a_recent_sign_in_an_address_set_back_does_not()
    {
        // [SCENARIO] SM8a: v1 D1 (A), v2 address changed, v3 VAT and C.
        var kernel = Kernel(PutA(), PutC(), D1(IbanA), D1(IbanA) with { Address = new PostalAddress("Harbour road 22") }, D1(IbanC) with { VatNumber = "XX999999999" });

        AssertStepUp(Run(kernel, Stale(kernel), new RestoreCompanyDetailsVersion(Id(), 1)));
        var fresh = Run(kernel, Fresh(kernel), new RestoreCompanyDetailsVersion(Id(), 1));
        var addressBack = Run(kernel, Stale(kernel), new RestoreCompanyDetailsVersion(Id(), 2));

        Assert.True(fresh.Committed, KernelJson.Canonical(fresh.Errors));
        Assert.True(addressBack.Committed, KernelJson.Canonical(addressBack.Errors));
        Assert.Equal(5, Version(kernel));
        Assert.Equal("Harbour road 22", kernel.State<CompanyDetails>(Details)!.Address!.Street);
    }

    [Fact]
    public void SM8b_an_in_process_system_actor_is_exempt()
    {
        // [SCENARIO] SM8b: the upgrade and seeds run as system actors without a sign-in; the API never runs as one.
        var kernel = Kernel(PutA(), PutC());
        var system = new CommandContext(TestContexts.Default.Tenant, Company, new Actor("seller-details-upgrade", ActorKind.System));

        var first = Run(kernel, system, D1(IbanA));
        var second = Run(kernel, system, D1(IbanC) with { VatNumber = "XX999999999" });

        Assert.True(first.Committed, KernelJson.Canonical(first.Errors));
        Assert.True(second.Committed, KernelJson.Canonical(second.Errors));
        Assert.Equal(2, Version(kernel));
    }

    // --- SM6b, SM6c ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SM6b_a_set_back_re_checks_the_bank_accounts_like_a_set()
    {
        // [SCENARIO] SM6b: v1 names A; A is blocked later; setting v1 back is refused on bankAccounts[0].
        var kernel = Kernel(PutA(), PutC(), D1(IbanA), D1(IbanC), PutA(blocked: true));

        var blocked = Run(kernel, Fresh(kernel), new RestoreCompanyDetailsVersion(Id(), 1));

        var error = Assert.Single(blocked.Errors);
        Assert.Equal((FinanceErrors.CompanyBankAccountBlocked, "bankAccounts[0]"), (error.Code, error.Field));
        Assert.Equal(2, Version(kernel));
    }

    [Fact]
    public void SM6c_expected_version_0_means_no_details_yet()
    {
        // [SCENARIO] SM6c: what the upgrade sends, so it never overwrites details a person saved meanwhile.
        var kernel = Kernel(PutA());

        var first = Run(kernel, Fresh(kernel), D1(IbanA) with { ExpectedVersion = 0 });
        var second = Run(kernel, Fresh(kernel), D1(IbanA) with { ExpectedVersion = 0, Email = "other@demo.example" });

        Assert.True(first.Committed, KernelJson.Canonical(first.Errors));
        var error = Assert.Single(second.Errors);
        Assert.Equal((FinanceErrors.CompanyDetailsVersionConflict, "expectedVersion"), (error.Code, error.Field));
        Assert.Equal(1, Version(kernel));
    }
}
