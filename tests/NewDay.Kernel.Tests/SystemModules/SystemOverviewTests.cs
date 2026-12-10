namespace NewDay.Kernel.Tests.SystemModules;

/// <summary>
/// docs/specs/system-modules.md SM10–SM18 (#408): the System and modules answer composed from the catalog's
/// declarations and the company's country and applied packs (<see cref="SystemOverview"/>). Pure; no Docker.
/// <para>
/// The toy catalog: <c>toy.tax</c> declares <c>toy.vat-return</c> and <c>toy.filing</c>; <c>toy.bank</c> declares
/// <c>toy.bank-format</c> and fills it itself (Toy CSV); the regional localization <c>toy.localization.xr</c> (pack XR,
/// version 2) fills <c>toy.filing</c>; <c>toy.localization.xl</c> (pack XL, version 3, depends on XR) fills
/// <c>toy.vat-return</c>.
/// </para>
/// </summary>
public sealed class SystemOverviewTests
{
    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static Dictionary<string, string> T(string en, string? et = null) =>
        et is null ? new(StringComparer.Ordinal) { ["en"] = en } : new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static Module Tax() => new("toy.tax", b => b
        .About(new ModuleAbout(null, T("Tax returns", "Maksudeklaratsioonid"), T("Files tax returns", "Esitab deklaratsioone")))
        .ExtensionPoint(new ExtensionPointDefinition("toy.vat-return", T("VAT return", "Käibedeklaratsioon"), T("The periodic VAT return")))
        .ExtensionPoint(new ExtensionPointDefinition("toy.filing", T("Tax return filing"), T("Where returns are filed"))));

    private static Module Bank() => new("toy.bank", b => b
        .ExtensionPoint(new ExtensionPointDefinition("toy.bank-format", T("Bank file formats"), T("Statement formats")))
        .Provides(new ExtensionPointProvision("toy.bank-format", T("Toy CSV"))));

    private static Module Regional() => new("toy.localization.xr", b => b
        .About(new ModuleAbout("2.0.0", T("Localization XR"), T("The regional rules")))
        .CountryPack(new CountryPack("XR", "Toy region", []) { Version = 2 })
        .Provides(new ExtensionPointProvision("toy.filing", T("Toy e-filing"))));

    private static Module Toyland() => new("toy.localization.xl", b => b
        .About(new ModuleAbout("1.4.2", T("Localization XL", "Lokaliseering XL"), T("Toyland's rules")))
        .CountryPack(new CountryPack("XL", "Toyland", ["XR"]) { Version = 3 })
        .Provides(new ExtensionPointProvision("toy.vat-return", T("Toy VAT return", "Mänguriigi käibedeklaratsioon"))));

    private static ModuleCatalog Catalog() => ModuleCatalog.Build([Tax(), Bank(), Regional(), Toyland()]);

    private static CompanyCountryPacks Company(string country, params (string Code, int Version)[] applied) =>
        new(country, [.. applied.Select(a => new AppliedCountryPack(a.Code, a.Version))]);

    private static SystemCompanyPoint Point(SystemCompanyInfo company, string code) => Assert.Single(company.ExtensionPoints, p => p.Point == code);

    private static SystemCompanyPack Pack(SystemCompanyInfo company, string code) => Assert.Single(company.Packs, p => p.Code == code);

    // ---- SM10 -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1.4.0+3f2a9c1", "1.4.0", "3f2a9c1")]
    [InlineData("1.4.0+3f2a9c1e5b7d", "1.4.0", "3f2a9c1e5b7d")]
    [InlineData("1.4.0", "1.4.0", null)]
    [InlineData("1.4.0+", "1.4.0", null)]
    [InlineData("2.0.0-rc.1+abc", "2.0.0-rc.1", "abc")]
    public void SM10_the_core_version_is_split_at_the_first_plus_into_version_and_commit(string informational, string version, string? commit)
    {
        var core = SystemOverview.Core(informational, 9, "sha256:abc");

        Assert.Equal(new SystemCoreInfo(version, commit, 9, "sha256:abc"), core);
    }

