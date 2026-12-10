using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md decision 9 (M3, N1, N3), the e-invoice half of IL13c, IL21 and IL21b:
/// <list type="bullet">
/// <item>the builder puts the line's <c>description</c> into <c>ItemName</c> and its <c>personText</c> into the sealed
/// <c>PersonItemName</c>;</item>
/// <item>the worker writes BT-153 from the display rule: <c>PersonItemName.Text</c> unless null or <c>[erased]</c>, else
/// <c>ItemName</c> (test-author erratum: the format receives the display text as <c>ItemName</c> and no
/// <c>PersonItemName</c>);</item>
/// <item>after the subject's erasure the builder leaves <c>PersonItemName</c> out (N1), and a redelivery of an attempt
/// written before the erasure resends that attempt's stored bytes (N3).</item>
/// </list>
/// SI-1 here is posted directly with caller-typed person texts (as IL19 allows); the billing reactor that produces the same
/// lines is proved in NewDay.Modules.Projects.Tests. The at-rest sealing of <c>e-invoice.send-requested</c> is a
/// PostgreSQL concern; here the key store shows what was sealed.
/// </summary>
public sealed class EInvoicePersonItemNameTests
{
    private static readonly Guid R1 = new("00000000-0000-4000-8000-0000000000a1");
    private static readonly Guid R2 = new("00000000-0000-4000-8000-0000000000a2");
    private const string Resource = "resource";
    private const string Role1 = "2026-11-02 Analüütik: Requirements workshop";
    private const string Name1 = "2026-11-02 Mari Maasikas: Requirements workshop";
    private const string Taxi = "2026-11-02 Taxi to client";
    private const string Role3 = "2026-11-03 Arendaja: Checkout page";
    private const string Name3 = "2026-11-03 Jaan Tamm: Checkout page";
    private static readonly DateTimeOffset Feb2027 = new(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);

    private static IModule[] Modules() =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(), new ProjectsModule(),
        new EInvoicingModule(), new TestProvidersModule(new TestJsonFormat()), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    /// <summary>SI-1 under name: line 1 for R1, line 2 an expense without a person, line 3 for R2.</summary>
    private static PostSalesInvoice Si1WithPersons() => new(
        Id(),
        CustomerC,
        Nov5,
        [
            Line(2m, 80.00m, Role1) with { PersonText = new LinePersonText(Resource, R1, Name1) },
            Line(1m, 18.40m, Taxi),
            Line(4m, 65.00m, Role3) with { PersonText = new LinePersonText(Resource, R2, Name3) },
        ]);

    private static (EInvoicingRig Rig, InMemoryPersonalDataKeyStore Keys) Rig(params Command[] more)
    {
        var clock = new TestClock(Start);
        var keys = new InMemoryPersonalDataKeyStore();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock, keys, new InMemoryPersonalDataErasureLog());
        Given(
            kernel,
            Person,
            Basics(
                SetUp(),
                new CreateCalendar(Id(), "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode),
                new CreateResource(Id(), R1, "Mari Maasikas", 30.00m, 80.00m, "STANDARD", "mari@dev"),
                new CreateResource(Id(), R2, "Jaan Tamm", 25.50m, 65.00m, "STANDARD"),
                Si1WithPersons()));
        Given(kernel, Person, more);
        return (new EInvoicingRig(kernel, clock), keys);
    }

