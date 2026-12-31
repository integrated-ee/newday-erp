using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Server;
using Npgsql;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decision 37: <c>migrate</c> with
/// <c>EInvoicing:RequiredChannels</c> brings the database up to date when the build contains the connection, or when nothing
/// is required (ES109, ES111). Needs Docker.
/// </summary>
[Collection(ExitCodeCollection)]
public sealed class RequiredChannelsMigrateTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task ES109_migrate_needs_the_module_but_not_its_settings()
    {
        // [SCENARIO] ES109, with the toy module and no Toy:Key: its AddServices, which would stop, is not called (decision 36).
        var toy = new ToyRequiredModule();

        await AssertMigratesAsync([toy], $"--{RequiredChannelsMigrateRefusalTests.Key}=toy");

        Assert.Equal(0, toy.ServiceCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ES111_migrate_checks_nothing_when_nothing_is_required(string? value) =>
        await AssertMigratesAsync(null, value is null ? [] : [$"--{RequiredChannelsMigrateRefusalTests.Key}={value}"]);

    private async Task AssertMigratesAsync(IReadOnlyList<IModule>? additional, params string[] settings)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        Assert.Equal(false, await HasTablesAsync(source));

        await ServerApp.RunAsync(["migrate", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. settings], additional)
            .WaitAsync(TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);

        Assert.Equal(true, await HasTablesAsync(source));
    }

    private static Task<object?> HasTablesAsync(NpgsqlDataSource source) =>
        OwnedDatabase.ScalarAsync(source, "SELECT to_regclass('sync_projection') IS NOT NULL");
}

/// <summary>
/// Decision 37: what <c>migrate</c> refuses before it contacts the database (ES109, ES110, ES112). There is none here, and
/// <c>migrate</c> waits minutes for one, so a check that came later would run into the time limit. No Docker.
/// </summary>
[Collection(ExitCodeCollection)]
public sealed class RequiredChannelsMigrateRefusalTests
{
    internal const string Key = "EInvoicing:RequiredChannels";

    [Fact]
    public async Task ES109_migrate_refuses_a_build_without_the_connection()
    {
        // [SCENARIO] ES109, without the toy module.
        Assert.Contains("'toy'", await RefusalAsync(null, $"--{Key}=toy"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES109_migrate_names_only_the_code_the_build_does_not_connect()
    {
        // [SCENARIO] ES108's setting with ES109.
        var message = await RefusalAsync([new ToyRequiredModule()], $"--{Key}= toy , other ");

        Assert.Contains("'other'", message, StringComparison.Ordinal);
        Assert.DoesNotContain("'toy'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES109_a_channel_the_shipped_modules_only_describe_is_not_connected()
    {
        // [SCENARIO] ES109 with ES107's code: the Estonian pack describes the operator's channel; the connection is a hoster's.
        Assert.Contains($"'{EstonianOperator.ChannelCode}'", await RefusalAsync(null, $"--{Key}={EstonianOperator.ChannelCode}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES110_migrate_refuses_sub_keys()
    {
        // [SCENARIO] ES110, with the module, so that nothing else is wrong.
        Assert.Contains("comma", await RefusalAsync([new ToyRequiredModule()], $"--{Key}:0=toy"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES112_migrate_refuses_separators_without_a_code()
    {
        // [SCENARIO] ES112.
        await RefusalAsync([new ToyRequiredModule()], $"--{Key}= , ");
    }

    private static async Task<string> RefusalAsync(IReadOnlyList<IModule>? additional, params string[] settings)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ServerApp.RunAsync(["migrate", $"--ConnectionStrings:{NewDayHost.DatabaseName}={NoDatabase}", .. settings], additional)
                .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        Assert.Contains(Key, refused.Message, StringComparison.Ordinal);
        return refused.Message;
    }
}
