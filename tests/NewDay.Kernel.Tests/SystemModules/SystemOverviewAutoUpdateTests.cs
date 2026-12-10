namespace NewDay.Kernel.Tests.SystemModules;

/// <summary>
/// docs/specs/auto-pack-updates.md section 7 and AP60 (#505): <see cref="SystemOverview.Build"/> gives each pack a status
/// computed from the planner's answer (<see cref="AppliedCountryPack.HeldNow"/>), not from the stored held keys, and the
/// notice of its automatic update with the catalogue's command labels. Pure; no Docker. The toy catalog: localization
/// <c>toy.localization.xl</c> declares pack XL at version 2; module <c>toy.things</c> has a command labelled in English and
/// Estonian and one without labels.
/// </summary>
public sealed class SystemOverviewAutoUpdateTests
{
    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static Dictionary<string, string> T(string en, string? et = null) =>
        et is null ? new(StringComparer.Ordinal) { ["en"] = en } : new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static readonly string[] Held = ["account-update:1000:no-direct", "setup:X", "rate:STD:2025-07-01", "schedule:R"];

    private static readonly PackAddition[] Added = [new("toy.create-thing", 2), new("toy.unlabelled", 1)];

    private static readonly PackReason[] Reasons = [new("toy.blocked", "no", "toy-blocked", "account:2000")];

    private static ModuleCatalog Catalog() => ModuleCatalog.Build([new Things(), new Toyland()]);

    private static SystemCompanyPack Xl(int applied, AppliedPackAutoUpdate? auto, int? heldNow)
    {
        var company = new CompanyCountryPacks("XL", [new AppliedCountryPack("XL", applied) { Auto = auto, HeldNow = heldNow }]);
        return Assert.Single(SystemOverview.Build(Core, Catalog(), company).Company!.Packs, p => p.Code == "XL");
    }

    private static AppliedPackAutoUpdate Auto(int version = 2, bool acknowledged = false, IReadOnlyList<string>? held = null, IReadOnlyList<PackReason>? refused = null) =>
        new(1, version, refused is null ? Added : [], held ?? Held, refused ?? [], acknowledged);

    [Fact]
    public void AP60_an_open_update_with_steps_waiting_needs_confirmation_with_the_notice_and_its_labels()
    {
        var pack = Xl(1, Auto(), heldNow: 4);

        Assert.Equal((SystemPackStatus.NeedsConfirmation, true, 1, 2), (pack.Status, pack.UpdateAvailable, pack.AppliedVersion, pack.LatestVersion));
        var auto = Assert.IsType<SystemPackAutoUpdate>(pack.AutoUpdate);
        Assert.Equal((1, 2, 4, false), (auto.FromVersion, auto.Version, auto.HeldCount, auto.Acknowledged));
        Assert.Empty(auto.Refused);
        Assert.Equal(["toy.create-thing", "toy.unlabelled"], auto.Added.Select(a => a.Command).ToArray());
        Assert.Equal([2, 1], auto.Added.Select(a => a.Count).ToArray());
        Assert.Equal(T("Create thing", "Loo asi"), auto.Added[0].Label);
        // A command without a label is shown by its contract name.
        Assert.Equal("toy.unlabelled", auto.Added[1].Label["en"]);
    }

    [Fact]
    public void AP60_a_read_notice_keeps_the_status_and_says_it_was_read()
    {
        var pack = Xl(1, Auto(acknowledged: true), heldNow: 4);

        Assert.Equal(SystemPackStatus.NeedsConfirmation, pack.Status);
        Assert.True(pack.AutoUpdate!.Acknowledged);
    }

    [Fact]
    public void AP60_a_refusal_of_the_latest_version_is_update_refused_with_the_reasons()
    {
        var pack = Xl(1, Auto(held: [], refused: Reasons), heldNow: 4);

        Assert.Equal((SystemPackStatus.UpdateRefused, true), (pack.Status, pack.UpdateAvailable));
        Assert.Equal(Reasons, pack.AutoUpdate!.Refused);
        Assert.Empty(pack.AutoUpdate.Added);
    }

    [Fact]
    public void AP60_behind_without_an_automatic_update_is_update_available()
    {
        var pack = Xl(1, null, heldNow: 4);

        Assert.Equal((SystemPackStatus.UpdateAvailable, true), (pack.Status, pack.UpdateAvailable));
        Assert.Null(pack.AutoUpdate);
    }

    [Fact]
    public void AP60_an_update_whose_held_steps_became_moot_is_up_to_date_although_the_applied_version_is_older()
    {
        // Ruling minor 1: the status follows HeldNow (0), not the four stored held keys.
        var pack = Xl(1, Auto(), heldNow: 0);

        Assert.Equal((SystemPackStatus.UpToDate, false, 1), (pack.Status, pack.UpdateAvailable, pack.AppliedVersion));
        Assert.Equal(0, pack.AutoUpdate!.HeldCount);
    }

