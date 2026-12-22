using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, scenarios ES21a–ES21d and decision 9a: the buyer's country in the e-invoice, and
/// who may send when it is unknown.
/// </summary>
public sealed class BuyerCountryTests
{
    private const string Number = "10000001";

    private static readonly CommandContext Plugin = Person with { Actor = new Actor("test-plugin", ActorKind.Plugin), OnBehalfOf = null };

    /// <summary>ES21b's first customer: a number, an address, no country and no VAT number.</summary>
    private static CreateCustomer Unknown() => Customer(Buyer1, "Beta", Number);

    /// <summary>ES21b's second customer: the country is in the VAT number.</summary>
    private static CreateCustomer ByVatNumber() => Customer(Buyer1, "Beta", Number, vatNumber: Abroad + "12345678");

    /// <summary>The same with the one VAT prefix that is not its country's code (the shared data of EInvoiceModelTests).</summary>
    private static CreateCustomer ByOddVatNumber() => Customer(Buyer1, "Beta", Number, vatNumber: "EL094259216");

    /// <summary>ES21b's third customer: the country is on the customer.</summary>
    private static CreateCustomer ByCountry() => Customer(Buyer1, "Beta", Number, country: Abroad);

    private static Scenario PostedTo(CreateCustomer customer) =>
        Scenario.For(AllModules()).GivenExecutedAs(TestContexts.SignedInNow, Company0(SetUp(), customer, InvoiceTo(customer.CustomerId)));

