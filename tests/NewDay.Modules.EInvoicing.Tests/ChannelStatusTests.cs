using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, the query <c>e-invoice.channel-status</c>: ES59, ES91 and ES93. The mailbox's members
/// stay null until the mailbox is built.
/// </summary>
public sealed class ChannelStatusTests
{
    private const string Fake = FakeChannel.ChannelCode;

    private static readonly DateTimeOffset ConfirmBy = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Nov(int day, int hour) => new(2026, 11, day, hour, 0, 0, TimeSpan.Zero);

    public static TheoryData<bool, int, int, bool, bool> Confirmations => new()
    {
        // sendOnly, day and hour of the sync, whether the company is listed, what is expected
        { false, 12, 9, false, false }, // the last day is not over
        { false, 13, 1, false, true },
        { false, 13, 1, true, false },
        { true, 13, 1, false, false }, // a company that only sends is never listed
    };

    [Theory]
    [MemberData(nameof(Confirmations))]
    public async Task ES59_the_company_missing_from_the_register_after_the_last_day_is_a_warning(bool sendOnly, int day, int hour, bool listed, bool missing)
    {
        // [SCENARIO] ES59
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(sendOnly, "Confirm it at the register", ConfirmBy);
        rig.Clock.Now = Nov(day, hour);
        await rig.Send.GivenRegisterAsync(listed ? ["10000001", CompanyRegNo] : ["10000001"]);

        var row = await rig.StatusAsync();

        Assert.Equal((missing, listed), (row?.ConfirmationMissing, row?.OwnCompanyListed));
    }

    [Fact]
    public async Task ES59_a_register_read_before_the_last_day_says_nothing_later()
    {
        // [SCENARIO] ES59: "the register was synced after it", whatever the time is when somebody looks.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(false, "Confirm it at the register", ConfirmBy);
        rig.Clock.Now = Nov(12, 9);
        await rig.Send.GivenRegisterAsync("10000001");
        rig.Clock.Now = Nov(14, 9);

        Assert.False((await rig.StatusAsync())?.ConfirmationMissing);
    }

    [Fact]
    public async Task ES59_no_last_day_and_an_ended_connection_never_warn()
    {
        // [SCENARIO] ES59's edges: the operator gave no day; the company is disconnected.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(detail: "Nothing to do");
        rig.Clock.Now = Nov(13, 1);
        await rig.Send.GivenRegisterAsync("10000001");
        Assert.False((await rig.StatusAsync())?.ConfirmationMissing);

        await rig.ConnectedAsync(detail: "Confirm it", confirmBy: ConfirmBy);
        Assert.True((await rig.StatusAsync())?.ConfirmationMissing);
        rig.Channel.Accept();
        await rig.Send.DeliverAsync(rig.AskDisconnect());
        Assert.False((await rig.StatusAsync())?.ConfirmationMissing);
    }

    [Fact]
    public async Task ES91_the_row_shows_the_connection_and_the_register()
    {
        // [SCENARIO] ES91 without the mailbox.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(false, "Confirm it at the register", ConfirmBy);
        await rig.Send.GivenRegisterAsync("10000001", "10000002", CompanyRegNo);
        rig.Clock.Advance(TimeSpan.FromHours(1));
        await rig.Send.Receivers.RecordFailureAsync(Fake, "local", new EInvoiceProblem("e-invoice.register-empty", "The list was empty."), rig.Clock.Now, Ct);

        var row = await rig.StatusAsync();

        Assert.NotNull(row);
        Assert.Equal((Fake, "local"), (row.Channel, row.Environment));
        Assert.Equal(new EInvoiceConnectionView(true, false, null, "Confirm it at the register", ConfirmBy, null, RegistrationNumber: CompanyRegNo), row.Connection);
        Assert.Equal(CompanyRegNo, row.RegistrationNumber);
        Assert.Equal((Start, 3, "The list was empty.", true), (row.RegisterSyncedAt, row.RegisterCount, row.RegisterError, row.OwnCompanyListed));
        Assert.Equal((0, null, null), (row.WaitingCount, row.WaitingSince, row.WaitingError));
        Assert.Equal((null, null), (row.LastReceiveAt, row.LastReceiveError));
    }

    [Theory]
    [InlineData(false, "connect")]
    [InlineData(true, "disconnect")]
    public async Task ES91_a_pending_request_and_a_failed_one_are_shown(bool disconnect, string pending)
    {
        var rig = ConnectRig.Create();
        var request = disconnect ? rig.AskDisconnect() : rig.AskConnect();
        Assert.Equal((false, pending, null), await ConnectionAsync(rig));

        rig.Channel.Refuse("fake.no", "Another operator is active");
        await rig.Send.DeliverAsync(request);

        Assert.Equal((false, null, "Another operator is active"), await ConnectionAsync(rig));
    }

    [Fact]
    public async Task ES91_the_documents_that_wait_are_counted_from_the_longest_wait()
    {
        // [SCENARIO] ES91: the company's own documents only. A pending connection and another company's document are none of them.
        var rig = new ConnectRig(more: [SetUp(), Si1(), Si1(), Send("SI-1"), Send("SI-2")]);
        var (first, second) = (SeamKit.Request(rig.Kernel, "SI-1"), SeamKit.Request(rig.Kernel, "SI-2"));
        await rig.Send.GivenRowAsync(second, Start.AddMinutes(5), Start.AddMinutes(6), lastError: "timed out");
        await rig.Send.GivenRowAsync(first, Start, Start.AddMinutes(9), lastError: "connection refused");
        var foreign = EInvoicingStreams.Outbound(new CompanyId(Guid.NewGuid()), Si, "SI-1");
        await rig.Send.Waiting.SaveAsync(new EInvoiceWaiting(Tenant, foreign, 1, Start.AddDays(-1), Start, 1, "another company's"), Ct);
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("down");
        await rig.Send.DeliverAsync(rig.AskConnect());

        var row = await rig.StatusAsync();

        Assert.Equal((2, Start, "connection refused"), (row?.WaitingCount, row?.WaitingSince, row?.WaitingError));
    }

    [Fact]
    public async Task ES93_a_company_without_a_setup_has_no_row() => Assert.Null(await new ConnectRig().StatusAsync());

    [Fact]
    public async Task ES93_what_does_not_apply_is_null()
    {
        // [SCENARIO] ES93: a channel with neither an agreement, a register nor a mailbox. Only `plain` is set up; the server
        // has no connection to it.
        var rig = new ConnectRig(more: [new SetUpEInvoicing(Id(), OnboardingDescriptions.Plain, TestJsonFormat.FormatCode, false, true)]);

        var row = await rig.StatusAsync();

        Assert.Equal(OnboardingDescriptions.Plain, row?.Channel);
        Assert.Null(row!.Connection);
        Assert.Equal((null, null, null, null), (row.RegisterSyncedAt, row.RegisterCount, row.RegisterError, row.OwnCompanyListed));
        Assert.Equal((null, null), (row.LastReceiveAt, row.LastReceiveError));
        Assert.NotEqual(true, row.ConfirmationMissing);
    }

    private static async Task<(bool? Connected, string? Pending, string? Error)> ConnectionAsync(ConnectRig rig)
    {
        var connection = (await rig.StatusAsync())?.Connection;
        return (connection?.Connected, connection?.Pending, connection?.Error);
    }
}