    private static void EraseR1(EInvoicingRig rig)
    {
        rig.Clock.Now = Feb2027;
        var dpo = Person with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = rig.Clock.Now };
        var result = rig.Kernel.Execute(dpo, CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(Resource, R1)])));
        Assert.True(result.Committed, $"person-data.erase must commit, but got {Json(result.Errors)}");
    }

    private static EInvoiceSendRequested Requested(EInvoicingRig rig, int attempt) =>
        (EInvoiceSendRequested)rig.Logged<EInvoiceSendRequested>(r => r.Attempt == attempt).Event;

    /// <summary>The invoice lines the format was given, read back from the sent bytes.</summary>
    private static IReadOnlyList<EInvoiceLine> SentLines(EInvoiceOutboundMessage message) =>
        new TestJsonFormat().Parse(message.Content).Invoice?.Lines ?? throw new Xunit.Sdk.XunitException("The sent bytes hold no invoice.");

    [Fact]
    public async Task IL13c_send_requested_carries_the_description_as_item_name_and_the_person_text_as_person_item_name_and_bt153_shows_the_name()
    {
        // [SCENARIO] IL13c (e-invoice half)
        var (rig, keys) = Rig();
        await rig.RenderFromAsync();

        RunOk(rig.Kernel, Send());

        var lines = Requested(rig, 1).Invoice.Lines;
        Assert.Equal([Role1, Taxi, Role3], lines.Select(l => l.ItemName));
        Assert.Equal(new LinePersonText(Resource, R1, Name1), lines[0].PersonItemName);
        Assert.Null(lines[1].PersonItemName);
        Assert.Equal(new LinePersonText(Resource, R2, Name3), lines[2].PersonItemName);
        Assert.Equal(PersonalDataKeyStatus.Active, await keys.StatusAsync(Tenant, new PersonalDataSubject(Resource, R1), PersonalDataKeyKind.Document, Ct));

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(), Ct)).Kind);

        var sent = SentLines(Assert.Single(rig.Channel.Sends));
        Assert.Equal([Name1, Taxi, Name3], sent.Select(l => l.ItemName));
        Assert.All(sent, l => Assert.Null(l.PersonItemName));
    }

    [Fact]
    public void IL13c_simulating_the_send_gives_the_same_model_as_executing_it()
    {
        var (rig, _) = Rig();

        var simulated = rig.Kernel.Simulate(Person, CommandPlan.Of(Send()));
        var executed = RunOk(rig.Kernel, Send());

        Assert.Equal(
            Json(Assert.IsType<EInvoiceSendRequested>(Assert.Single(simulated.Events, e => e.Event is EInvoiceSendRequested).Event).Invoice.Lines),
            Json(Assert.IsType<EInvoiceSendRequested>(Assert.Single(executed.Events, e => e.Event is EInvoiceSendRequested).Event).Invoice.Lines));
    }

    [Fact]
    public async Task IL21b_a_first_send_after_the_erasure_commits_with_the_role_text_and_no_person_item_name_for_R1()
    {
        // [SCENARIO] IL21b, first half (N1)
        var (rig, _) = Rig();
        await rig.RenderFromAsync();
        EraseR1(rig);

        var result = Run(rig.Kernel, Send());

        Assert.True(result.Committed, Json(result.Errors));
        Assert.DoesNotContain(result.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        var lines = Requested(rig, 1).Invoice.Lines;
        Assert.Equal(Role1, lines[0].ItemName);
        Assert.Null(lines[0].PersonItemName);
        Assert.Null(lines[1].PersonItemName);
        Assert.Equal(new LinePersonText(Resource, R2, Name3), lines[2].PersonItemName);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(), Ct)).Kind);
        var message = Assert.Single(rig.Channel.Sends);
        Assert.Equal([Role1, Taxi, Name3], SentLines(message).Select(l => l.ItemName));
        var text = Encoding.UTF8.GetString(message.Content.Span);
        Assert.DoesNotContain(ErasedPersonalData.Placeholder, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Mari Maasikas", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IL21b_a_resend_after_the_erasure_is_a_new_attempt_with_the_role_text_whose_bytes_differ_from_the_first()
    {
        // [SCENARIO] IL21b, second half (N1, N3: the explicit exception to "the same model serializes to the same bytes")
        var (rig, _) = Rig();
        await rig.RenderFromAsync();
        RunOk(rig.Kernel, Send());
        await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(r => r.Attempt == 1), Ct);
        var first = Assert.Single(rig.Channel.Sends);
        Assert.Equal(Name1, SentLines(first).Select(l => l.ItemName).First());
        EraseR1(rig);

        var resend = Run(rig.Kernel, Send(reason: "Buyer lost it"));

        Assert.True(resend.Committed, Json(resend.Errors));
        var lines = Requested(rig, 2).Invoice.Lines;
        Assert.Equal((Role1, (LinePersonText?)null), (lines[0].ItemName, lines[0].PersonItemName));
        Assert.Equal(new LinePersonText(Resource, R2, Name3), lines[2].PersonItemName);
        await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(r => r.Attempt == 2), Ct);
        var second = rig.Channel.Sends[^1];
        Assert.Equal([Role1, Taxi, Name3], SentLines(second).Select(l => l.ItemName));
        Assert.NotEqual(first.Content.ToArray(), second.Content.ToArray());
    }

    [Fact]
    public async Task IL21b_a_redelivery_of_an_attempt_written_before_the_erasure_resends_that_attempts_stored_bytes()
    {
        // [SCENARIO] IL21b, last sentence (N3): the channel was down on the first delivery; R1 is erased before the
        // redelivery. The worker resends the bytes it stored for attempt 1, it does not rebuild them.
        var (rig, _) = Rig();
        await rig.RenderFromAsync();
        RunOk(rig.Kernel, Send());
        var request = rig.Logged<EInvoiceSendRequested>(r => r.Attempt == 1);
        rig.Channel.Unavailable = true;
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Outbound.HandleAsync(request, Ct));
        EraseR1(rig);
        rig.Channel.Unavailable = false;

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(request, Ct)).Kind);

        var message = Assert.Single(rig.Channel.Sends);
        Assert.Equal([Name1, Taxi, Name3], SentLines(message).Select(l => l.ItemName));
    }
}
