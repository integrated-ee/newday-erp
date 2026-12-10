using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P26–P33, customers: a registration or VAT number another customer has is
/// saved with a warning naming that customer (its number, name and id), never refused; numbers compare ignoring case,
/// spaces and <c>. - /</c>; a party is not its own duplicate; customers and vendors are separate; a refused step has
/// no warnings; simulate shows exactly the warnings execute gives (checked by <see cref="PartyKit.Run"/>).
/// </summary>
public sealed class CustomerDuplicateTests
{
    private const string SaareKala = "Saare Kala OÜ";

    private static TypedError Only(ExecutionResult result, string code) => Assert.Single(result.Warnings, w => w.Code == code);

    private static void AssertNames(TypedError warning, string number, string name, Guid customer)
    {
        Assert.NotNull(warning.Args);
        Assert.Equal(number, warning.Args!["number"]);
        Assert.False(warning.Args.ContainsKey("name"), "A warning names the other customer by number only (review of #248, decision 4).");
        _ = name;
        Assert.Equal(customer.ToString("D"), warning.Args["customerId"]);
    }

    [Fact]
    public void P26_a_customer_with_another_customers_registration_and_vat_number_is_saved_with_two_warnings_naming_it()
    {
        // [SCENARIO] P26 (the QA finding of #248): the duplicate is saved exactly as it would be without the other customer,
        // and the result says who already has each number.
        var kernel = Books(NewCustomer());
        var alone = Books().Simulate(TestContexts.Default, CommandPlan.Of(Customer(CustomerD, SaareKala, "10000001", "EE100000001")));

        var result = Ok(kernel, Customer(CustomerD, SaareKala, "10000001", "EE100000001"));

        Assert.Equal(2, result.Warnings.Count);
        var registration = Only(result, SalesErrors.CustomerDuplicateRegistrationNumber);
        Assert.Equal(("registrationNumber", "unique-registration-number"), (registration.Field, registration.Rule));
        AssertNames(registration, "C-0001", CustomerName, CustomerC);
        var vat = Only(result, SalesErrors.CustomerDuplicateVatNumber);
        Assert.Equal(("vatNumber", "unique-vat-number"), (vat.Field, vat.Rule));
        AssertNames(vat, "C-0001", CustomerName, CustomerC);
        Assert.Null(vat.Suggestion);
        Assert.DoesNotContain(CustomerName, vat.Message, StringComparison.Ordinal); // the caller may not read customer C (decision 4)
        Assert.Contains("C-0001", vat.Message, StringComparison.Ordinal);

        // A warning never changes what is saved: the same record as without customer C, apart from the number drawn.
        var saved = StateOf(kernel, D);
        Assert.Equal("C-0002", saved.Number);
        Assert.Equal(Json(Assert.IsType<CustomerState>(Assert.Single(alone.Records).State) with { Number = "C-0002" }), Json(saved));
        Assert.True(result.Committed);
    }

    [Theory]
    [InlineData("ee 100-000-001")]
    [InlineData("EE.100.000.001")]
    [InlineData("ee100000001")]
    [InlineData("EE 100 000 001")]
    [InlineData("EE100/000/001")]
    public void P27_numbers_are_compared_ignoring_case_spaces_dots_dashes_and_slashes(string vat)
    {
        var kernel = Books(NewCustomer());

        var result = Ok(kernel, Customer(CustomerD, SaareKala, vatNumber: vat));

        AssertNames(Assert.Single(result.Warnings, w => w.Code == SalesErrors.CustomerDuplicateVatNumber), "C-0001", CustomerName, CustomerC);
        Assert.Equal(vat, StateOf(kernel, D).VatNumber);
    }