    [Fact]
    public void AP60_applied_at_the_latest_version_is_up_to_date_and_keeps_its_unread_notice()
    {
        var pack = Xl(2, Auto(held: []), heldNow: null);

        Assert.Equal((SystemPackStatus.UpToDate, false), (pack.Status, pack.UpdateAvailable));
        Assert.NotNull(pack.AutoUpdate);
        Assert.Equal(0, pack.AutoUpdate!.HeldCount);
    }

    [Fact]
    public void A_refusal_of_an_older_version_does_not_make_the_latest_refused()
    {
        // Rule 3 applies to a refusal of the latest version only; v1 → 2 refused while 3 is installed is just behind.
        var catalog = ModuleCatalog.Build([new Things(), new Toyland(version: 3)]);
        var company = new CompanyCountryPacks("XL", [new AppliedCountryPack("XL", 1) { Auto = Auto(held: [], refused: Reasons), HeldNow = 4 }]);

        var pack = Assert.Single(SystemOverview.Build(Core, catalog, company).Company!.Packs, p => p.Code == "XL");

        Assert.Equal(SystemPackStatus.UpdateAvailable, pack.Status);
    }

    [Fact]
    public void A_pack_never_applied_is_not_applied_and_has_no_notice()
    {
        var pack = Assert.Single(SystemOverview.Build(Core, Catalog(), new CompanyCountryPacks("XL", [])).Company!.Packs, p => p.Code == "XL");

        Assert.Equal((SystemPackStatus.NotApplied, true), (pack.Status, pack.UpdateAvailable));
        Assert.Null(pack.AutoUpdate);
    }

    [Fact]
    public void AP60_SM18_the_answer_is_the_same_byte_for_byte_and_carries_no_time()
    {
        var company = new CompanyCountryPacks("XL", [new AppliedCountryPack("XL", 1) { Auto = Auto(), HeldNow = 4 }]);

        var first = KernelJson.Canonical(SystemOverview.Build(Core, Catalog(), company));
        var second = KernelJson.Canonical(SystemOverview.Build(Core, Catalog(), company));

        Assert.Equal(first, second);
        Assert.Contains("needs", first, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2}T", first);
    }

    // ---- review of PR #511 ----------------------------------------------------------------------------------------------

    [Fact]
    public void M2_without_a_planner_answer_an_open_update_with_stored_held_steps_needs_confirmation_and_counts_the_stored_keys()
    {
        // HeldNow is null when no committed reads were available to run the planner; the stored Held is the fallback.
        var pack = Xl(1, Auto(), heldNow: null);

        Assert.Equal((SystemPackStatus.NeedsConfirmation, true), (pack.Status, pack.UpdateAvailable));
        Assert.Equal(Held.Length, pack.AutoUpdate!.HeldCount);
    }

    [Fact]
    public void M2_without_a_planner_answer_an_open_update_with_nothing_stored_held_is_up_to_date()
    {
        var pack = Xl(1, Auto(held: []), heldNow: null);

        Assert.Equal((SystemPackStatus.UpToDate, false), (pack.Status, pack.UpdateAvailable));
        Assert.Equal(0, pack.AutoUpdate!.HeldCount);
    }

    [Fact]
    public void M9_a_refusal_notice_is_hidden_once_the_pack_is_up_to_date()
    {
        // A person applied the version after the worker's run was refused: nothing is left to say.
        var pack = Xl(2, Auto(held: [], refused: Reasons), heldNow: null);

        Assert.Equal((SystemPackStatus.UpToDate, false), (pack.Status, pack.UpdateAvailable));
        Assert.Null(pack.AutoUpdate);
    }

    [ContractName("toy.create-thing")]
    [Label("en", "Create thing"), Label("et", "Loo asi")]
    private sealed record CreateThing(Guid CommandId, string Code) : Command(CommandId);

    [ContractName("toy.unlabelled")]
    private sealed record Unlabelled(Guid CommandId) : Command(CommandId);

    private sealed class Things : IModule
    {
        public string Name => "toy.things";

        public void Register(IModuleBuilder builder) => builder
            .Handle<CreateThing>((_, _) => Decision.None)
            .Handle<Unlabelled>((_, _) => Decision.None);
    }

    private sealed class Toyland(int version = 2) : IModule
    {
        public string Name => "toy.localization.xl";

        public void Register(IModuleBuilder builder) => builder
            .About(new ModuleAbout("1.0.0", T("Localization XL"), T("Toyland's rules")))
            .CountryPack(new CountryPack("XL", "Toyland", []) { Version = version });
    }
}
