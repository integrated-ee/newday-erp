using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 7, the home item <c>pack-updates</c> (#505), in process: it counts the company's
/// packs whose automatic update is unread, or whose status is <c>NeedsConfirmation</c> or <c>UpdateRefused</c>; a pack never
/// applied is not counted (EU here); it links to the System modules page (link kind <c>Page</c>) and is listed only when
/// the caller is permitted <c>countrypack.apply</c>. The pack stream's automatic update is given as seeded events, as in AP23.
/// </summary>
public sealed class KeyFiguresPackUpdatesTests
{
    private const string Ee = EstonianLocalizationModule.PackCode;

    private static StreamId EePack => FinanceStreams.SetupPack(Company, Ee);

    private static async Task<WorkFigure?> ItemAsync(InMemoryKernel kernel, Func<string, bool>? permits = null) =>
        (await ReadAsync(kernel, permits: permits)).Work.SingleOrDefault(w => w.Code == "pack-updates");

    [Fact]
    public async Task A_current_pack_without_a_notice_counts_0_and_the_EU_pack_never_applied_is_not_counted()
    {
        var kernel = ChartOnly();

        var item = await ItemAsync(kernel);

        Assert.NotNull(item);
        Assert.Equal((0, "Page system-modules"), (item.Count, Text(item.Link)));
        Assert.Equal(("Country pack updates", "Riigipaketi uuendused"), (item.Labels.GetValueOrDefault("en"), item.Labels.GetValueOrDefault("et")));
    }

    [Fact]
    public async Task An_unread_automatic_update_counts_1_until_it_is_read()
    {
        var kernel = ChartOnly();
        kernel.Seed(EePack, new CountryPackAdditionsApplied(Ee, EstonianSetup.Version, Ee, 16, [new PackStepCount("number-series.define", 2)], []));

        Assert.Equal(1, (await ItemAsync(kernel))!.Count);

        kernel.Seed(EePack, new CountryPackUpdateAcknowledged(Ee, EstonianSetup.Version));

        Assert.Equal(0, (await ItemAsync(kernel))!.Count);
    }

    [Fact]
    public async Task A_read_refusal_of_the_latest_version_still_counts_because_the_status_is_update_refused()
    {
        var kernel = ChartOnly();
        kernel.Seed(EePack,
            new CountryPackApplied(Ee, 16, Ee),
            new CountryPackAdditionsRefused(Ee, EstonianSetup.Version, [new PackRefusalReason("toy.blocked", "no", "toy-blocked", "account:2000")]),
            new CountryPackUpdateAcknowledged(Ee, EstonianSetup.Version));

        Assert.Equal(1, (await ItemAsync(kernel))!.Count);
    }

    [Fact]
    public async Task Without_countrypack_apply_the_item_is_not_listed()
    {
        var kernel = ChartOnly();
        kernel.Seed(EePack, new CountryPackAdditionsApplied(Ee, EstonianSetup.Version, Ee, 16, [], []));

        Assert.Null(await ItemAsync(kernel, permits: operation => operation != "countrypack.apply"));
        Assert.NotNull(await ItemAsync(kernel, permits: operation => operation == "countrypack.apply"));
    }

    // ---- review of PR #511 ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task M2_a_read_notice_with_steps_still_held_is_still_counted()
    {
        var kernel = ChartOnly();
        kernel.Seed(EePack,
            new CountryPackApplied(Ee, 16, Ee),
            new CountryPackAdditionsApplied(Ee, EstonianSetup.Version, Ee, 16, [new PackStepCount("account.create", 1)], ["account-update:1500:no-direct-posting"]),
            new CountryPackUpdateAcknowledged(Ee, EstonianSetup.Version));

        Assert.Equal(1, (await ItemAsync(kernel))!.Count);
    }

    [Fact]
    public async Task M9_an_unread_refusal_is_not_counted_once_the_pack_is_up_to_date()
    {
        var kernel = ChartOnly();
        kernel.Seed(EePack,
            new CountryPackApplied(Ee, 16, Ee),
            new CountryPackAdditionsRefused(Ee, EstonianSetup.Version, [new PackRefusalReason("toy.blocked", "no", "toy-blocked", "account:2000")]),
            new CountryPackApplied(Ee, EstonianSetup.Version, Ee));

        Assert.Equal(0, (await ItemAsync(kernel))!.Count);
    }

    [Fact]
    public async Task M7_the_count_comes_from_stored_state_and_never_runs_the_planner()
    {
        // The planner needs the pack's content; once armed, the probe throws on any request for it.
        var probe = new PackContentProbe();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AgedTestData.AllModules(), probe]));
        GivenIn(kernel, Person(),
            new CreateCompany(Guid.NewGuid(), Company.Value, "Näidis Teenused OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), Ee));
        kernel.Seed(EePack,
            new CountryPackApplied(Ee, 16, Ee),
            new CountryPackAdditionsApplied(Ee, EstonianSetup.Version, Ee, 16, [], ["account-update:1500:no-direct-posting"]));
        probe.Armed = true;

        var item = await ItemAsync(kernel);

        Assert.Equal(1, item!.Count);
        Assert.Equal(0, probe.Requests);
    }

    /// <summary>Counts requests for pack content once armed, and throws on them.</summary>
    private sealed class PackContentProbe : IModule
    {
        public bool Armed { get; set; }

        public int Requests { get; private set; }

        public string Name => "test.pack-content-probe";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(this));

        private sealed class Supplier(PackContentProbe owner) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads)
            {
                if (!owner.Armed)
                {
                    return previous;
                }

                owner.Requests++;
                throw new InvalidOperationException("The home count ran the planner (asked for pack " + request.PackCode + ").");
            }
        }
    }
}
