using System.Reflection;

namespace NewDay.Kernel.Tests.SystemModules;

/// <summary>
/// docs/specs/system-modules.md SM1–SM9 (#408): what the System and modules page shows of a module comes from the
/// module's own registration (version, title, description, kind, packs, extension points it declares and fills), never
/// from a hand list in the host. Toy modules, no Docker.
/// </summary>
public sealed class SystemModuleDeclarationTests
{
    private static Dictionary<string, string> T(string en, string? et = null) =>
        et is null ? new(StringComparer.Ordinal) { ["en"] = en } : new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    /// <summary>The module assembly's informational version up to the first '+' (what a module without a declared version shows).</summary>
    private static string AssemblyVersion() =>
        (typeof(Module).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? throw new InvalidOperationException("precondition: the test assembly has an informational version")).Split('+')[0];

    private static Module Tax() => new("toy.tax", b => b
        .ExtensionPoint(new ExtensionPointDefinition("toy.vat-return", T("VAT return", "Käibedeklaratsioon"), T("The periodic VAT return")))
        .ExtensionPoint(new ExtensionPointDefinition("toy.filing", T("Tax return filing"), T("Where returns are filed"))));

    private static Module Bank() => new("toy.bank", b => b
        .ExtensionPoint(new ExtensionPointDefinition("toy.bank-format", T("Bank file formats"), T("Statement formats"))));

    private static Module Toyland() => new("toy.localization.xl", b => b
        .CountryPack(new CountryPack("XL", "Toyland", []) { Version = 3 })
        .Provides(new ExtensionPointProvision("toy.vat-return", T("Toy VAT return", "Mänguriigi käibedeklaratsioon"))));

    // ---- SM1 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM1_a_declared_about_gives_the_modules_version_title_and_description()
    {
        var catalog = ModuleCatalog.Build([new Module("toy.books", b => b.About(new ModuleAbout("2.3.1", T("Books", "Raamatud"), T("Keeps books", "Peab raamatuid"))))]);

        var books = Assert.Single(catalog.InstalledModules);
        Assert.Equal("toy.books", books.Name);
        Assert.Equal("2.3.1", books.Version);
        Assert.Equal(ModuleKind.Module, books.Kind);
        Assert.Equal(T("Books", "Raamatud"), books.Title);
        Assert.Equal(T("Keeps books", "Peab raamatuid"), books.Description);
        Assert.Empty(books.CountryPacks);
        Assert.Empty(books.Provides);
    }

    // ---- SM2 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM2_without_a_declared_version_the_module_shows_its_assemblys_informational_version_without_the_commit()
    {
        var catalog = ModuleCatalog.Build(
        [
            new Module("toy.plain", _ => { }),
            new Module("toy.titled", b => b.About(new ModuleAbout(null, T("Titled", "Pealkirjaga"), T("Has a title")))),
        ]);

        var plain = catalog.InstalledModules.Single(m => m.Name == "toy.plain");
        var titled = catalog.InstalledModules.Single(m => m.Name == "toy.titled");
        Assert.Equal(AssemblyVersion(), plain.Version);
        Assert.Equal(AssemblyVersion(), titled.Version);
        Assert.DoesNotContain('+', plain.Version);
        Assert.Equal(T("toy.plain"), plain.Title);
        Assert.Empty(plain.Description);
        Assert.Equal(T("Titled", "Pealkirjaga"), titled.Title);
        Assert.Equal(T("Has a title"), titled.Description);
    }

    // ---- SM3 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM3_a_module_that_declares_a_country_pack_is_a_localization_with_its_packs_and_provisions()
    {
        var catalog = ModuleCatalog.Build([Tax(), Toyland()]);

        var toyland = catalog.InstalledModules.Single(m => m.Name == "toy.localization.xl");
        Assert.Equal(ModuleKind.Localization, toyland.Kind);
        Assert.Equal(["XL"], toyland.CountryPacks);
        var provision = Assert.Single(toyland.Provides);
        Assert.Equal("toy.vat-return", provision.Point);
        Assert.Equal(T("Toy VAT return", "Mänguriigi käibedeklaratsioon"), provision.Title);
        Assert.Equal(ModuleKind.Module, catalog.InstalledModules.Single(m => m.Name == "toy.tax").Kind);
        Assert.Equal(3, Assert.Single(catalog.CountryPacks).Version);
    }

