using Microsoft.Extensions.Configuration;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// #430: the setting <c>Database:MaxTransactionCatchUp</c> limits how far the kernel's migration moves the database
/// server's transaction counter after a restore onto another server; <c>NewDay.Server migrate</c> and the server's own
/// migration on startup both read it through <see cref="NewDayHost.MaxTransactionCatchUp"/>.
/// </summary>
public sealed class MigrationTransactionCatchUpSettingTests
{
    private static IConfiguration Configuration(string? value) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [NewDayHost.MaxTransactionCatchUpKey] = value })
        .Build();

    [Fact]
    public void The_key_is_Database_MaxTransactionCatchUp() =>
        Assert.Equal("Database:MaxTransactionCatchUp", NewDayHost.MaxTransactionCatchUpKey);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Unset_means_the_kernel_default(string? value) =>
        Assert.Equal(KernelSchema.DefaultMaxTransactionCatchUp, NewDayHost.MaxTransactionCatchUp(Configuration(value)));

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("1000", 1_000L)]
    [InlineData("200000000", 200_000_000L)]
    public void A_whole_number_is_the_limit(string value, long expected) =>
        Assert.Equal(expected, NewDayHost.MaxTransactionCatchUp(Configuration(value)));

    [Theory]
    [InlineData("-1")]
    [InlineData("1,000")]
    [InlineData("1e6")]
    [InlineData("lots")]
    public void Anything_else_stops_with_a_message_naming_the_setting(string value)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => NewDayHost.MaxTransactionCatchUp(Configuration(value)));
        Assert.Contains(NewDayHost.MaxTransactionCatchUpKey, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_negative_limit_is_refused_before_the_database_is_touched()
    {
        // Nothing listens here: the refusal must come before any connection is opened.
        await using var owner = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=nobody;Database=none;Timeout=1");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => NewDayDatabase.MigrateAsync(owner, null, null, -1, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => KernelSchema.MigrateAsync(owner, -1, TestContext.Current.CancellationToken));
    }
}
