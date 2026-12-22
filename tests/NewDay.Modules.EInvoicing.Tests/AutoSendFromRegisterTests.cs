using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, scenarios 2 (ES19–ES19d, ES20a, ES21) and decision 9: automatic sending asks the
/// copy of the receiver register, never the operator, and never sends to a buyer whose country is unknown.
/// </summary>
public sealed class AutoSendFromRegisterTests
{
    private const string Listed = "10000001";
    private const string NotListed = "10000009";

    /// <summary>Auto-send on, one invoice to a customer posted, and a register channel; the copy holds <see cref="Listed"/> unless it was never synced.</summary>
    private static async Task<(SendRig Rig, RegisterChannel Channel)> PostedToAsync(CreateCustomer customer, bool synced = true, string environment = EInvoiceEnvironments.Local)
    {
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), customer, InvoiceTo(customer.CustomerId));
        var channel = new RegisterChannel(clock, environment);
        var rig = new SendRig(kernel, clock, channel);
        if (synced)
        {
            await rig.GivenRegisterAsync(Listed);
        }

        return (rig, channel);
    }

    /// <summary>The posting of SI-1 is <see cref="EInvoiceOutcomeKind.NotAReceiver"/>: nothing recorded, nothing waits, the operator is not asked.</summary>
    private static async Task AssertNotAReceiverAsync(SendRig rig, RegisterChannel channel)
    {
        var logged = rig.Kernel.Log.Count;

        Assert.Equal(EInvoiceOutcomeKind.NotAReceiver, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);

        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Null(OutboundState(rig.Kernel));
        Assert.Empty(await rig.RowsAsync());
        AssertOperatorNotAsked(channel);
        Assert.Empty(channel.Sends);
    }

    private static void AssertOperatorNotAsked(RegisterChannel channel)
    {
        Assert.Empty(channel.Checks); // IsReceiverAsync is never called on a channel with a register
        Assert.Equal(0, channel.Lists); // the send worker never syncs (decision 8)
    }

    /// <summary>The register was asked about a buyer of this country (it may be asked more than once; it is pure).</summary>
    private static void AssertAskedAbout(RegisterChannel channel, string country)
    {
        Assert.NotEmpty(channel.Asked);
        Assert.All(channel.Asked, buyer => Assert.Equal(country, buyer.Address?.CountryCode));
    }

    /// <summary>SI-1's auto-send was refused because the buyer's country is unknown, and the document shows it.</summary>
    private static async Task AssertRefusedForCountryAsync(SendRig rig, RegisterChannel channel)
    {
        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);

        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        var problem = Assert.Single(refused.Problems);
        Assert.Equal((Si, "SI-1", BuyerCountryMissing, BuyerCountryMissingText), (refused.DocumentType, refused.DocumentNo, problem.Code, problem.Message));
        var view = await ViewAsync(rig.Kernel);
        Assert.Equal(("refused", 0), (view.Status, view.Attempts.Count));
        var shown = Assert.Single(view.Problems);
        Assert.Equal((BuyerCountryMissing, BuyerCountryMissingText), (shown.Code, shown.Message));
        Assert.Empty(Logged<EInvoiceSendRequested>(rig.Kernel));
        Assert.Empty(await rig.RowsAsync());
        AssertOperatorNotAsked(channel);
        Assert.Empty(channel.Sends);
    }

    // ---- ES19: the copy decides -----------------------------------------------------------------------------------

    [Fact]
    public async Task ES19_a_buyer_in_the_copy_is_sent_to_and_one_who_is_not_is_no_receiver()
    {
        // [SCENARIO] ES19: C is in the copy, B is not; the operator is asked about neither.
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(
            clock,
            SetUp(autoSend: true),
            Customer(Buyer1, "Acme", Listed, country: Home),
            Customer(Buyer2, "Beta", NotListed, country: Home),
            InvoiceTo(Buyer1),
            InvoiceTo(Buyer2));
        var channel = new RegisterChannel(clock) { Listed = [Listed, NotListed] }; // the operator's own list has moved on since the sync
        var rig = new SendRig(kernel, clock, channel);
        await rig.GivenRegisterAsync(Listed);

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(kernel, "SI-1"))).Kind);
        var logged = kernel.Log.Count;
        Assert.Equal(EInvoiceOutcomeKind.NotAReceiver, (await rig.DeliverAsync(Posting(kernel, "SI-2"))).Kind);

        Assert.Equal(logged, kernel.Log.Count);
        Assert.Null(OutboundState(kernel, "SI-2"));
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(["SI-1"], channel.SentNumbers);
        AssertOperatorNotAsked(channel);
    }

    [Fact]
    public async Task ES19_the_copy_of_another_environment_does_not_count()
    {
        // [SCENARIO] ES19 with decision 2: the buyer is on the test service's list; the live list was never fetched, so
        // the posting waits for it instead of being sent.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Acme", Listed, country: Home), synced: false, environment: EInvoiceEnvironments.Live);
        await rig.Receivers.ReplaceAsync(channel.Code, EInvoiceEnvironments.Test, [Listed], Start, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);
        Assert.Empty(Logged<EInvoiceSendRequested>(rig.Kernel));
        Assert.Empty(channel.Calls);
    }

    [Fact]
    public async Task ES19a_a_customer_abroad_with_a_listed_number_is_no_receiver()
    {
        // [SCENARIO] ES19a: a company abroad has the number of one of ours.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta ApS", Listed, country: Abroad));

        await AssertNotAReceiverAsync(rig, channel);
    }

    [Fact]
    public async Task ES19a_a_customer_abroad_with_an_eleven_digit_number_is_no_receiver()
    {
        // [SCENARIO] ES19a. The number is on the list as well: what decides is that the register does not reach the country.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Gamma SIA", "40003000000", country: ThirdCountry));
        await rig.GivenRegisterAsync(Listed, "40003000000");

        await AssertNotAReceiverAsync(rig, channel);
    }

    [Fact]
    public async Task ES19a_a_number_written_with_a_space_is_found()
    {
        // [SCENARIO] ES19a
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta AS", "1000 0001", country: Home));

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        AssertOperatorNotAsked(channel);
    }

    [Fact]
    public async Task ES19a_the_number_the_register_would_list_is_looked_up_not_the_one_on_the_invoice()
    {
        // [SCENARIO] ES19a on a posting from before customer numbers were stored without spaces: the snapshot still says
        // "1000 0001". The register says which number it would list for this buyer (NumberOf).
        var clock = new TestClock(Start);
        var kernel = OldPostings.Kernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Beta AS", Listed, country: Home), snapshot => snapshot with { RegistrationNumber = "1000 0001" });
        var channel = new RegisterChannel(clock);
        var rig = new SendRig(kernel, clock, channel);
        await rig.GivenRegisterAsync(Listed);

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(kernel))).Kind);
        AssertOperatorNotAsked(channel);
    }

    [Fact]
    public async Task ES19a_the_register_is_told_the_country_also_when_the_customer_has_no_address()
    {
        // [SCENARIO] Decision 9: NumberOf gets a buyer "whose address has the country". This customer is on the list, so its
        // invoice must not pass silently as "not a receiver": the send is tried, and refused for the missing address (N35).
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta AS", Listed, country: Home, address: null));

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);

        AssertAskedAbout(channel, Home);
        Assert.Contains(Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel)).Problems, p => p.Rule == "BR-10");
    }

    [Fact]
    public async Task ES19b_the_country_comes_from_the_vat_number_when_the_customer_has_none()
    {
        // [SCENARIO] ES19b
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta ApS", Listed, vatNumber: Abroad + "12345678"));

        await AssertNotAReceiverAsync(rig, channel);
        AssertAskedAbout(channel, Abroad);
    }

    // ---- ES19c: the buyer's country is unknown -------------------------------------------------------------------------

    [Fact]
    public async Task ES19c_a_listed_buyer_without_a_country_is_refused_and_the_document_says_why()
    {
        // [SCENARIO] ES19c, the first customer.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta", Listed));

        await AssertRefusedForCountryAsync(rig, channel);
    }

    [Fact]
    public async Task ES19c_a_vat_number_without_a_prefix_says_nothing_about_the_country()
    {
        // [SCENARIO] ES19c with decision 9: unknown is "neither a country of two capital letters nor a VAT number with a prefix".
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta", Listed, vatNumber: "123456789"));

        await AssertRefusedForCountryAsync(rig, channel);
    }

    [Fact]
    public async Task ES19c_a_country_that_is_not_two_capital_letters_is_no_country()
    {
        // [SCENARIO] ES19c with ES21a's old snapshot, whose country is a word.
        var clock = new TestClock(Start);
        var kernel = OldPostings.Kernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Beta", Listed, country: Abroad), snapshot => snapshot with { CountryCode = "Taani" });
        var channel = new RegisterChannel(clock);
        var rig = new SendRig(kernel, clock, channel);
        await rig.GivenRegisterAsync(Listed);

        await AssertRefusedForCountryAsync(rig, channel);
    }

    [Fact]
    public async Task ES19c_without_a_country_a_buyer_who_is_not_listed_or_has_no_number_shows_no_error()
    {
        // [SCENARIO] ES19c, the second customer and the private person.
        var (notListed, channel) = await PostedToAsync(Customer(Buyer1, "Beta", NotListed));
        await AssertNotAReceiverAsync(notListed, channel);

        var (person, personChannel) = await PostedToAsync(Customer(Buyer1, "Mari Maasikas", null, naturalPerson: true));
        await AssertNotAReceiverAsync(person, personChannel);
    }

    [Fact]
    public async Task ES19c_an_invoice_a_person_sent_before_the_subscriber_came_to_it_is_not_refused()
    {
        // [SCENARIO] ES19c with ES24: a person posts and sends at once, so the request is there when the subscriber gets
        // the posting. The attempt stands; the document is not shown as refused.
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Beta", Listed), InvoiceTo(Buyer1), Send());
        var channel = new RegisterChannel(clock);
        var rig = new SendRig(kernel, clock, channel);
        await rig.GivenRegisterAsync(Listed);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await rig.DeliverAsync(Posting(kernel))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(kernel))).Kind);

        Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Equal((OutboundEInvoiceStatus.Sent, 1), (OutboundState(kernel)!.Status, OutboundState(kernel)!.Attempts.Count));
    }

    [Fact]
    public async Task ES19c_before_the_first_sync_a_buyer_without_a_country_waits_like_any_other()
    {
        // [SCENARIO] The order of decision 9: the steps are the same with the company's own country, so without a copy the
        // posting waits; when the copy comes and has the number, it is refused.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta", Listed), synced: false);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(rig.Kernel));

        await rig.GivenRegisterAsync(Listed);
        rig.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Equal(BuyerCountryMissing, Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel)).Problems).Code);
        Assert.Empty(await rig.RowsAsync());
        AssertOperatorNotAsked(channel);
    }

    [Fact]
    public async Task ES19d_a_person_sends_the_refused_one_and_the_customers_country_helps_from_the_next_invoice_on()
    {
        // [SCENARIO] ES19d
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta", Listed));
        await AssertRefusedForCountryAsync(rig, channel);
        RunOk(rig.Kernel, new UpdateCustomer(Id(), Buyer1, CountryCode: Optional.Of(Home)));
        RunOk(rig.Kernel, InvoiceTo(Buyer1));

        // No attempt was made, so no reason is needed (N35); SI-1's posted snapshot still has no country, so it warns.
        var byHand = RunOk(rig.Kernel, Send("SI-1"));
        Assert.Equal(CountryWarning, Warnings(byHand));
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-2"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);
        Assert.Equal(["SI-1", "SI-2"], channel.SentNumbers);
    }

    // ---- ES20a, ES21 ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES20a_a_buyer_the_register_cannot_reach_does_not_wait_for_the_first_sync()
    {
        // [SCENARIO] ES20a
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta ApS", Listed, country: Abroad), synced: false);

        await AssertNotAReceiverAsync(rig, channel);
    }

    [Fact]
    public async Task ES20_a_worker_without_a_store_has_no_list_yet_and_does_not_ask_the_operator_instead()
    {
        // [SCENARIO] ES20 for "Without a store they use an in-memory one" (public signatures): it is empty, so never synced.
        var (rig, channel) = await PostedToAsync(Customer(Buyer1, "Beta", Listed, country: Home), synced: false);
        var worker = new EInvoiceOutboundWorker(rig.Kernel, rig.Kernel, rig.Content, EInvoiceProviders.Of(AllModules()), [channel], Tenant, NoPdf with { Time = rig.Clock });

        await Assert.ThrowsAsync<EInvoiceReceiversUnknownException>(() => worker.HandleAsync(Posting(rig.Kernel), Ct));

        Assert.Null(OutboundState(rig.Kernel));
        AssertOperatorNotAsked(channel);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES21_a_persons_send_goes_to_the_operator_whatever_the_copy_says(bool synced)
    {
        // [SCENARIO] ES21: B is not in the copy (or there is none yet); the operator decides, and says no (N26).
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer2, "Beta", NotListed, country: Home), InvoiceTo(Buyer2), Send());
        var channel = new RegisterChannel(clock) { Reject = _ => new EInvoiceProblem(EInvoiceErrors.ReceiverNotRegistered, "Beta is not in the receiver register.") };
        var rig = new SendRig(kernel, clock, channel);
        if (synced)
        {
            await rig.GivenRegisterAsync(Listed);
        }

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(kernel))).Kind);

        Assert.Equal(["SI-1"], channel.SentNumbers);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(kernel));
        Assert.Equal((EInvoiceErrors.ReceiverNotRegistered, "Beta is not in the receiver register."), (failed.Code, failed.Message));
        AssertOperatorNotAsked(channel);
    }

    // ---- The invariant "no stranger" --------------------------------------------------------------------------------

    private static readonly Gen<(string? Number, string? Vat, string? Country)> AnyBuyer = Gen.Select(
        Gen.OneOf<string?>(Listed, NotListed, null),
        Gen.OneOf<string?>(null, Home + "100000001", Abroad + "12345678"),
        Gen.OneOf<string?>(null, Home, Abroad, "Taani"));

    /// <summary>The buyer's country by decision 9a, or null when it is unknown.</summary>
    private static string? KnownCountry(string? vat, string? country) =>
        country is { Length: 2 } && country.All(char.IsAsciiLetterUpper) ? country : vat?[..2];

    [Fact]
    public void No_stranger_an_automatic_send_or_an_agents_send_never_goes_to_a_buyer_whose_country_is_unknown()
    {
        // [INVARIANT] "On a channel with a register no automatic send goes to a buyer whose country is unknown. On any
        // channel no agent's send does, and the country in an e-invoice is never the company's own when the snapshot has
        // another." For any buyer, on both kinds of channel, sent automatically, by an agent and by a person.
        Gen.Select(AnyBuyer, Gen.Bool).Sample(
            (buyer, register) =>
            {
                var clock = new TestClock(Start);
                var kernel = OldPostings.Kernel(
                    clock,
                    SetUp(autoSend: true),
                    Customer(Buyer1, "Beta", buyer.Number, buyer.Vat, country: Home),
                    snapshot => snapshot with { CountryCode = buyer.Country });
                var known = KnownCountry(buyer.Vat, buyer.Country);
                var channel = register ? new RegisterChannel(clock) : new SeamChannel(clock);
                var rig = new SendRig(kernel, clock, channel);
                rig.GivenRegisterAsync(Listed).GetAwaiter().GetResult();

                // By an agent, simulated only, so the automatic send is still the first attempt.
                var agent = kernel.Simulate(Agent, CommandPlan.Of(Send()));
                Assert.Equal(known is null, agent.Errors.Any(e => e.Code == EInvoiceErrors.NeedsPerson && e.Field == "documentNo"));
                Assert.Equal(known is not null, agent.Succeeded);

                var outcome = rig.DeliverAsync(Posting(kernel)).GetAwaiter().GetResult().Kind;
                var reached = buyer.Number is not null && (known ?? Home) == Home;
                var expected = !register ? EInvoiceOutcomeKind.Requested
                    : !reached || buyer.Number != Listed ? EInvoiceOutcomeKind.NotAReceiver
                    : known is null ? EInvoiceOutcomeKind.AutoSendRefused
                    : EInvoiceOutcomeKind.Requested;
                Assert.Equal(expected, outcome);
                Assert.Equal(expected == EInvoiceOutcomeKind.Requested ? 1 : 0, Logged<EInvoiceSendRequested>(kernel).Count);

                if (outcome != EInvoiceOutcomeKind.Requested)
                {
                    // By an agent for real, then by a person.
                    Assert.Equal(known is not null, Run(kernel, Send(), Agent).Committed);
                    if (known is null)
                    {
                        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
                        Assert.Equal(CountryWarning, Warnings(RunOk(kernel, Send())));
                    }
                }

                Assert.Equal(known ?? Home, Assert.Single(Logged<EInvoiceSendRequested>(kernel)).Invoice.Buyer.Address!.CountryCode);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 60,
            threads: 1);
    }
}

/// <summary>Postings whose party snapshot was written by an earlier version of New Day.</summary>
internal static class OldPostings
{
    /// <summary>
    /// A company with one posted invoice SI-1 to <paramref name="customer"/> whose snapshot of the customer is changed: every
    /// event of a real posting is put into the log of another company as it was, except for that snapshot.
    /// </summary>
    public static InMemoryKernel Kernel(TestClock clock, SetUpEInvoicing setUp, CreateCustomer customer, Func<Finance.PartySnapshot, Finance.PartySnapshot> snapshot)
    {
        var source = NewCompanyKernel(clock, setUp, customer, InvoiceTo(customer.CustomerId));
        var posting = Posting(source).CommandId;
        var kernel = NewCompanyKernel(clock, setUp, customer);
        foreach (var recorded in source.Log.Where(e => e.CommandId == posting))
        {
            kernel.Seed(recorded.Stream, recorded.Event is SalesInvoicePosted invoice ? invoice with { Customer = snapshot(invoice.Customer!) } : recorded.Event);
        }

        return kernel;
    }
}
