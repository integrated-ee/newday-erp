using NewDay.Kernel;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian pack. Declares the pack and its dependency on the EU pack, and supplies the
/// Estonian setup pack (chart of accounts, VAT categories with dated rates and tax point rules,
/// posting groups, number series) through the finance setup pack slot, and the Estonian reference number
/// (7-3-1) with the pack's payment setup through the payments slots, and the VAT return KMD with INF A/B
/// through the tax returns slots (<see cref="KmdReturn"/>), and the annual report with its XBRL file through the
/// reporting slots (<see cref="EstonianAnnualReport"/>). E-arve and RIK arrive with their issues. Registers through the same <see cref="IModuleBuilder"/> as the core,
/// which is why the core never references this project.
/// </summary>
public sealed class EstonianLocalizationModule : IModule, ISystemTemplateSource, IEInvoiceProviderSource
{
    /// <summary>The pack code (ISO 3166-1 alpha-2).</summary>
    public const string PackCode = "EE";

    /// <summary>The localization's own version (spec system-modules §4: a localization ships with its own version).</summary>
    public const string ModuleVersion = "1.0.0";

    /// <inheritdoc />
    public string Name => "localization.ee";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // What the System and modules page shows of this localization (spec system-modules §4): its own version, and the
        // extension points of the core it fills.
        builder
            .About(ModuleTexts.About(
                ModuleVersion,
                "Localization EE",
                "Lokaliseering EE",
                "Estonian accounting, tax and payment rules: chart of accounts, VAT, KMD with INF A/B, reference numbers and e-arve.",
                "Eesti raamatupidamise, maksu- ja maksereeglid: kontoplaan, käibemaks, KMD koos INF A/B-ga, viitenumbrid ja e-arve."))
            .Provides(new ExtensionPointProvision("finance.setup-pack", ModuleTexts.Of("Estonian chart of accounts, VAT categories and number series", "Eesti kontoplaan, käibemaksukategooriad ja numbriseeriad")))
            .Provides(new ExtensionPointProvision("finance.public-holidays", ModuleTexts.Of("Estonian public holidays", "Eesti riigipühad")))
            .Provides(new ExtensionPointProvision("payments.reference", ModuleTexts.Of("Estonian reference number 7-3-1", "Eesti viitenumber 7-3-1")))
            .Provides(new ExtensionPointProvision("tax-returns.vat-return", ModuleTexts.Of("KMD with INF A/B, VD", "KMD koos INF A/B-ga, VD")))
            .Provides(new ExtensionPointProvision("tax-returns.filing-channel", ModuleTexts.Of("e-MTA", "e-MTA")))
            .Provides(new ExtensionPointProvision("e-invoicing.format", ModuleTexts.Of("e-arve 1.2", "e-arve 1.2")));

        builder
            .CountryPack(new CountryPack(PackCode, "Estonia", [EuLocalizationModule.PackCode]) { Version = EstonianSetup.Version })
            .Provide(SetupPacks.Content, new SetupPackProvider())
            .Provide(PaymentReferences.Schemes, new ReferenceSchemeProvider())
            .Provide(PaymentSlots.PackSetup, new PaymentSetupProvider())
            .Provide(WorkingCalendars.PublicHolidays, new HolidayProvider())
            .Provide(CompanyTimeZones.CountryDefault, new TimeZoneProvider())
            .Provide(EInvoiceSlots.VatCode, new EInvoiceVatCodeProvider())
            .Provide(EInvoiceSlots.ElectronicAddress, new ElectronicAddressProvider())
            .Provide(EInvoiceSlots.PurchaseTaxCategory, new PurchaseTaxCategoryProvider())
            .Provide(LedgerSlots.PackSetup, new LedgerSetupProvider())
            .Provide(InventorySlots.PackSetups, new InventorySetupProvider())
            .Provide(PartySlots.Numbers, new EstonianPartyNumbers.Provider())
            .Provide(PartySlots.RegistrationNumberForm, new EstonianPartyNumbers.FormProvider())
            // Lists of an Estonian company in the Estonian alphabet (docs/specs/list-usability-2.md section 7).
            .Provide(TextCollations.Company, new EstonianCollation.Provider())
            // Personal data: how long a record must be kept before the person's data in it can be erased (RPS §12).
            .Provide(PersonalDataSlots.Retention, new EstonianRetention());

