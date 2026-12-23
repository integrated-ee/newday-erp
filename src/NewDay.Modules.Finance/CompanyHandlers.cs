using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers, projections and the period reactor of companies and fiscal years.</summary>
internal static partial class CompanyHandlers
{
    public static Decision Create(CreateCompany c, IReadContext reads)
    {
        if (c.CompanyId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(FinanceErrors.CompanyIdRequired, "Give the new company an id.", "companyId", "company-id-set"));
        }

        var context = reads.Context.Company.Value;
        if (context != Guid.Empty && context != c.CompanyId)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyContextMismatch,
                $"The command runs in company {context}, but creates company {c.CompanyId}; run it tenant-wide or in the new company.",
                "companyId",
                "company-context"));
        }

        var company = new CompanyId(c.CompanyId);
        if (reads.Use<CompanyState, bool>(FinanceStreams.Company(company), s => s is not null))
        {
            return Decision.Refuse(new TypedError(FinanceErrors.CompanyExists, $"Company {company} already exists.", "companyId", "company-unique"));
        }

        var errors = new List<TypedError>();
        if (Rules.IsBlank(c.Name))
        {
            errors.Add(new TypedError(FinanceErrors.CompanyNameRequired, "The company needs a name.", "name", "name-required"));
        }

        if (c.BaseCurrency is null || !CurrencyPattern().IsMatch(c.BaseCurrency))
        {
            errors.Add(new TypedError(FinanceErrors.CompanyCurrencyInvalid, $"'{c.BaseCurrency}' is not an ISO 4217 code of three uppercase letters.", "baseCurrency", "currency-code"));
        }

        if (c.BaseCurrencyDecimals is < 0 or > 4)
        {
            errors.Add(new TypedError(FinanceErrors.CompanyCurrencyInvalid, "Currency decimals must be 0 to 4.", "baseCurrencyDecimals", "currency-decimals"));
        }

        if (c.Country is null || !CountryCodes.IsKnown(c.Country, company, reads))
        {
            errors.Add(CountryInvalid(c.Country));
        }

        if (c.FiscalYearStart.Day != 1)
        {
            errors.Add(StartInvalid("fiscalYearStart"));
        }

        // Blank means "not given" (open question 5); the defaulter has already put the pack's proposal there.
        var timeZone = Rules.IsBlank(c.TimeZone) ? null : c.TimeZone;
        if (timeZone is not null && !CompanyTime.IsTimeZone(timeZone))
        {
            errors.Add(TimeZoneInvalid(timeZone));
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var decision = Decision.Emit(
            FinanceStreams.Company(company),
            new CompanyCreated(c.CompanyId, c.Name, c.RegistrationNo, c.BaseCurrency!, c.BaseCurrencyDecimals, c.Country!, c.FiscalYearStart, timeZone));

        // Periods are the kernel's and belong to the context's company: they can open in this plan
        // only when the plan runs in the new company.
        return context == c.CompanyId ? decision.AndEmit(FinanceStreams.FiscalYear(company, c.FiscalYearStart.Year), YearOpened(company, c.FiscalYearStart)) : decision;
    }

    /// <summary>
    /// <c>company.set-time-zone</c> (spec company-time-zone Z7–Z14): a new company version with the new zone; the zone it
    /// already has saves nothing.
    /// </summary>
    public static Decision SetTimeZone(SetCompanyTimeZone c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyContextRequired, "A company's time zone is set in the company: run the command in the company's context.", rule: "company-context"));
        }

        var stream = FinanceStreams.Company(company);
        if (reads.Get<CompanyState>(stream) is not { } state)
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        if (Rules.IsBlank(c.TimeZone))
        {
            return Decision.Refuse(new TypedError(FinanceErrors.CompanyTimeZoneRequired, "Enter the company's time zone, e.g. Europe/Berlin.", "timeZone", "time-zone-required"));
        }

        if (!CompanyTime.IsTimeZone(c.TimeZone))
        {
            return Decision.Refuse(TimeZoneInvalid(c.TimeZone));
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            return Decision.Refuse(VersionConflict(expected, state));
        }

        return string.Equals(c.TimeZone, state.TimeZone, StringComparison.Ordinal)
            ? Decision.None
            : Decision.Emit(stream, new CompanyTimeZoneChanged(state.CompanyId, c.TimeZone, state.TimeZone));
    }

    /// <summary>
    /// <c>company.set-country</c> (spec parties section 9): a new company version with the new country, refused while a
    /// country pack is applied. Modules whose own records depend on the country validate the command too.
    /// </summary>
    public static Decision SetCountry(SetCompanyCountry c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind is ActorKind.Agent or ActorKind.Plugin)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyCountryNeedsPerson,
                "Only a person can change the company's country (it is part of the seller's address on e-invoices).",
                rule: "person-required"));
        }

        var company = reads.Context.Company;
        if (company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyContextRequired, "A company's country is corrected in the company: run the command in the company's context.", rule: "company-context"));
        }

        var stream = FinanceStreams.Company(company);
        if (reads.Get<CompanyState>(stream) is not { } state)
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            return Decision.Refuse(VersionConflict(expected, state));
        }

        // Before the check of the code: a stored country is never refused (section 8).
        if (string.Equals(c.Country, state.Country, StringComparison.Ordinal))
        {
            return Decision.None;
        }

        if (c.Country is null || !CountryCodes.IsKnown(c.Country, company, reads))
        {
            return Decision.Refuse(CountryInvalid(c.Country));
        }

        if (reads.Get<AppliedSetupPacksRow>(AppliedSetupPacks.Row(company)) is { } applied)
        {
            var packs = string.Join(", ", applied.Packs);
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyCountryPackApplied,
                $"The country stays {state.Country}: the company has the country pack {packs}, whose accounts, tax categories and series are its setup.",
                "country",
                "no-country-pack",
                args: ErrorArgs.Of(("packs", packs))));
        }

        return Decision.Emit(stream, new CompanyCountryChanged(state.CompanyId, c.Country, state.Country)).AndWarn(new TypedError(
            FinanceErrors.SentEInvoicesKeepCountry,
            $"E-invoices already sent keep the country {state.Country}; those made from now on, also for older invoices, get {c.Country}. If an e-invoice channel is in use, check the company's address there.",
            "country",
            "sent-e-invoices-stay",
            args: ErrorArgs.Of(("previousCountry", state.Country))));
    }

    public static Decision OpenYear(OpenFiscalYear c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyContextRequired, "A fiscal year opens in a company: run the command in the company's context.", rule: "company-context"));
        }

        var firstStart = reads.Use<CompanyState, DateOnly?>(FinanceStreams.Company(company), s => s?.FiscalYearStart);
        if (firstStart is not { } fiscalYearStart)
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        if (c.Start.Day != 1 || c.Start.Month != fiscalYearStart.Month)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyFiscalYearStartInvalid,
                FormattableString.Invariant($"The company's fiscal years start on day 1 of month {fiscalYearStart.Month}."),
                "start",
                "fiscal-year-starts-on-company-start"));
        }

        var opened = YearOpened(company, c.Start);

        // One value read of the calendar: whether the year is free, and whether it adjoins the years
        // already open (the first year may stand alone; later and earlier years must not leave a gap).
        var (free, adjoins, empty) = reads.Use<PeriodCalendar, (bool Free, bool Adjoins, bool Empty)>(
            Periods.Calendar(company),
            calendar => calendar is null || calendar.Periods.Count == 0
                ? (true, false, true)
                : (!calendar.Periods.Any(p => p.Start <= opened.End && opened.Start <= p.End),
                   calendar.Periods.Any(p => p.End == opened.Start.AddDays(-1) || p.Start == opened.End.AddDays(1)),
                   false));
        if (!free)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyFiscalYearOverlaps,
                FormattableString.Invariant($"Some days from {opened.Start:yyyy-MM-dd} to {opened.End:yyyy-MM-dd} are already in an accounting period."),
                "start",
                "fiscal-year-free"));
        }

        if (!empty && !adjoins)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyFiscalYearGap,
                FormattableString.Invariant($"A fiscal year from {opened.Start:yyyy-MM-dd} would leave days without a period next to the years already open; open the years in between first."),
                "start",
                "fiscal-years-contiguous"));
        }

        return Decision.Emit(FinanceStreams.FiscalYear(company, c.Start.Year), opened);
    }

    public static CompanyState? ApplyCompany(CompanyState? state, Event e) => e switch
    {
        CompanyCreated c => new CompanyState(c.CompanyId, c.Name, c.RegistrationNo, c.BaseCurrency, c.BaseCurrencyDecimals, c.Country, c.FiscalYearStart, 1, c.TimeZone),
        CompanyTimeZoneChanged z when state is not null => state with { TimeZone = z.TimeZone, Version = state.Version + 1 },
        CompanyCountryChanged c when state is not null => state with { Country = c.Country, Version = state.Version + 1 },
        _ => state,
    };

    public static FiscalYearState? ApplyFiscalYear(FiscalYearState? state, Event e) =>
        e is FiscalYearOpened y ? new FiscalYearState(y.Start, y.End) : state;

    private static FiscalYearOpened YearOpened(CompanyId company, DateOnly start) => new(company.Value, start, FiscalYears.End(start));

    private static TypedError VersionConflict(long expected, CompanyState state) => new(
        FinanceErrors.CompanyVersionConflict,
        FormattableString.Invariant($"The change was made against version {expected} of the company, but it is at version {state.Version}."),
        "expectedVersion",
        "version-current");

    private static TypedError CountryInvalid(string? country)
    {
        var instead = CountryCodes.Instead(country ?? "");
        return new TypedError(
            FinanceErrors.CompanyCountryInvalid,
            $"'{country}' is not an ISO 3166-1 alpha-2 code of two uppercase letters{(instead is null ? "" : $"; the code is {instead}")}.",
            "country",
            "country-code",
            args: ErrorArgs.Of(("instead", instead)));
    }

    private static TypedError TimeZoneInvalid(string timeZone) =>
        new(FinanceErrors.CompanyTimeZoneInvalid, $"'{timeZone}' is not an IANA time zone the server knows, e.g. Europe/Berlin or UTC.", "timeZone", "iana-time-zone");

    private static TypedError StartInvalid(string field) =>
        new(FinanceErrors.CompanyFiscalYearStartInvalid, "A fiscal year starts on the first day of a month.", field, "fiscal-year-starts-on-first-day");

    [GeneratedRegex(@"^[A-Z]{3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();

    /// <summary>
    /// Finance's check of the kernel's archive commands (spec company-archive CA8, CA11), as modules validate
    /// <c>record.restore-version</c>: a company that <c>company.create</c> never created in this tenant is neither archived
    /// nor unarchived (<see cref="FinanceErrors.CompanyNotFound"/>). An empty company is the kernel's to refuse (CA7).
    /// </summary>
    internal sealed class ArchiveCompanyGuard : ICommandValidator<ArchiveCompany>, ICommandValidator<UnarchiveCompany>
    {
        public IEnumerable<TypedError> Validate(ArchiveCompany command, IReadContext reads) => Check(reads);

        public IEnumerable<TypedError> Validate(UnarchiveCompany command, IReadContext reads) => Check(reads);

        private static IEnumerable<TypedError> Check(IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            return reads.Context.Company.Value == Guid.Empty || Rules.CompanyExists(reads) ? [] : [Rules.CompanyNotFound()];
        }
    }

    /// <summary>
    /// Fills an omitted or blank <see cref="CreateCompany.TimeZone"/> with the zone the country's localization pack
    /// proposes (<see cref="CompanyTimeZones.CountryDefault"/>), or none (spec company-time-zone Z2–Z4). Pure.
    /// </summary>
    internal sealed class TimeZoneDefaulter : ICommandDefaulter<CreateCompany>
    {
        public CreateCompany Default(CreateCompany command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return Rules.IsBlank(command.TimeZone)
                ? command with { TimeZone = reads.Provide(CompanyTimeZones.CountryDefault, new CompanyTimeZoneDefaultRequest(command.Country ?? "")) }
                : command;
        }
    }

    /// <summary>Answers <see cref="CompanyTime.Zone"/> from the company's state (null when it has none or does not exist).</summary>
    internal sealed class ZoneProvider : IChainedProvider<CompanyTimeZoneRequest, string?>
    {
        public string? Provide(CompanyTimeZoneRequest request, string? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            return request.Company.Value == Guid.Empty
                ? previous
                : reads.Use<CompanyState, string?>(FinanceStreams.Company(request.Company), s => s?.TimeZone) ?? previous;
        }
    }

    /// <summary>Opens the kernel periods of a fiscal year: one <c>period.open</c> per month, in the same plan.</summary>
    internal sealed class PeriodReactor : ISyncReactor<FiscalYearOpened>
    {
        public IEnumerable<Command> React(FiscalYearOpened @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            var company = new CompanyId(@event.CompanyId);
            if (reads.Context.Company != company)
            {
                throw new InvalidOperationException("A fiscal year opens only in its own company's context.");
            }

            return Enumerable.Range(0, 12)
                .Select(i => @event.Start.AddMonths(i))
                .Select(start => new OpenPeriod(FiscalYears.OpenPeriodCommandId(reads.Context.Tenant, company, start), start, start.AddMonths(1).AddDays(-1)))
                .ToArray();
        }
    }
}