    [Fact]
    public void P27_a_different_number_is_no_duplicate()
    {
        var result = Ok(Books(NewCustomer()), Customer(CustomerD, SaareKala, "10000009", "EE100000009"));

        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void P28_every_other_customer_with_the_number_is_named_in_number_order()
    {
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS", vatNumber: "EE100000001"));

        var result = Ok(kernel, Customer(CustomerE, SaareKala, vatNumber: "EE100000001"));

        var warnings = result.Warnings.Where(w => w.Code == SalesErrors.CustomerDuplicateVatNumber).ToArray();
        Assert.Equal(new[] { "C-0001", "C-0002" }, warnings.Select(w => w.Args!["number"]).ToArray());
        Assert.Equal(new[] { CustomerC.ToString("D"), CustomerD.ToString("D") }, warnings.Select(w => w.Args!["customerId"]).ToArray());
        Assert.DoesNotContain(result.Warnings, w => w.Code == SalesErrors.CustomerDuplicateRegistrationNumber);
    }

    [Fact]
    public void P29_a_customer_is_not_its_own_duplicate_and_an_unchanged_number_is_not_checked_again()
    {
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS", vatNumber: "EE100000001"));

        Assert.Empty(Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ")).Warnings);
        Assert.Empty(Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Holding OÜ", VatNumber: Optional.Of("EE100000001"), RegistrationNumber: Optional.Of("10000001"))).Warnings);
        Assert.Empty(Ok(kernel, new UpdateCustomer(Id(), CustomerD, VatNumber: Optional.Of("ee 100000001"), City: Optional.Of("Tartu"))).Warnings);
    }

    [Fact]
    public void P30_an_update_that_gives_a_customer_another_customers_number_is_saved_with_the_warning()
    {
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS"));

        var result = Ok(kernel, new UpdateCustomer(Id(), CustomerD, VatNumber: Optional.Of("EE100000001")));

        AssertNames(Only(result, SalesErrors.CustomerDuplicateVatNumber), "C-0001", CustomerName, CustomerC);
        Assert.Equal(("EE100000001", 2L), (StateOf(kernel, D).VatNumber, StateOf(kernel, D).Version));
    }

    [Fact]
    public void P31_a_customer_whose_number_changed_or_was_cleared_no_longer_counts()
    {
        var kernel = Books(
            NewCustomer(),
            Customer(CustomerD, "Beta AS", "10000001", "EE100000001"),
            new UpdateCustomer(Id(), CustomerD, VatNumber: Optional.Of("EE100000009"), RegistrationNumber: Optional.Clear<string?>()));

        var result = Ok(kernel, Customer(CustomerE, SaareKala, "10000001", "EE100000001"));

        AssertNames(Only(result, SalesErrors.CustomerDuplicateVatNumber), "C-0001", CustomerName, CustomerC);
        AssertNames(Only(result, SalesErrors.CustomerDuplicateRegistrationNumber), "C-0001", CustomerName, CustomerC);
        var e = Ok(kernel, Customer(Guid.NewGuid(), "Delta OÜ", vatNumber: "EE100000009"));
        AssertNames(Only(e, SalesErrors.CustomerDuplicateVatNumber), "C-0002", "Beta AS", CustomerD);
    }

    [Fact]
    public void P31_a_renamed_customer_is_still_named_by_its_number_and_id()
    {
        var kernel = Books(NewCustomer(), new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));

        var result = Ok(kernel, Customer(CustomerD, SaareKala, vatNumber: "EE100000001"));

        AssertNames(Only(result, SalesErrors.CustomerDuplicateVatNumber), "C-0001", "Acme Group OÜ", CustomerC);
    }

    [Fact]
    public void P32_a_vendor_with_the_vat_number_is_no_duplicate_of_a_customer()
    {
        // [SCENARIO] P32: one business is often both; customers and vendors are compared separately.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new FinanceModule(), new SalesModule(), new PurchasingModule(), new Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule()]));
        Given(kernel, TestContexts.Default,
            NewCompany(), ApplyPack(),
            new CreateVendor(Id(), Guid.NewGuid(), "Acme Supplies OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", VatTreatment: PartyVatTreatment.Domestic));

        var result = Ok(kernel, NewCustomer());

        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void P33_a_refused_step_carries_no_warnings()
    {
        var kernel = Books(NewCustomer());

        Refused(kernel, SalesErrors.CustomerInvalidEmail, "email", Customer(CustomerD, SaareKala, "10000001", "EE100000001", email: "arved"));
    }

    [Fact]
    public void The_warning_of_a_step_stays_with_that_step_of_a_plan()
    {
        // Decision 4: warnings are per step. In one plan, D duplicates C (created by the step before) and E is clean.
        var kernel = Books();

        var result = Ok(kernel, NewCustomer(), Customer(CustomerD, SaareKala, vatNumber: "EE100000001"), Customer(CustomerE, "Gamma AS", vatNumber: "EE100000009"));

        Assert.Equal(new[] { 0, 1, 0 }, result.Steps.Select(s => s.Warnings.Count).ToArray());
        AssertNames(Assert.Single(result.Steps[1].Warnings), "C-0001", CustomerName, CustomerC);
    }

    [Fact]
    public void A_customer_without_a_number_is_named_without_one()
    {
        // Decision 4: arg number is left out when the other customer has none (stored before numbers existed).
        var kernel = Books(NewCustomer(), new StripCustomerNumber(Id(), CustomerC), new UpdateCustomer(Id(), CustomerC, Name: "Acme OÜ (old)"));

        var result = Ok(kernel, Customer(CustomerD, SaareKala, vatNumber: "EE100000001"));

        var warning = Only(result, SalesErrors.CustomerDuplicateVatNumber);
        Assert.False(warning.Args!.ContainsKey("number"));
        Assert.False(warning.Args.ContainsKey("name"));
        Assert.Equal(CustomerC.ToString("D"), warning.Args["customerId"]);
    }
}
