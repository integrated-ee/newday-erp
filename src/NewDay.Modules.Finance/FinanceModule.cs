using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The Finance module: company setup, chart of accounts, dimensions, posting groups and posting
/// setup, tax categories and the tax engine, currencies and exchange rates, number series definitions and the setup (country) pack
/// mechanism. Country-neutral: countries plug in through setup packs and the tax slots.
/// <para>
/// Contract names follow the slice spec (<c>company.create</c>, <c>account.create</c>,
/// <c>countrypack.apply</c>, …): the prefix names the record the command is about, not the module.
/// </para>
/// <para>
/// Through <see cref="IHostedModule"/> it brings its server edge (<see cref="FinanceServer"/>): the pack update worker
/// that applies the additive steps of newer country pack versions (docs/specs/auto-pack-updates.md).
/// </para>
/// </summary>
public sealed class FinanceModule : IHostedModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "finance";

    /// <summary>The pack step reactor, of both pack events (docs/specs/auto-pack-updates.md section 2).</summary>
    private static readonly SetupPackHandlers.StepReactor StepReactor = new();

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Finance", "Finants", "Companies, chart of accounts, fiscal years, dimensions, currencies, tax categories and country setup packs.", "Ettevõtted, kontoplaan, majandusaastad, dimensioonid, valuutad, maksukategooriad ja riigipaketid."));
        builder.ExtensionPoint(new ExtensionPointDefinition("finance.setup-pack", ModuleTexts.Of("Country setup pack", "Riigipakett"), ModuleTexts.Of("The chart of accounts, tax categories and setup a country pack applies to a company.", "Riigipaketi kontoplaan, maksukategooriad ja seadistus, mis ettevõttele rakendatakse.")));
        builder.ExtensionPoint(new ExtensionPointDefinition("finance.public-holidays", ModuleTexts.Of("Public holidays", "Riigipühad"), ModuleTexts.Of("Public holidays for calendars and due dates.", "Riigipühad kalendrite ja tähtaegade jaoks.")));
        builder.ExtensionPoint(new ExtensionPointDefinition("finance.exchange-rates", ModuleTexts.Of("Exchange rates", "Valuutakursid"), ModuleTexts.Of("Where exchange rates come from.", "Kust valuutakursid tulevad.")));
        builder
            .Event<CompanyCreated>()
            .Event<CompanyTimeZoneChanged>()
            .Event<CompanyCountryChanged>()
            .Event<FiscalYearOpened>()
            .Event<AccountCreated>()
            .Event<AccountUpdated>()
            .Event<DimensionCreated>()
            .Event<DimensionValueCreated>()
            .Event<GlobalDimensionsSet>()
            .Event<DimensionSetRegistered>()
            .Event<CustomerPostingGroupCreated>()
            .Event<CustomerPostingGroupUpdated>()
            .Event<VendorPostingGroupCreated>()
            .Event<VendorPostingGroupUpdated>()
            .Event<ProductPostingGroupCreated>()
            .Event<ProductPostingGroupUpdated>()
            .Event<ResourcePostingGroupCreated>()
            .Event<ResourcePostingGroupUpdated>()
            .Event<GeneralPostingSetupSet>()
            .Event<TaxCategoryCreated>()
            .Event<TaxCategoryUpdated>()
            .Event<TaxRateSet>()
            .Event<TaxTreatmentMappingSet>()
            .Event<CountryPackApplied>()
            .Event<CountryPackAdditionsApplied>()
            .Event<CountryPackAdditionsRefused>()
            .Event<CountryPackUpdateAcknowledged>()
            .Event<CurrencyCreated>()
            .Event<ExchangeRateSet>()
            .Projection<CompanyState>(FinanceStreams.CompanyCategory, CompanyHandlers.ApplyCompany)
            .Projection<FiscalYearState>(FinanceStreams.FiscalYearCategory, CompanyHandlers.ApplyFiscalYear)
            .Projection<AccountState>(FinanceStreams.AccountCategory, AccountHandlers.Apply)
            .Projection<DimensionState>(FinanceStreams.DimensionCategory, DimensionHandlers.ApplyDimension)
            .Projection<DimensionValueState>(FinanceStreams.DimensionValueCategory, DimensionHandlers.ApplyValue)
            .Projection<GlobalDimensionsState>(FinanceStreams.GlobalDimensionsCategory, DimensionHandlers.ApplyGlobal)
            .Projection<DimensionSetState>(FinanceStreams.DimensionSetCategory, DimensionHandlers.ApplySet)
            .Projection<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroupCategory, PostingHandlers.ApplyCustomerGroup)
            .Projection<VendorPostingGroupState>(FinanceStreams.VendorPostingGroupCategory, VendorPostingGroupHandlers.Apply)
            .Projection<ProductPostingGroupState>(FinanceStreams.ProductPostingGroupCategory, PostingHandlers.ApplyProductGroup)
            .Projection<ResourcePostingGroupState>(FinanceStreams.ResourcePostingGroupCategory, ResourcePostingGroupHandlers.Apply)
            .Projection<GeneralPostingSetupState>(FinanceStreams.GeneralPostingSetupCategory, PostingHandlers.ApplyGeneralSetup)
            .Projection<TaxCategoryState>(FinanceStreams.TaxCategoryCategory, TaxHandlers.Apply)
            .Projection<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMappingCategory, TaxTreatmentMappingHandlers.Apply)
            .Projection<AppliedSetupPackState>(FinanceStreams.SetupPackCategory, SetupPackHandlers.ApplyPack)
            .SyncProjection<AppliedSetupPacksRow>(AppliedSetupPacks.Category, [typeof(CountryPackApplied)], AppliedSetupPacks.Key, AppliedSetupPacks.Apply)
            .SyncProjection<FinanceAccountUsesRow>(AccountUses.Category, AccountUses.Events, AccountUses.Key, AccountUses.Apply)
            .Provide(FinanceSlots.AccountUses, new AccountUses.Provider())

            // The due-date rule (docs/specs/reservation-due-date-numbering-rules.md Model §2, ADR 0041): asked by
            // sales.post-invoice and purchase.post-invoice for an invoice posted without a due date.
            .DecisionRule(
                FinanceSlots.DueDate,
                ModuleTexts.Of("Due date", "Maksetähtaeg"),
                ModuleTexts.Of(
                    "The due date of an invoice posted without one. Built-in: the document date plus the party's payment terms.",
                    "Ilma maksetähtajata sisestatud arve maksetähtaeg. Sisseehitatud reegel: dokumendi kuupäev pluss osapoole maksetingimuse päevad."))
            .CompanyCountryPacks(new CompanyCountryPackReader())
            .Projection<CurrencyState>(FinanceStreams.CurrencyCategory, CurrencyHandlers.Apply)
            .Record<CalendarState>(FinanceStreams.CalendarCategory)
            .Record<CompanyDetails>(FinanceStreams.CompanyDetailsCategory)
            .Handle<CreateCompany>(CompanyHandlers.Create)
            .Handle<OpenFiscalYear>(CompanyHandlers.OpenYear)
            .Handle<SetCompanyTimeZone>(CompanyHandlers.SetTimeZone)
            .Handle<SetCompanyCountry>(CompanyHandlers.SetCountry)
            .Default(new CompanyHandlers.TimeZoneDefaulter())
            .Provide(CompanyTime.Zone, new CompanyHandlers.ZoneProvider())
            .Handle<SetCompanyDetails>(CompanyDetailsHandlers.Set)
            .Handle<RestoreCompanyDetailsVersion>(CompanyDetailsHandlers.Restore)
            .Validate(new CompanyDetailsHandlers.GenericRestoreGuard())
            // The kernel's company.archive and company.unarchive need a company that exists (spec company-archive CA8).
            .Validate<ArchiveCompany>(new CompanyHandlers.ArchiveCompanyGuard())
            .Validate<UnarchiveCompany>(new CompanyHandlers.ArchiveCompanyGuard())
            .Handle<CreateAccount>(AccountHandlers.Create)
            .Handle<UpdateAccount>(AccountHandlers.Update)
            .Handle<CreateDimension>(DimensionHandlers.Create)
            .Handle<CreateDimensionValue>(DimensionHandlers.CreateValue)
            .Handle<SetGlobalDimensions>(DimensionHandlers.SetGlobal)
            .Handle<CreateCustomerPostingGroup>(PostingHandlers.CreateCustomerGroup)
            .Handle<UpdateCustomerPostingGroup>(PostingHandlers.UpdateCustomerGroup)
            .Handle<CreateVendorPostingGroup>(VendorPostingGroupHandlers.Create)
            .Handle<UpdateVendorPostingGroup>(VendorPostingGroupHandlers.Update)
            .Handle<CreateProductPostingGroup>(PostingHandlers.CreateProductGroup)
            .Handle<UpdateProductPostingGroup>(PostingHandlers.UpdateProductGroup)
            .Handle<CreateResourcePostingGroup>(ResourcePostingGroupHandlers.Create)
            .Handle<UpdateResourcePostingGroup>(ResourcePostingGroupHandlers.Update)
            .Handle<SetGeneralPostingSetup>(PostingHandlers.SetGeneralSetup)
            .Handle<CreateTaxCategory>(TaxHandlers.CreateCategory)
            .Handle<UpdateTaxCategory>(TaxHandlers.UpdateCategory)
            .Handle<SetTaxRate>(TaxHandlers.SetRate)
            .Handle<SetTaxTreatmentMapping>(TaxTreatmentMappingHandlers.Set)
            .Handle<ApplyCountryPack>(SetupPackHandlers.Apply)
            .Handle<ApplyCountryPackAdditions>(SetupPackHandlers.ApplyAdditions)
            .Handle<RecordCountryPackAdditionsRefusal>(SetupPackHandlers.RecordRefusal)
            .Handle<AcknowledgeCountryPackUpdate>(SetupPackHandlers.Acknowledge)
            .Handle<CreateCurrency>(CurrencyHandlers.Create)
            .Handle<SetExchangeRate>(CurrencyHandlers.SetRate)
            .Handle<ImportExchangeRates>(CurrencyHandlers.Import)
            .Handle<CreateCalendar>(CalendarHandlers.Create)
            .Handle<UpdateCalendar>(CalendarHandlers.Update)
            .ScheduledInput<ImportExchangeRates>(nameof(ImportExchangeRates.RateDate), nameof(ImportExchangeRates.BaseCurrency), nameof(ImportExchangeRates.Rates), nameof(ImportExchangeRates.Quotation))
            .React(new CompanyHandlers.PeriodReactor())
            .React<CountryPackApplied>(StepReactor)
            .React<CountryPackAdditionsApplied>(StepReactor);
        FinanceReads.Register(builder);

        // A refusal for a closed period suggests period.reopen (spec K8), so people and agents can run it; the accounting
        // period record offers period.close beside it (docs/specs/ui-polish.md U44).
        builder.Surface<ReopenPeriod>();
        builder.PeriodOpener<OpenFiscalYear>();
        builder.Surface<ClosePeriod>();

        // number-series.define is offered under setup.admin on REST, MCP and the UI (numbering-rules decision 26, Villem
        // 9 Dec 2026); only a person commits a member or a continued series (IPersonCommitRule, checked by the kernel).
        // The host's index of the company's prefixes (RDN78) is in the contracts but internal: the gateway never offers it.
        builder.Surface<DefineNumberSeries>();
        builder.Surface<IndexNumberSeriesPrefixes>();
    }

    /// <summary>Adds the module's server edge: the pack update worker (<see cref="FinanceServer"/>).</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="context">The host context.</param>
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        FinanceServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ArgumentNullException.ThrowIfNull(routes);
}
