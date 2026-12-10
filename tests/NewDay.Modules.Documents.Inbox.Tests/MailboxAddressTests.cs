using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN52 and IN53 (review of 4db6de1): a company's inbox address is assigned once and stored, so renaming the company
/// never changes it, and the hosted poll reaches every company of a tenant, past the first page.
/// </summary>
public sealed class MailboxAddressTests
{
    private static readonly InboxAddressOptions Options = new();

    private static string AddressOf(string name, CompanyId? company = null) => InboxAddresses.For(Tenant, company ?? Company, name, Options);

    [Fact]
    public void IN52_the_first_assignment_stores_the_address()
    {
        // [SCENARIO] IN52
        var address = AddressOf("Demo OÜ");

        InboxScenario().As(Mailbox).When(new AssignInboxAddress(Id(), address))
            .ThenEvents(new InboxAddressAssigned(Company.Value, address))
            .ThenState(InboxStreams.Mailbox(Company), new InboxMailboxState(Company.Value, address));
    }

    [Fact]
    public void IN52_the_mailbox_stream_is_keyed_by_the_company()
    {
        Assert.Equal($"inbox.mailbox/{Company.Value:D}", InboxStreams.Mailbox(Company).ToString());
    }

    [Fact]
    public void IN52_a_renamed_company_keeps_its_address()
    {
        var first = AddressOf("Demo OÜ");

        var result = InboxScenario().As(Mailbox)
            .GivenExecuted(new AssignInboxAddress(Id(), first))
            .When(new AssignInboxAddress(Id(), AddressOf("Renamed AS")))
            .ThenRefused(InboxErrors.AddressAssigned);

        Assert.Equal(first, result.Kernel.State<InboxMailboxState>(InboxStreams.Mailbox(Company))?.Address);
    }

    [Theory]
    [InlineData("other-company")]
    [InlineData("other-tenant")]
    [InlineData("no-at")]
    [InlineData("long")]
    public void IN52_only_an_address_ending_with_the_companys_suffix_is_assigned(string invalid)
    {
        var address = invalid switch
        {
            "other-company" => AddressOf("Demo OÜ", OtherCompany),
            "other-tenant" => InboxAddresses.For(new TenantId(Guid.NewGuid()), Company, "Demo OÜ", Options),
            "no-at" => "invoices.demo-ou-" + InboxAddresses.Suffix(Tenant, Company),
            _ => "invoices." + new string('x', 60) + "-" + InboxAddresses.Suffix(Tenant, Company) + "@in.localhost",
        };

        InboxScenario().As(Mailbox).When(new AssignInboxAddress(Id(), address)).ThenRefused(InboxErrors.AddressInvalid, "address");
    }

    // --- IN53: every company ---------------------------------------------------------------------

    private static CommandContext In(CompanyId company) => Mailbox with { Company = company, Actor = new Actor("seed", ActorKind.System) };

    private static CompanyId CompanyNo(int i) => new(new Guid($"00000000-0000-0000-0001-{i:D12}"));

    private static InMemoryKernel WithCompanies(int count)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new InboxModule());
        for (var i = 0; i < count; i++)
        {
            var company = CompanyNo(i);
            Given(kernel, In(company), new CreateCompany(Id(), company.Value, $"Company {i}", null, "EUR", "EE", new DateOnly(2026, 1, 1)));
        }

        return kernel;
    }

    [Fact]
    public async Task IN53_every_company_gets_an_address_past_the_first_page_and_an_assigned_one_keeps_its_own()
    {
        // [SCENARIO] IN53
        var kernel = WithCompanies(501);
        var kept = InboxAddresses.For(Tenant, CompanyNo(0), "Old Name", Options);
        Given(kernel, In(CompanyNo(0)) with { Actor = InboundMailWorker.Actor }, new AssignInboxAddress(Id(), kept));

        var assigned = await InboxMailboxes.AssignMissingAsync(kernel, kernel, Tenant, Options, Ct);

        Assert.Equal(500, assigned.Count);
        Assert.DoesNotContain(assigned, a => a.Company == CompanyNo(0).Value);
        Assert.All(assigned, a => Assert.Equal(InboxAddresses.For(Tenant, new CompanyId(a.Company), $"Company {int.Parse(a.Company.ToString("N")[20..], System.Globalization.CultureInfo.InvariantCulture)}", Options), a.Address));

        var all = await InboxMailboxes.AllAsync(kernel, Tenant, Ct);
        Assert.Equal(501, all.Count);
        Assert.Equal(501, all.Select(a => a.Address).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(kept, Assert.Single(all, a => a.Company == CompanyNo(0).Value).Address);
        Assert.All(kernel.Audit.Where(a => a.CommandName == "inbox.assign-address"), a => Assert.Equal(InboundMailWorker.Actor, a.Actor));

        Assert.Empty(await InboxMailboxes.AssignMissingAsync(kernel, kernel, Tenant, Options, Ct));
    }
}
