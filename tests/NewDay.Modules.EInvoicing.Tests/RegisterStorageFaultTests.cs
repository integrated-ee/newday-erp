using NewDay.Host.EInvoicing;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 6 as decided on 22 Dec 2026 from the review of #899 (ES29t, ES29t1): whatever
/// is on the operator's list and whatever happens while it is stored, a sync either replaces the copy or is recorded as failed,
/// so the operator is not asked for the whole list again in every cycle. Needs Docker.
/// </summary>
public sealed class RegisterStorageFaultTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly DateTimeOffset Night = new(2026, 11, 5, 0, 30, 0, TimeSpan.Zero);

    private static readonly TimeOnly SyncAt = new(0, 30);

    private static readonly string[] Copy = ["10000001", "10000002"];

    /// <summary>A store that cannot take a new list.</summary>
    private sealed class FullStore(IEInvoiceReceiverStore inner) : IEInvoiceReceiverStore
    {
        public Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default) =>
            inner.ContainsAsync(channel, environment, registrationNumber, cancellationToken);

        public Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default) => inner.StatusAsync(channel, environment, cancellationToken);

        public Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException("No space left on device: password=hunter2-x"));

        public Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default) =>
            inner.RecordFailureAsync(channel, environment, error, at, cancellationToken);

        public Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default) => inner.TryLockAsync(channel, environment, cancellationToken);
    }

    /// <summary>100,000 characters that do not compress, so that no index can hold them.</summary>
    private static string Endless()
    {
        var random = new Random(84);
        return string.Concat(Enumerable.Range(0, 100_000).Select(_ => (char)random.Next('!', '~')));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ES29t_an_entry_that_is_no_number_never_leaves_a_sync_without_an_end(bool endless, bool onPostgres)
    {
        // [SCENARIO] ES29t: skipped or refused, both are right. An exception that nobody records is not.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);
        IEInvoiceReceiverStore store = onPostgres ? new PostgresEInvoiceReceiverStore(source) : new InMemoryEInvoiceReceiverStore();
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock);
        await store.ReplaceAsync(channel.Code, channel.Environment, Copy, Night, Ct);
        clock.Advance(TimeSpan.FromDays(1));
        channel.Listed = ["10000003", endless ? Endless() : "1000\00004"];

        var outcome = await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct);

        var status = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal(clock.Now, status.LastAttemptAt);
        if (outcome.Kind == EInvoiceRegisterSyncKind.Completed)
        {
            // What cannot be a number is left out; of an entry with a NUL the rest may stay.
            Assert.InRange(status.Count, 1, endless ? 1 : 2);
            Assert.True(await store.ContainsAsync(channel.Code, channel.Environment, "10000003", Ct));
            Assert.False(await store.ContainsAsync(channel.Code, channel.Environment, "10000001", Ct));
            Assert.Equal((clock.Now, null), (status.LastSuccessAt, status.ErrorCode));
            return;
        }

        Assert.Equal(EInvoiceRegisterSyncKind.Failed, outcome.Kind);
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, Copy, ["10000003"]);
        Assert.Equal(Night, status.LastSuccessAt);
        Assert.NotNull(status.ErrorCode);
        Assert.InRange(status.ErrorMessage!.Length, 1, 200);
    }

    [Fact]
    public async Task ES29t1_a_list_that_cannot_be_stored_is_a_failed_sync_and_waits_an_hour()
    {
        // [SCENARIO] ES29t1: the list can be long, and the poll cycle comes every ten minutes.
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock) { Listed = ["10000003", "10000004"] };
        var inner = new InMemoryEInvoiceReceiverStore();
        await inner.ReplaceAsync(channel.Code, channel.Environment, Copy, Night, Ct);
        clock.Advance(TimeSpan.FromDays(1));

        var outcome = await new EInvoiceRegisterSync(new FullStore(inner), clock).RunAsync(channel, Ct);

        Assert.Equal(EInvoiceRegisterSyncKind.Failed, outcome.Kind);
        var status = await inner.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal((Night, clock.Now, 2), (status.LastSuccessAt, status.LastAttemptAt, status.Count));
        Assert.NotNull(status.ErrorCode);
        Assert.Contains(nameof(IOException), status.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2-x", status.ErrorMessage, StringComparison.Ordinal);
        await ReceiverStoreChecks.HoldsExactlyAsync(inner, channel.Code, channel.Environment, Copy, ["10000003", "10000004"]);
        Assert.False(EInvoiceRegisterSync.IsDue(status, clock.Now.AddMinutes(59), SyncAt));
        Assert.True(EInvoiceRegisterSync.IsDue(status, clock.Now.AddHours(1), SyncAt));

        // The lock was given back: the next sync, with a store that works, runs and takes the list.
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await new EInvoiceRegisterSync(inner, clock).RunAsync(channel, Ct)).Kind);
    }
}
