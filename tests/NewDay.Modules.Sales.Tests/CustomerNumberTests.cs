using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P1–P8, customers: a customer gets its number from series C, drawn by the
/// kernel at <c>customer.create</c>: gapless, previewed by a simulation without being used, never used by a refusal, never
/// typed and never changed. A customer stored before numbers existed keeps none.
/// </summary>
public sealed class CustomerNumberTests
{
    [Fact]
    public void P1_customers_are_numbered_from_series_C_in_creation_order()
    {
        // [SCENARIO] P1: the record carries the number, and the step's numbers are exactly that draw of series C (so the
        // number came from the kernel's series, not from a count of customers).
        var kernel = Books();

        var c = Ok(kernel, NewCustomer());
        var d = Ok(kernel, Customer(CustomerD, "Beta AS"));

        Assert.Equal("C-0001", StateOf(kernel, C).Number);
        Assert.Equal("C-0002", StateOf(kernel, D).Number);
        Assert.Equal([new DrawnNumber(SalesNumberSeries.Customer, 1, "C-0001")], c.Numbers);
        Assert.Equal([new DrawnNumber(SalesNumberSeries.Customer, 2, "C-0002")], d.Numbers);
        Assert.Equal("C-0001", Assert.IsType<CustomerState>(Assert.Single(c.Records).State).Number);
        Assert.Equal(2L, kernel.LastSequence(Company, SalesNumberSeries.Customer));
    }

    [Fact]
    public void P2_a_simulation_previews_the_number_and_does_not_use_it()
    {
        // [SCENARIO] P2: simulate shows what execute will give; the series does not move.
        var kernel = Books();

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(NewCustomer()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("C-0001", Assert.Single(simulated.Numbers).Value);
        Assert.Equal("C-0001", Assert.IsType<CustomerState>(Assert.Single(simulated.Records).State).Number);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Customer));
        Assert.Null(kernel.State<CustomerState>(C));

        Ok(kernel, NewCustomer());
        Assert.Equal("C-0001", StateOf(kernel, C).Number);
    }

    [Fact]
    public void P3_a_refused_create_uses_no_number()
    {
        // [SCENARIO] P3: a customer without a name is refused before any number is drawn; the next customer is C-0001.
        var kernel = Books();

        Refused(kernel, SalesErrors.CustomerNameRequired, "name", NewCustomer(name: " "));
        Ok(kernel, NewCustomer());

        Assert.Equal("C-0001", StateOf(kernel, C).Number);
    }

    [Fact]
    public void P4_two_creates_in_one_plan_get_consecutive_numbers_in_plan_order()
    {
        var kernel = Books();

        var result = Ok(kernel, Customer(CustomerD, "Beta AS"), NewCustomer());

        Assert.Equal(new[] { "C-0001", "C-0002" }, result.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal("C-0001", StateOf(kernel, D).Number);
        Assert.Equal("C-0002", StateOf(kernel, C).Number);
    }

    [Fact]
    public void P5_an_update_a_restore_and_a_block_keep_the_number()
    {
        // [SCENARIO] P5: the number never changes, whatever else does.
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS"));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", Email: Optional.Of("arved@acme.ee"), City: Optional.Of("Tallinn"), CountryCode: Optional.Of("EE")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: true));
        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 1));

        var versions = kernel.RecordVersions.Where(v => v.Record == C).Select(v => Assert.IsType<CustomerState>(v.State)).ToArray();
        Assert.Equal(4, versions.Length);
        Assert.All(versions, v => Assert.Equal("C-0001", v.Number));
        Assert.Equal("C-0002", StateOf(kernel, D).Number);
        Assert.Equal(2L, kernel.LastSequence(Company, SalesNumberSeries.Customer));
    }

    [Fact]
    public void P6_a_retried_create_returns_the_stored_result_and_draws_no_new_number()
    {
        // [SCENARIO] P6: the same command id is a duplicate; the next customer gets C-0002, not C-0003.
        var kernel = Books();
        var create = NewCustomer();
        Ok(kernel, create);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(create));
        Ok(kernel, Customer(CustomerD, "Beta AS"));

        Assert.True(retry.Duplicate);
        Assert.Equal("C-0001", StateOf(kernel, C).Number);
        Assert.Equal(1L, StateOf(kernel, C).Version);
        Assert.Equal("C-0002", StateOf(kernel, D).Number);
    }

    [Fact]
    public void P7_a_company_without_series_C_cannot_create_customers()
    {
        // [SCENARIO] P7: the kernel refuses the draw from a series that does not exist; nothing is saved. The company has
        // everything else of the pack (posting groups, the other series) but not series C.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new PackAs(EstonianPackWithout(SalesNumberSeries.Customer))]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCustomer()));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.UnknownNumberSeries);
        Assert.Null(kernel.State<CustomerState>(C));
    }

    [Fact]
    public void P8_a_customer_stored_before_numbers_reads_without_one_and_an_update_does_not_give_it_one()
    {
        // [SCENARIO] P8: the stored JSON of a customer without the new members reads with Number null and every other
        // field as stored; an update keeps it null (no backfill) and draws no number.
        const string old = """
            {"customerId":"00000000-0000-4000-8000-00000000c0c1","name":"Acme OÜ","postingGroup":"DOMESTIC","paymentTermsDays":14,
             "registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1, Tallinn","version":3,"vatTreatment":"domestic"}
            """;
        var read = JsonSerializer.Deserialize<CustomerState>(old, KernelJson.Options)!;
        Assert.Equal(
            Json(new CustomerState(CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 3, PartyVatTreatment.Domestic)),
            Json(read));
        Assert.Null(read.Number);
        Assert.False(read.Blocked);

        var kernel = Books(NewCustomer(), new StripCustomerNumber(Id(), CustomerC));
        var last = kernel.LastSequence(Company, SalesNumberSeries.Customer);
        var updated = Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));

        Assert.Empty(updated.Numbers);
        Assert.Null(StateOf(kernel, C).Number);
        Assert.Equal("Acme Group OÜ", StateOf(kernel, C).Name);
        Assert.Equal(last, kernel.LastSequence(Company, SalesNumberSeries.Customer));
    }

    [Fact]
    public void The_number_is_formatted_by_the_series_width_and_grows_past_four_digits()
    {
        // Decision 1: C- and width 4: C-0001 … C-9999, then C-10000 (the kernel's formatter pads, never truncates).
        var kernel = Books();
        kernel.DefineNumberSeries(new NumberSeriesDefinition(SalesNumberSeries.Customer, "C-", 4), lastSequence: 9998, company: Company);

        Ok(kernel, NewCustomer());
        Ok(kernel, Customer(CustomerD, "Beta AS"));

        Assert.Equal("C-9999", StateOf(kernel, C).Number);
        Assert.Equal("C-10000", StateOf(kernel, D).Number);
    }
}
