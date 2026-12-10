using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU;

/// <summary>
/// The EU pack: rules shared by EU member states. Slice 2 brings the ECB daily reference rates
/// (spec docs/specs/slice-2/currencies.md §4–5): the TARGET publication calendar of the <c>ECB</c>
/// source through <see cref="ExchangeRateCalendars.Slot"/>, and the regional setup pack <c>EU</c>, which
/// gives a company in euros the daily <c>ecb-rates</c> import schedule. Slice 3 adds a party's VAT treatment from
/// its VAT number's prefix for tax returns (<see cref="EuVatNumbers"/>). EN 16931 and VIES arrive with their issues. Registers through the same <see cref="IModuleBuilder"/> as every other module.
/// </summary>
public sealed class EuLocalizationModule : IModule, IBankFileFormats, IEInvoiceProviderSource
{
    /// <summary>The pack code.</summary>
    public const string PackCode = "EU";

    /// <summary>The version of the EU setup pack.</summary>
    public const int PackVersion = 1;

    /// <summary>The localization's own version (spec system-modules §4: a localization ships with its own version).</summary>
    public const string ModuleVersion = "1.0.0";

    /// <summary>The code of the ECB rate import schedule the pack creates.</summary>
    public const string EcbScheduleCode = "ecb-rates";

    /// <summary>The name of that schedule.</summary>
    public const string EcbScheduleName = "ECB exchange rates";

    /// <summary>When it runs: hourly 17:00 to 22:00 Monday to Friday, Frankfurt time (the ECB publishes around 16:00 CET; the later runs retry a failed or late publication).</summary>
    public static readonly Recurrence EcbRecurrence = new("0 17-22 * * 1-5", "Europe/Berlin");

    /// <summary>ISO 20022 camt.053 (.001.02 and .001.08), EU-wide (spec docs/specs/slice-3/bank.md).</summary>
    public IReadOnlyList<IBankStatementFormat> StatementFormats { get; } = [new Camt053Format()];

    /// <summary>ISO 20022 pain.001.001.09, EU-wide (spec docs/specs/slice-3/bank.md).</summary>
    public IReadOnlyList<IPaymentFileFormat> PaymentFileFormats { get; } = [new Pain001Format()];

    /// <inheritdoc />
    public string Name => "localization.eu";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // What the System and modules page shows of this localization (spec system-modules §4).
        builder
            .About(ModuleTexts.About(
                ModuleVersion,
                "Localization EU",
                "Lokaliseering EL",
                "Rules shared by EU member states: ECB reference rates, Peppol e-invoices, ISO 20022 bank files and VAT numbers.",
                "EL liikmesriikide ühised reeglid: EKP viitekursid, Peppoli e-arved, ISO 20022 pangafailid ja käibemaksukohustuslase numbrid."))
            .Provides(new ExtensionPointProvision("finance.setup-pack", ModuleTexts.Of("ECB rate schedule", "EKP kursside ajakava")))
            .Provides(new ExtensionPointProvision("finance.exchange-rates", ModuleTexts.Of("ECB reference rates", "EKP viitekursid")))
            .Provides(new ExtensionPointProvision("e-invoicing.format", ModuleTexts.Of("Peppol BIS Billing 3.0", "Peppol BIS Billing 3.0")))
            .Provides(new ExtensionPointProvision("bank.file-format", ModuleTexts.Of("ISO 20022 camt.053 and pain.001", "ISO 20022 camt.053 ja pain.001")));

        builder
            .CountryPack(new CountryPack(PackCode, "European Union", []) { Version = PackVersion })
            .Provide(ExchangeRateCalendars.Slot, new EcbCalendarProvider())
            .Provide(SetupPacks.Content, new SetupPackProvider())
            .Provide(TaxSlots.PartyTreatment, new EuVatNumbers.Provider());
        EInvoiceProviders.Register(builder, this);
    }

    /// <summary>The EU's e-invoice formats: Peppol BIS Billing 3.0 (spec e-invoicing N59).</summary>
    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [PeppolBisBillingFormat.Instance];

    /// <summary>The EU ships no channel in this slice (no Peppol access point).</summary>
    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [];

    /// <summary>The EU setup pack: the <c>ecb-rates</c> schedule, skipped by a company whose base currency is not EUR.</summary>
    public static SetupPack Pack { get; } = BuildPack();

    /// <summary>The ECB import schedule, for a company in euros that has no schedule with its code yet.</summary>
    private static SetupPack BuildPack()
    {
        var arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["source"] = EcbReferenceRates.SourceCode });
        var step = new ScheduledStep(ContractNameAttribute.Of(typeof(ImportExchangeRates))!, arguments);
        return new SetupPackBuilder(PackCode, PackVersion, null)
            .Step(new SetupStep(
                "schedule:" + EcbScheduleCode,
                PackStepKind.Delegating, // a schedule runs commands later, so a person turns it on
                id => new CreateSchedule(id, EcbScheduleCode, EcbScheduleName, [step], EcbRecurrence),
                (company, reads) =>
                    reads.Get<CompanyState>(FinanceStreams.Company(company))?.BaseCurrency != "EUR"
                    || reads.Get<ScheduleState>(Schedules.Record(company, EcbScheduleCode)) is not null))
            .Build();
    }

    /// <summary>Answers the calendar slot for the <c>ECB</c> source with the TARGET closing days.</summary>
    private sealed class EcbCalendarProvider : IChainedProvider<RateCalendarRequest, RateCalendar?>
    {
        public RateCalendar? Provide(RateCalendarRequest request, RateCalendar? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Source != EcbReferenceRates.SourceCode)
            {
                return previous;
            }

            var closing = Enumerable.Range(request.From.Year, Math.Max(0, request.To.Year - request.From.Year + 1))
                .SelectMany(TargetCalendar.ClosingDays)
                .Where(d => d >= request.From && d <= request.To)
                .ToArray();
            return new RateCalendar(TargetCalendar.PublishingDays, closing);
        }
    }

    /// <summary>Answers the setup pack slot for the EU pack code.</summary>
    private sealed class SetupPackProvider : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.PackCode == PackCode ? Pack : previous;
        }
    }
}
