using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 7 (#505): finance's company country pack reader maps <see cref="PackAutoUpdate"/>
/// onto the kernel's <see cref="AppliedCountryPack.Auto"/> and fills <see cref="AppliedCountryPack.HeldNow"/> from the
/// planner run now, not from the stored held keys (ruling minor 1). In memory.
/// </summary>
public sealed class CountryPackReaderAutoTests
{
    private static string J(object? value) => KernelJson.Canonical(value);

    private static async Task<AppliedCountryPack> ReadAsync(InMemoryKernel kernel)
    {
        var reader = kernel.Catalog.CompanyCountryPacks;
        Assert.NotNull(reader);
        var read = await reader.ReadAsync(new ReadScope(TestContexts.Default.Tenant, C1, kernel, kernel, kernel.Explainer()), TestContext.Current.CancellationToken);
        Assert.NotNull(read);
        return Assert.Single(read.Applied, a => a.Code == Xl.Code);
    }

    [Fact]
    public async Task Before_any_automatic_run_there_is_no_auto_and_held_now_counts_what_would_wait()
    {
        var (kernel, _) = OnV1();

        var pack = await ReadAsync(kernel);

        Assert.Equal((Xl.Code, 1), (pack.Code, pack.Version));
        Assert.Null(pack.Auto);
        Assert.Equal(4, pack.HeldNow);
    }

    [Fact]
    public async Task After_the_run_the_auto_update_is_mapped_and_held_now_is_the_planners_count()
    {
        var (kernel, _) = OnV1();
        Assert.True(Run(kernel, Xl.System(), Xl.Additions()).Committed);

        var pack = await ReadAsync(kernel);

        Assert.Equal(
            J(new AppliedPackAutoUpdate(1, 2, [new PackAddition("account.create", 1), new PackAddition("toy.create-group", 1), new PackAddition("toy.set-group-default", 1)], Xl.HeldOfC1, [], false)),
            J(pack.Auto));
        Assert.Equal(4, pack.HeldNow);
    }

    [Fact]
    public async Task Held_now_follows_the_company_not_the_stored_held_keys()
    {
        // After the run the tenant renames 1000: the update and setup X become moot, so only the rate and the schedule wait,
        // while the stored Held still lists four keys.
        var (kernel, _) = OnV1();
        Assert.True(Run(kernel, Xl.System(), Xl.Additions()).Committed);
        Given(kernel, Xl.Person, new UpdateAccount(Guid.NewGuid(), "1000", Name: "Our cash"));

        var pack = await ReadAsync(kernel);

        Assert.Equal(4, pack.Auto!.Held.Count);
        Assert.Equal(2, pack.HeldNow);
    }

    [Fact]
    public async Task A_refusal_is_mapped_with_its_reasons()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.System(), new RecordCountryPackAdditionsRefusal(Guid.NewGuid(), Xl.Code, 2, [new PackRefusalReason("toy.blocked", "no", "toy-blocked", "account:2000")]));

        var pack = await ReadAsync(kernel);

        Assert.Equal(J(new AppliedPackAutoUpdate(1, 2, [], [], [new PackReason("toy.blocked", "no", "toy-blocked", "account:2000")], false)), J(pack.Auto));
    }

    [Fact]
    public async Task At_the_installed_version_held_now_is_null()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));

        var pack = await ReadAsync(kernel);

        Assert.Equal(2, pack.Version);
        Assert.Null(pack.HeldNow);
    }
}