    // ---- SM4 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM4_extension_points_are_listed_in_module_order_then_declaration_order_with_their_module()
    {
        var catalog = ModuleCatalog.Build([Tax(), Bank()]);

        Assert.Equal(
            [("numbering.series", "kernel"), ("toy.vat-return", "toy.tax"), ("toy.filing", "toy.tax"), ("toy.bank-format", "toy.bank")],
            catalog.ExtensionPoints.Select(p => (p.Point.Code, p.Module)).ToArray());
        Assert.Equal(T("VAT return", "Käibedeklaratsioon"), catalog.ExtensionPoints[1].Point.Title);
        Assert.Equal(T("The periodic VAT return"), catalog.ExtensionPoints[1].Point.Description);
    }

    // ---- SM5 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM5_a_localization_registered_before_the_module_that_declares_the_point_still_provides_it()
    {
        var catalog = ModuleCatalog.Build([Toyland(), Tax()]);

        Assert.Equal(["toy.vat-return"], catalog.InstalledModules.Single(m => m.Name == "toy.localization.xl").Provides.Select(p => p.Point));
        Assert.DoesNotContain(catalog.Notices, n => n.Contains("toy.vat-return", StringComparison.Ordinal));
    }

    // ---- SM6 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM6_a_provision_of_a_point_no_installed_module_declares_is_left_out_with_a_notice()
    {
        var catalog = ModuleCatalog.Build([Toyland()]);

        Assert.Empty(catalog.InstalledModules.Single(m => m.Name == "toy.localization.xl").Provides);
        Assert.Contains(catalog.Notices, n => n.Contains("toy.localization.xl", StringComparison.Ordinal) && n.Contains("toy.vat-return", StringComparison.Ordinal));
    }

    // ---- SM7 ------------------------------------------------------------------------------------------------------------

    /// <summary>Each case by name; <see cref="Case"/> gives the bad module's registration and the culprit its problem must name (case-insensitive).</summary>
    public static TheoryData<string> Problems() =>
    [
        "about-twice", "version-two-parts", "version-v-prefix", "title-without-en", "description-without-en", "point-bad-code",
        "point-title-without-en", "provision-twice", "provision-title-without-en", "pack-version-zero",
    ];