    // ---- SM11 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM11_modules_and_extension_points_mirror_the_catalogs_declarations_and_no_company_gives_no_company_part()
    {
        var catalog = Catalog();

        var answer = SystemOverview.Build(Core, catalog, null);

        Assert.Equal(Core, answer.Core);
        Assert.Null(answer.Company);
        Assert.Equal(catalog.InstalledModules.Select(m => m.Name), answer.Modules.Select(m => m.Code));
        foreach (var (installed, shown) in catalog.InstalledModules.Zip(answer.Modules))
        {
            Assert.Equal(installed.Version, shown.Version);
            Assert.Equal(installed.Kind, shown.Kind);
            Assert.Equal(installed.Title, shown.Title);
            Assert.Equal(installed.Description, shown.Description);
            Assert.Equal(installed.CountryPacks, shown.CountryPacks);
            Assert.Equal(installed.Provides.Select(p => (p.Point, p.Title["en"])), shown.Provides.Select(p => (p.Point, p.Title["en"])));
        }

        var toyland = answer.Modules.Single(m => m.Code == "toy.localization.xl");
        Assert.Equal(("1.4.2", ModuleKind.Localization), (toyland.Version, toyland.Kind));
        Assert.Equal(T("Localization XL", "Lokaliseering XL"), toyland.Title);
        Assert.Equal(
            [("numbering.series", "kernel"), ("toy.vat-return", "toy.tax"), ("toy.filing", "toy.tax"), ("toy.bank-format", "toy.bank")],
            answer.ExtensionPoints.Select(p => (p.Code, p.Module)).ToArray());
        Assert.Equal(T("VAT return", "Käibedeklaratsioon"), answer.ExtensionPoints[1].Title);
    }

    // ---- SM12 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM12_a_company_behind_on_its_country_pack_sees_the_update_and_its_localizations_providers()
    {
        var company = SystemOverview.Build(Core, Catalog(), Company("XL", ("XL", 2), ("XR", 2))).Company!;

        Assert.Equal("XL", company.Country);
        Assert.Equal(["toy.localization.xr", "toy.localization.xl"], company.Localizations);
        Assert.Equal(["XR", "XL"], company.Packs.Select(p => p.Code).ToArray());
        Assert.Equal(new SystemCompanyPack("XR", "Toy region", "toy.localization.xr", false, 2, 2, false, SystemPackStatus.UpToDate, null), Pack(company, "XR"));
        Assert.Equal(new SystemCompanyPack("XL", "Toyland", "toy.localization.xl", true, 2, 3, true, SystemPackStatus.UpdateAvailable, null), Pack(company, "XL"));

        var vat = Point(company, "toy.vat-return");
        Assert.Equal(SystemPointStatus.Provided, vat.Status);
        var provider = Assert.Single(vat.Providers);
        Assert.Equal("toy.localization.xl", provider.Module);
        Assert.Equal(T("Toy VAT return", "Mänguriigi käibedeklaratsioon"), provider.Title);
        Assert.Equal(["toy.localization.xr"], Point(company, "toy.filing").Providers.Select(p => p.Module));
        Assert.Equal(["toy.bank"], Point(company, "toy.bank-format").Providers.Select(p => p.Module));
        Assert.Equal(["numbering.series", "toy.vat-return", "toy.filing", "toy.bank-format"], company.ExtensionPoints.Select(p => p.Point).ToArray());
    }

    // ---- SM13 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM13_without_an_applied_pack_no_localization_is_active_and_its_points_are_missing()
    {
        var company = SystemOverview.Build(Core, Catalog(), Company("XL")).Company!;

        Assert.Empty(company.Localizations);
        Assert.Equal(["XR", "XL"], company.Packs.Select(p => p.Code).ToArray());
        Assert.Equal(new SystemCompanyPack("XR", "Toy region", "toy.localization.xr", false, null, 2, true, SystemPackStatus.NotApplied, null), Pack(company, "XR"));
        Assert.Equal(new SystemCompanyPack("XL", "Toyland", "toy.localization.xl", true, null, 3, true, SystemPackStatus.NotApplied, null), Pack(company, "XL"));
        Assert.Equal((SystemPointStatus.Missing, 0), (Point(company, "toy.vat-return").Status, Point(company, "toy.vat-return").Providers.Count));
        Assert.Equal(SystemPointStatus.Missing, Point(company, "toy.filing").Status);

        // A module that is not a localization fills its point for every company.
        Assert.Equal(SystemPointStatus.Provided, Point(company, "toy.bank-format").Status);
        Assert.Equal(T("Toy CSV"), Assert.Single(Point(company, "toy.bank-format").Providers).Title);
    }

