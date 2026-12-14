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
    [InlineData("1000000000", 1_000_000_000L)]
    public void A_whole_number_is_the_limit(string value, long expected) =>
        Assert.Equal(expected, NewDayHost.MaxTransactionCatchUp(Configuration(value)));

    [Theory]
    [InlineData("-1")]
    [InlineData("1000000001")]
    [InlineData("99999999999999999999")]
    [InlineData("1,000")]
    [InlineData("1e6")]
    [InlineData("lots")]
    public void Anything_else_stops_with_a_message_naming_the_setting(string value)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => NewDayHost.MaxTransactionCatchUp(Configuration(value)));
        Assert.Contains(NewDayHost.MaxTransactionCatchUpKey, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(KernelSchema.MaxTransactionCatchUpCeiling + 1)]
    public async Task A_limit_below_zero_or_over_the_ceiling_is_refused_before_the_database_is_touched(long limit)
    {
        // Nothing listens here: the refusal must come before any connection is opened.
        await using var owner = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=nobody;Database=none;Timeout=1");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => NewDayDatabase.MigrateAsync(owner, null, null, limit, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => KernelSchema.MigrateAsync(owner, limit, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("lots")]
    [InlineData("1000000001")]
    public void A_bad_setting_stops_the_server_while_it_is_built_not_at_the_kernels_first_use(string value)
    {
        // The database is never reached: building the host must fail on the setting alone.
        var refused = Assert.Throws<InvalidOperationException>(() => NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}=Host=127.0.0.1;Port=1;Username=nobody;Database=none;Timeout=1",
                $"--{NewDayHost.MaxTransactionCatchUpKey}={value}",
            ],
            []));
        Assert.Contains(NewDayHost.MaxTransactionCatchUpKey, refused.Message, StringComparison.Ordinal);
    }
}