    private static (Action<IModuleBuilder> Register, string Culprit) Case(string name) => name switch
    {
        "about-twice" => (b => b.About(new ModuleAbout("1.0.0", T("Bad"), T("Bad"))).About(new ModuleAbout("1.0.1", T("Bad"), T("Bad"))), "about"),
        "version-two-parts" => (b => b.About(new ModuleAbout("1.2", T("Bad"), T("Bad"))), "1.2"),
        "version-v-prefix" => (b => b.About(new ModuleAbout("v1.2.3", T("Bad"), T("Bad"))), "v1.2.3"),
        "title-without-en" => (b => b.About(new ModuleAbout("1.0.0", new Dictionary<string, string> { ["et"] = "Halb" }, T("Bad"))), "title"),
        "description-without-en" => (b => b.About(new ModuleAbout("1.0.0", T("Bad"), new Dictionary<string, string> { ["et"] = "Halb" })), "description"),
        "point-bad-code" => (b => b.ExtensionPoint(new ExtensionPointDefinition("Bad Code", T("Bad"), T("Bad"))), "Bad Code"),
        "point-title-without-en" => (b => b.ExtensionPoint(new ExtensionPointDefinition("toy.untitled", new Dictionary<string, string> { ["et"] = "Halb" }, T("Bad"))), "toy.untitled"),
        "provision-twice" => (b => b
            .Provides(new ExtensionPointProvision("toy.vat-return", T("One")))
            .Provides(new ExtensionPointProvision("toy.vat-return", T("Two"))), "toy.vat-return"),
        "provision-title-without-en" => (b => b.Provides(new ExtensionPointProvision("toy.vat-return", new Dictionary<string, string> { ["et"] = "Halb" })), "toy.vat-return"),
        "pack-version-zero" => (b => b.CountryPack(new CountryPack("XZ", "Zero", []) { Version = 0 }), "XZ"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(Problems))]
    public void SM7_a_bad_declaration_is_a_catalog_problem_naming_the_module_and_the_culprit(string name)
    {
        var (register, culprit) = Case(name);

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Tax(), new Module("toy.bad", register), Bank()]));

        Assert.Contains(failure.Problems, p => p.Contains("toy.bad", StringComparison.Ordinal) && p.Contains(culprit, StringComparison.OrdinalIgnoreCase));
        Assert.All(failure.Problems, p => Assert.Contains("toy.bad", p, StringComparison.Ordinal));
    }

    [Fact]
    public void SM7_an_extension_point_declared_by_two_modules_is_a_problem_naming_the_second_and_the_code()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(
        [
            Tax(),
            new Module("toy.copycat", b => b.ExtensionPoint(new ExtensionPointDefinition("toy.vat-return", T("VAT return again"), T("Again")))),
        ]));

        Assert.Contains(failure.Problems, p => p.Contains("toy.copycat", StringComparison.Ordinal) && p.Contains("toy.vat-return", StringComparison.Ordinal));
    }

    [Fact]
    public void SM7_two_company_country_pack_readers_are_a_problem_naming_the_second_module()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(
        [
            new Module("toy.first", b => b.CompanyCountryPacks(new Reader(null))),
            new Module("toy.second", b => b.CompanyCountryPacks(new Reader(null))),
        ]));

        Assert.Contains(failure.Problems, p => p.Contains("toy.second", StringComparison.Ordinal));
    }

    [Fact]
    public void SM7_valid_declarations_build_without_problems_or_notices()
    {
        var catalog = ModuleCatalog.Build(
        [
            Tax(), Bank(), Toyland(),
            new Module("toy.semver", b => b.About(new ModuleAbout("1.0.0-beta.2+exp.sha.5114f85", T("SemVer"), T("Pre-release and build metadata are SemVer")))),
        ]);

        Assert.Equal("1.0.0-beta.2+exp.sha.5114f85", catalog.InstalledModules.Single(m => m.Name == "toy.semver").Version);
        Assert.Empty(catalog.Notices);
    }

    // ---- SM8 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM8_installed_modules_are_the_catalogs_modules_in_registration_order()
    {
        var catalog = ModuleCatalog.Build([Bank(), Toyland(), new Module("toy.plain", _ => { }), Tax()]);

        Assert.Equal(catalog.Modules, catalog.InstalledModules.Select(m => m.Name).ToArray());
        Assert.Equal(["toy.bank", "toy.localization.xl", "toy.plain", "toy.tax"], catalog.InstalledModules.Select(m => m.Name).ToArray());
    }

    // ---- SM9 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SM9_the_catalog_exposes_the_registered_company_country_pack_reader_or_null()
    {
        var reader = new Reader(new CompanyCountryPacks("XL", []));

        var with = ModuleCatalog.Build([new Module("toy.companies", b => b.CompanyCountryPacks(reader))]);
        var without = ModuleCatalog.Build([Tax()]);

        Assert.Same(reader, with.CompanyCountryPacks);
        Assert.Null(without.CompanyCountryPacks);
    }

    private sealed class Reader(CompanyCountryPacks? answer) : ICompanyCountryPacks
    {
        public Task<CompanyCountryPacks?> ReadAsync(ReadScope scope, CancellationToken cancellationToken = default) => Task.FromResult(answer);
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