    // ---- SM14 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM14_a_company_at_the_latest_version_has_no_update_and_the_packs_dependency_counts_as_active()
    {
        var company = SystemOverview.Build(Core, Catalog(), Company("XL", ("XL", 3))).Company!;

        Assert.Equal(new SystemCompanyPack("XL", "Toyland", "toy.localization.xl", true, 3, 3, false, SystemPackStatus.UpToDate, null), Pack(company, "XL"));
        Assert.Equal(new SystemCompanyPack("XR", "Toy region", "toy.localization.xr", false, null, 2, true, SystemPackStatus.NotApplied, null), Pack(company, "XR"));
        Assert.Equal(["toy.localization.xr", "toy.localization.xl"], company.Localizations);
        Assert.Equal(["toy.localization.xr"], Point(company, "toy.filing").Providers.Select(p => p.Module));
    }

    // ---- SM15 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM15_a_company_of_a_country_without_a_localization_has_no_pack_and_no_vat_return_provider()
    {
        var company = SystemOverview.Build(Core, Catalog(), Company("DE")).Company!;

        Assert.Equal("DE", company.Country);
        Assert.Empty(company.Packs);
        Assert.Empty(company.Localizations);
        var vat = Point(company, "toy.vat-return");
        Assert.Equal(SystemPointStatus.Missing, vat.Status);
        Assert.Empty(vat.Providers);
        Assert.Equal(SystemPointStatus.Missing, Point(company, "toy.filing").Status);
        Assert.Equal(4, company.ExtensionPoints.Count);
    }

    // ---- SM16 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM16_an_applied_pack_no_installed_module_declares_is_listed_last_without_module_or_latest_version()
    {
        // ZZ first applied before YY: the undeclared packs keep the order they were first applied (not alphabetical).
        var company = SystemOverview.Build(Core, Catalog(), Company("XL", ("ZZ", 1), ("XL", 3), ("YY", 2))).Company!;

        Assert.Equal(["XR", "XL", "ZZ", "YY"], company.Packs.Select(p => p.Code).ToArray());
        Assert.Equal(new SystemCompanyPack("ZZ", "ZZ", null, false, 1, null, false, SystemPackStatus.UpToDate, null), Pack(company, "ZZ"));
        Assert.Equal(new SystemCompanyPack("YY", "YY", null, false, 2, null, false, SystemPackStatus.UpToDate, null), Pack(company, "YY"));
    }

    // ---- SM17 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM17_several_providers_are_listed_in_module_order_not_in_applied_order()
    {
        var other = new Module("toy.localization.xq", b => b
            .CountryPack(new CountryPack("XQ", "Toy islands", []) { Version = 1 })
            .Provides(new ExtensionPointProvision("toy.vat-return", T("Toy islands VAT return"))));
        var catalog = ModuleCatalog.Build([Tax(), Bank(), Regional(), other, Toyland()]);

        var company = SystemOverview.Build(Core, catalog, Company("XL", ("XL", 3), ("XQ", 1))).Company!;

        Assert.Equal(["toy.localization.xq", "toy.localization.xl"], Point(company, "toy.vat-return").Providers.Select(p => p.Module).ToArray());
        Assert.Equal(["toy.localization.xr", "toy.localization.xq", "toy.localization.xl"], company.Localizations);
    }

    // ---- SM18 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM18_the_same_inputs_give_the_same_answer_byte_for_byte()
    {
        var input = Company("XL", ("XL", 2));

        var first = KernelJson.Canonical(SystemOverview.Build(Core, Catalog(), input));
        var second = KernelJson.Canonical(SystemOverview.Build(Core, Catalog(), input));

        Assert.Equal(first, second);
        Assert.Contains("toy.localization.xl", first, StringComparison.Ordinal);
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