        // An EU party has a foreign VAT number (spec vat-from-item decision 15).
        EstonianPartyVatNumbers.Register(builder);
        EInvoiceProviders.Register(builder, this);

        // KMD with INF A/B, its KMD6 XML, the emta channel and late purchase invoices (spec slice-3/tax-returns §5).
        EstonianVatReturnProviders.Register(builder);

        // The annual report EE-ANNUAL and its XBRL file (docs/specs/annual-report.md section 6, #89).
        EstonianAnnualReportProviders.Register(builder);
    }

    /// <summary>A new Estonian company's time zone: Europe/Tallinn (spec company-time-zone Z2); other countries pass through.</summary>
    private sealed class TimeZoneProvider : IChainedProvider<CompanyTimeZoneDefaultRequest, string?>
    {
        /// <summary>Estonia's IANA time zone.</summary>
        private const string Tallinn = "Europe/Tallinn";

        public string? Provide(CompanyTimeZoneDefaultRequest request, string? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.Country == PackCode ? Tallinn : previous;
        }
    }

    /// <summary>Answers the public holiday slot for holiday set <see cref="EstonianHolidays.SetCode"/>.</summary>
    private sealed class HolidayProvider : IChainedProvider<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>
    {
        public IReadOnlyList<PublicHoliday>? Provide(PublicHolidayRequest request, IReadOnlyList<PublicHoliday>? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.HolidaySet == EstonianHolidays.SetCode ? EstonianHolidays.For(request.Year) : previous;
        }
    }

    /// <summary>Estonia's e-invoice formats: e-arve 1.2 (spec e-invoicing N65).</summary>
    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [EArveFormat.Instance];

    /// <summary>Estonia's channel: the e-invoice operator (spec e-invoicing N65).</summary>
    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [EstonianOperator.Info];

    /// <summary>
    /// The pack's VAT categories as EN 16931 codes (spec e-invoicing N9): goods to another EU country are K (intra-community
    /// supply), exports G, services to an EU business AE (reverse charge), each with its VATEX code.
    /// </summary>
    private sealed class EInvoiceVatCodeProvider : IChainedProvider<EInvoiceVatCodeRequest, EInvoiceVatCode>
    {
        public EInvoiceVatCode Provide(EInvoiceVatCodeRequest request, EInvoiceVatCode previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.TaxCategory switch
            {
                EstonianTaxCategories.EuGoods => new EInvoiceVatCode("K", "VATEX-EU-IC"),
                EstonianTaxCategories.Export => new EInvoiceVatCode("G", "VATEX-EU-G"),
                EstonianTaxCategories.EuServices => new EInvoiceVatCode("AE", "VATEX-EU-AE"),
                _ => previous,
            };
        }
    }

    /// <summary>An Estonian party's electronic address (spec e-invoicing N11): Peppol scheme 0191, the registry code.</summary>
    private sealed class ElectronicAddressProvider : IChainedProvider<EInvoiceElectronicAddressRequest, EInvoiceElectronicAddress?>
    {
        /// <summary>The electronic address scheme of the Estonian business register's codes.</summary>
        private const string RegistryCodeScheme = "0191";

        public EInvoiceElectronicAddress? Provide(EInvoiceElectronicAddressRequest request, EInvoiceElectronicAddress? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.CountryCode == PackCode && !string.IsNullOrWhiteSpace(request.RegistrationNumber)
                ? new EInvoiceElectronicAddress(RegistryCodeScheme, request.RegistrationNumber.Trim())
                : previous;
        }
    }

    /// <summary>The pack's tax category for a received line's VAT (spec e-invoicing N72); none for a rate Estonia does not have.</summary>
    private sealed class PurchaseTaxCategoryProvider : IChainedProvider<EInvoicePurchaseTaxCategoryRequest, string?>
    {
        public string? Provide(EInvoicePurchaseTaxCategoryRequest request, string? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return (request.VatCode, request.Rate) switch
            {
                ("S", 24m) or ("S", 22m) => EstonianTaxCategories.Standard,
                ("S", 13m) => EstonianTaxCategories.Accommodation,
                ("S", 9m) => EstonianTaxCategories.Reduced9,
                ("Z", 0m) => EstonianTaxCategories.Zero,
                ("E", 0m) => EstonianTaxCategories.Exempt,
                ("AE", 0m) => EstonianTaxCategories.ReverseChargePurchase,
                ("K", 0m) => EstonianTaxCategories.ReverseChargeEuGoods,
                _ => previous,
            };
        }
    }

    /// <summary>Answers the reference scheme slot for <see cref="EstonianReferenceNumber.SchemeCode"/>.</summary>
    private sealed class ReferenceSchemeProvider : IChainedProvider<ReferenceSchemeRequest, IPaymentReferenceScheme?>
    {
        public IPaymentReferenceScheme? Provide(ReferenceSchemeRequest request, IPaymentReferenceScheme? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.Code == EstonianReferenceNumber.SchemeCode ? EstonianReferenceNumber.Scheme : previous;
        }
    }

    /// <summary>The payment setup the Estonian pack gives a company that has none: 7-3-1 references, exchange gains 3510 and losses 4510.</summary>
    private sealed class PaymentSetupProvider : IChainedProvider<PaymentPackSetupRequest, PaymentSetupDefaults?>
    {
        public PaymentSetupDefaults? Provide(PaymentPackSetupRequest request, PaymentSetupDefaults? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.PackCode == PackCode
                ? new PaymentSetupDefaults(EstonianReferenceNumber.SchemeCode, EstonianAccounts.RealizedExchangeGains, EstonianAccounts.RealizedExchangeLosses)
                : previous;
        }
    }

    /// <summary>
    /// The inventory setups a company with the Estonian pack at version 12 or later was meant to get (GOODS → 1500 / 4000;
    /// from version 17 also PRODUCTS → 1530 / 4000), so the inventory setup page can warn when the pack skipped one.
    /// </summary>
    private sealed class InventorySetupProvider : IChainedProvider<CompanyId, IReadOnlyList<InventoryPackSetup>>
    {
        public IReadOnlyList<InventoryPackSetup> Provide(CompanyId request, IReadOnlyList<InventoryPackSetup> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(reads);
            // The effective version (spec auto-pack-updates section 3): an automatic update that left nothing waiting counts.
            var version = SetupPacks.EffectiveVersion(request, PackCode, reads) ?? 0;
            return version >= EstonianSetup.ProductsVersion
                ? [.. previous, .. EstonianSetup.InventorySetups, .. EstonianSetup.ProductsSetups]
                : version >= EstonianSetup.InventoryVersion ? [.. previous, .. EstonianSetup.InventorySetups] : previous;
        }
    }

    /// <summary>The ledger setup the Estonian pack gives a company that has none: unrealised exchange gains 3520 and losses 4520, and the year-end result account 2990 (pack version 19).</summary>
    private sealed class LedgerSetupProvider : IChainedProvider<LedgerPackSetupRequest, LedgerSetupDefaults?>
    {
        public LedgerSetupDefaults? Provide(LedgerPackSetupRequest request, LedgerSetupDefaults? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.PackCode == PackCode
                ? new LedgerSetupDefaults(EstonianAccounts.UnrealizedExchangeGains, EstonianAccounts.UnrealizedExchangeLosses, EstonianAccounts.YearEndResult)
                : previous;
        }
    }

    /// <summary>
    /// The Estonian system templates (country <see cref="PackCode"/>): <see cref="EstonianDocumentTemplates.All"/>.
    /// </summary>
    public IReadOnlyList<SystemTemplate> SystemTemplates() => EstonianDocumentTemplates.All;

    /// <summary>Answers the setup pack slot for the Estonian pack code.</summary>
    private sealed class SetupPackProvider : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.PackCode == PackCode ? EstonianSetup.Pack : previous;
        }
    }
}