    private static CommandContext Sender(string kind) => kind switch
    {
        "agent" => Agent,
        "plugin" => Plugin,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // ---- ES21a: which country -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("DK", null, "EE", "DK")]
    [InlineData("DK", "DE811569869", "EE", "DK")] // the snapshot comes before the VAT number
    [InlineData(null, "DE811569869", "EE", "DE")]
    [InlineData(null, "EL094259216", "EE", "GR")] // the one prefix that is not its country's code
    [InlineData(null, null, "EE", "EE")]
    [InlineData("", null, "LV", "LV")]
    [InlineData("Taani", null, "EE", "EE")]
    [InlineData("Taani", "DE811569869", "EE", "DE")]
    [InlineData("dk", null, "EE", "EE")] // two capital letters
    [InlineData("D1", null, "EE", "EE")]
    [InlineData("DNK", null, "EE", "EE")]
    public void ES21a_the_builder_takes_the_snapshots_country_then_the_vat_prefix_then_the_companys(string? snapshot, string? vat, string company, string expected)
    {
        // [SCENARIO] ES21a, decision 9a, through the pure builder.
        var document = EInvoiceModelTests.V1Document();
        document = document with { Customer = document.Customer with { VatNumber = vat } };

        var model = EInvoiceBuilder.FromInvoice(document, EInvoiceModelTests.Context() with { SellerCountry = company, BuyerCountry = snapshot });

        Assert.Equal(expected, model.Buyer.Address!.CountryCode);
        Assert.Equal(company, model.Seller.Address!.CountryCode);
    }

    [Fact]
    public void ES21a_a_customers_country_is_in_the_e_invoice_and_brings_no_warning()
    {
        // [SCENARIO] ES21a, the first customer. The rule for the electronic address does not change (decision 9a).
        var result = PostedTo(ByCountry()).When(Send());

        var buyer = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer;
        Assert.Equal(new EInvoiceAddress("Harbour street 1", null, null, Abroad), buyer.Address);
        Assert.Equal(new EInvoiceElectronicAddress("0191", Number), buyer.ElectronicAddress);
        Assert.Empty(result.Executed.Warnings);
        Assert.Empty(result.Simulated.Warnings);
    }

    [Fact]
    public void ES21a_a_customer_without_a_country_is_named_with_the_companys_and_the_person_is_warned()
    {
        // [SCENARIO] ES21a, the second customer.
        var result = PostedTo(Unknown()).When(Send());

        Assert.Equal(Home, OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer.Address!.CountryCode);
        Assert.Equal(CountryWarning, Warnings(result.Executed));
    }

    [Fact]
    public void ES21a_an_old_snapshot_with_a_country_in_words_counts_as_unknown()
    {
        // [SCENARIO] ES21a, the third: posted before New Day took country codes only.
        var kernel = OldPostings.Kernel(new TestClock(Start), SetUp(), ByCountry(), snapshot => snapshot with { CountryCode = "Taani" });

        var result = RunOk(kernel, Send());

        Assert.Equal(Home, OneEvent<EInvoiceSendRequested>(result).Invoice.Buyer.Address!.CountryCode);
        Assert.Equal(CountryWarning, Warnings(result));
    }

    [Fact]
    public void ES21a_a_credit_note_names_the_country_of_its_own_snapshot()
    {
        // [SCENARIO] ES21a for a credit memo: the rule is the same for both documents.
        var result = PostedTo(ByCountry()).GivenExecuted(CreditSi1()).When(Send("SC-1", Sc));

        Assert.Equal(Abroad, OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer.Address!.CountryCode);
        Assert.Empty(result.Executed.Warnings);
    }

    // ---- ES21b: a person ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES21b_a_person_may_send_without_a_country_and_is_warned_each_time()
    {
        // [SCENARIO] ES21b: simulate, commit, and the same command again.
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(clock, SetUp(), Unknown(), InvoiceTo(Buyer1));
        var rig = new SendRig(kernel, clock, new SeamChannel(clock));
        var plan = CommandPlan.Of(Send());
        var logged = kernel.Log.Count;

        var simulated = kernel.Simulate(Person, plan);
        Assert.True(simulated.Succeeded);
        Assert.Equal(CountryWarning, Warnings(simulated));
        Assert.Equal(logged, kernel.Log.Count);
        Assert.Empty(rig.Channel.Calls);

        var committed = kernel.Execute(Person, plan);
        Assert.True(committed.Committed);
        Assert.Equal(CountryWarning, Warnings(committed));

        var again = kernel.Execute(Person, plan);
        Assert.True(again.Duplicate);
        Assert.Equal(CountryWarning, Warnings(again));
        Assert.Single(Logged<EInvoiceSendRequested>(kernel));

        // The warning has no arguments, and the audit keeps it with the command.
        Assert.Null(Assert.Single(committed.Warnings).Args);
        Assert.Equal(BuyerCountryMissing, Assert.Single(Assert.Single(kernel.Audit, a => a.CommandId == plan.Commands[0].CommandId).Warnings).Code);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(kernel))).Kind);
    }

    private static (CreateCustomer Customer, string Country) Known(string by) => by switch
    {
        "country" => (ByCountry(), Abroad),
        "vat number" => (ByVatNumber(), Abroad),
        "odd vat prefix" => (ByOddVatNumber(), "GR"),
        _ => throw new ArgumentOutOfRangeException(nameof(by)),
    };

    [Theory]
    [InlineData("country")]
    [InlineData("vat number")]
    [InlineData("odd vat prefix")]
    public void ES21b_a_known_country_brings_no_warning(string by)
    {
        // [SCENARIO] ES21b, the other two customers.
        var (customer, country) = Known(by);
        var result = PostedTo(customer).When(Send());

        Assert.Equal(country, OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer.Address!.CountryCode);
        Assert.Empty(result.Executed.Warnings);
        Assert.Empty(result.Simulated.Warnings);
    }

    [Fact]
    public void ES21b_a_credit_note_to_a_customer_without_a_country_warns_too()
    {
        // [SCENARIO] ES21b for a credit memo.
        var result = PostedTo(Unknown()).GivenExecuted(CreditSi1()).When(Send("SC-1", Sc));

        Assert.Equal(CountryWarning, Warnings(result.Executed));
        Assert.Equal(CountryWarning, Warnings(result.Simulated));
    }

    // ---- ES21c: an agent or a plugin -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("agent", "SI-1")]
    [InlineData("plugin", "SI-1")]
    [InlineData("agent", "SC-1")]
    public void ES21c_an_agent_or_a_plugin_may_not_send_without_a_country(string sender, string number)
    {
        // [SCENARIO] ES21c: the DSL simulates and commits; a person has to check who the customer is.
        var type = number.StartsWith("SC", StringComparison.Ordinal) ? Sc : Si;
        var result = PostedTo(Unknown()).GivenExecutedAs(Person, CreditSi1()).As(Sender(sender)).When(Send(number, type));

        result.ThenRefused(EInvoiceErrors.NeedsPerson, "documentNo");
        Assert.Single(result.Executed.Errors);
        Assert.Empty(Logged<EInvoiceSendRequested>(result.Kernel));
        Assert.Null(OutboundState(result.Kernel, number, type));
    }

    [Theory]
    [InlineData("agent", "country")]
    [InlineData("agent", "vat number")]
    [InlineData("agent", "odd vat prefix")]
    [InlineData("plugin", "country")]
    public void ES21c_with_a_known_country_they_send_as_today(string sender, string by)
    {
        // [SCENARIO] ES21c, the other two customers.
        var (customer, country) = Known(by);
        var result = PostedTo(customer).As(Sender(sender)).When(Send());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal(country, OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer.Address!.CountryCode);
        Assert.Empty(result.Executed.Warnings);
    }

    [Fact]
    public void ES21c_every_refusal_that_exists_today_comes_first()
    {
        // [SCENARIO] Decision 9a: "checked after every refusal that exists today". An agent that would be refused anyway
        // learns the reason it is refused for today, not that a person is needed.
        AssertOnly(EInvoiceErrors.UnknownDocument, PostedTo(Unknown()).As(Agent).When(Send("SI-9")));
        AssertOnly(EInvoiceErrors.SendPending, PostedTo(Unknown()).GivenExecutedAs(Person, Send()).As(Agent).When(Send(reason: "again")));
        AssertOnly(EInvoiceErrors.ReasonRequired, PostedTo(Unknown()).GivenExecutedAs(Person, Send(), SetupAndSendTests.Sent(1)).As(Agent).When(Send()));

        // Rules of the model: no address (BR-10), and a VAT number without a prefix (BR-CO-09), which says no country either.
        AssertOnly(EInvoiceErrors.BusinessRule, PostedTo(Customer(Buyer1, "Beta", Number, address: null)).As(Agent).When(Send()));
        AssertOnly(EInvoiceErrors.BusinessRule, PostedTo(Customer(Buyer1, "Beta", Number, vatNumber: "123456789")).As(Agent).When(Send()));

        static void AssertOnly(string code, ScenarioResult result)
        {
            Assert.Equal([code], result.Executed.Errors.Select(e => e.Code).Distinct());
            Assert.Equal([code], result.Simulated.Errors.Select(e => e.Code).Distinct());
        }
    }

    [Fact]
    public void ES21c_an_agents_resend_with_a_reason_still_needs_a_person()
    {
        // [SCENARIO] ES21c on a second attempt: a person sent the first one; that says nothing about the next.
        PostedTo(Unknown()).GivenExecutedAs(Person, Send(), SetupAndSendTests.Sent(1)).As(Agent).When(Send(reason: "Buyer lost it"))
            .ThenRefused(EInvoiceErrors.NeedsPerson, "documentNo");
    }

    // ---- ES21d: the system, on a channel without a register ------------------------------------------------------------------

    [Fact]
    public async Task ES21d_a_channel_without_a_register_still_sends_automatically_without_a_warning()
    {
        // [SCENARIO] ES21d
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Unknown(), InvoiceTo(Buyer1));
        var channel = new SeamChannel(clock);
        var rig = new SendRig(kernel, clock, channel);

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(kernel))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(kernel))).Kind);

        var send = Assert.Single(kernel.Audit, a => a.Command is SendEInvoice);
        Assert.Equal(ActorKind.System, send.Actor.Kind);
        Assert.Empty(send.Warnings);
        Assert.Equal(["SI-1"], channel.SentNumbers);

        // Asked as today: the country of this buyer is not known, so the channel is not told one.
        Assert.True(string.IsNullOrEmpty(Assert.Single(channel.Checks).Buyer.Address?.CountryCode));
    }

    [Theory]
    [InlineData("country")]
    [InlineData("vat number")]
    [InlineData("odd vat prefix")]
    public async Task ES21d_a_channel_without_a_register_is_told_the_buyers_country_when_it_is_known(string by)
    {
        // [SCENARIO] Decision 9: "asked with IsReceiverAsync as today, with the buyer's country when it is known". This
        // channel reaches the company's own country only, so the buyer abroad with a listed number is no receiver.
        var clock = new TestClock(Start);
        var (customer, country) = Known(by);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), customer, InvoiceTo(Buyer1));
        var channel = new SeamChannel(clock) { Receives = buyer => buyer.RegistrationNumber == Number && buyer.Address?.CountryCode is null or Home };
        var rig = new SendRig(kernel, clock, channel);

        Assert.Equal(EInvoiceOutcomeKind.NotAReceiver, (await rig.DeliverAsync(Posting(kernel))).Kind);

        var asked = Assert.Single(channel.Checks).Buyer;
        Assert.Equal((Number, country), (asked.RegistrationNumber, asked.Address?.CountryCode));
        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
    }
}
