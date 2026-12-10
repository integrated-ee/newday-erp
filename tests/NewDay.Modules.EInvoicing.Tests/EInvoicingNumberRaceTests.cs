using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N96–N97 and open question 39 (decided 1 Dec): two open inbound e-invoices with one seller number never happen,
/// also when a person's accept or reopen races a receive of the same number on PostgreSQL. Each round starts both
/// commands at the same instant; afterwards exactly one of them holds the number. Needs Docker.
/// </summary>
public sealed class EInvoicingNumberRaceTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private const int Rounds = 20;

    private static readonly DateTimeOffset At = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<PostgresKernel> NewPostgresAsync()
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = new FixedClock(At) }, Ct);
        foreach (var command in Basics(SetUp()))
        {
            await GivenAsync(pg, command);
        }

        return pg;
    }

    private static async Task GivenAsync(PostgresKernel pg, Command command)
    {
        // #282: bank account and seller changes need a recent sign-in.
        var given = await pg.ExecuteAsync(Person with { SignedInAt = At }, CommandPlan.Of(command), Ct);
        Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
    }

    private static RecordDuplicateEInvoice RecordDuplicate(string number, Guid inboundId, string messageId)
    {
        var receive = Receive(D1(number), inboundId, VendorV, messageId: messageId);
        return new RecordDuplicateEInvoice(Id(), receive.InboundId, receive.Channel, receive.MessageId, receive.ContentSha256, receive.Length, receive.Format!, receive.Invoice!, receive.ParseProblems, null, VendorV);
    }

    /// <summary>Runs two commands as two people at the same instant.</summary>
    private static async Task<ExecutionResult[]> RaceAsync(PostgresKernel pg, Command first, Command second)
    {
        using var start = new Barrier(2);
        return await Task.WhenAll(new[] { first, second }.Select(command => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                return await pg.ExecuteAsync(Person, CommandPlan.Of(command), Ct);
            },
            Ct)));
    }

    private static async Task<Guid[]> HoldersAsync(PostgresKernel pg, params Guid[] ids)
    {
        var holders = new List<Guid>();
        foreach (var id in ids)
        {
            if ((await pg.GetStateAsync(Tenant, Inbound(id), Ct))?.State is InboundEInvoiceState state
                && state.Status is InboundEInvoiceStatus.Received or InboundEInvoiceStatus.NeedsAttention or InboundEInvoiceStatus.Unreadable or InboundEInvoiceStatus.Converted)
            {
                holders.Add(id);
            }
        }

        return [.. holders];
    }

    [Fact]
    public async Task N96_accepting_a_duplicate_racing_a_receive_of_the_same_number_leaves_one_holder()
    {
        // [SCENARIO] N96: X received and discarded, Y recorded as X's duplicate; a person accepts Y while the worker
        // receives Z with the same number. One of them wins; the other is refused (duplicate-number), never both open.
        await using var pg = await NewPostgresAsync();
        for (var round = 0; round < Rounds; round++)
        {
            var number = "R-" + round.ToString(CultureInfo.InvariantCulture);
            Guid x = Guid.NewGuid(), y = Guid.NewGuid(), z = Guid.NewGuid();
            await GivenAsync(pg, Receive(D1(number), x, VendorV, messageId: "x-" + number));
            await GivenAsync(pg, RecordDuplicate(number, y, "y-" + number));
            await GivenAsync(pg, new DiscardInboundEInvoice(Id(), x, "Replaced by the corrected invoice"));

            var results = await RaceAsync(pg, new AcceptDuplicateEInvoice(Id(), y, "Corrected invoice"), Receive(D1(number), z, VendorV, messageId: "z-" + number));

            var holders = await HoldersAsync(pg, x, y, z);
            Assert.True(holders.Length == 1, $"Round {round}: {holders.Length} open inbound e-invoices hold {number}; results {Json(results.Select(r => new { r.Committed, r.Errors }))}.");
            Assert.Single(results, r => r.Committed);
            Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == EInvoiceErrors.DuplicateNumber));
        }
    }

    [Fact]
    public async Task N97_reopening_racing_a_receive_of_the_same_number_leaves_one_holder()
    {
        // [SCENARIO] N97: X received and discarded; a person reopens X while the worker receives Z with the same number.
        await using var pg = await NewPostgresAsync();
        for (var round = 0; round < Rounds; round++)
        {
            var number = "Q-" + round.ToString(CultureInfo.InvariantCulture);
            Guid x = Guid.NewGuid(), z = Guid.NewGuid();
            await GivenAsync(pg, Receive(D1(number), x, VendorV, messageId: "x-" + number));
            await GivenAsync(pg, new DiscardInboundEInvoice(Id(), x, "Garbled"));

            var results = await RaceAsync(pg, new ReopenInboundEInvoice(Id(), x, "Ours after all"), Receive(D1(number), z, VendorV, messageId: "z-" + number));

            var holders = await HoldersAsync(pg, x, z);
            Assert.True(holders.Length == 1, $"Round {round}: {holders.Length} open inbound e-invoices hold {number}; results {Json(results.Select(r => new { r.Committed, r.Errors }))}.");
            Assert.Single(results, r => r.Committed);
            Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == EInvoiceErrors.DuplicateNumber));
        }
    }

    [Fact]
    public async Task N96_accepting_two_duplicates_of_one_number_at_once_leaves_one_holder()
    {
        // [SCENARIO] N96: two people accept two duplicates of a discarded holder at the same instant.
        await using var pg = await NewPostgresAsync();
        for (var round = 0; round < Rounds; round++)
        {
            var number = "S-" + round.ToString(CultureInfo.InvariantCulture);
            Guid x = Guid.NewGuid(), y = Guid.NewGuid(), w = Guid.NewGuid();
            await GivenAsync(pg, Receive(D1(number), x, VendorV, messageId: "x-" + number));
            await GivenAsync(pg, RecordDuplicate(number, y, "y-" + number));
            await GivenAsync(pg, RecordDuplicate(number, w, "w-" + number));
            await GivenAsync(pg, new DiscardInboundEInvoice(Id(), x, "Replaced"));

            var results = await RaceAsync(pg, new AcceptDuplicateEInvoice(Id(), y, "Corrected"), new AcceptDuplicateEInvoice(Id(), w, "Corrected too"));

            var holders = await HoldersAsync(pg, x, y, w);
            Assert.True(holders.Length == 1, $"Round {round}: {holders.Length} open inbound e-invoices hold {number}; results {Json(results.Select(r => new { r.Committed, r.Errors }))}.");
            Assert.Single(results, r => r.Committed);
        }
    }
}
