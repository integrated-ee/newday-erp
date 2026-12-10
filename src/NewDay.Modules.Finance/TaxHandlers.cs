using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers and projection of tax categories and their rate tables.</summary>
internal static class TaxHandlers
{
    public static Decision CreateCategory(CreateTaxCategory c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.Code))
        {
            errors.Add(new TypedError(FinanceErrors.TaxCodeInvalid, $"'{c.Code}' is not a valid code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", "code", "code-format"));
        }

        if (Rules.IsBlank(c.Name))
        {
            errors.Add(NameRequired());
        }

        if (!Enum.IsDefined(c.Treatment))
        {
            errors.Add(new TypedError(FinanceErrors.TaxTreatmentInvalid, "The treatment must be one of the defined tax treatments.", "treatment", "treatment-defined"));
        }

        var rates = c.Rates ?? [];
        for (var i = 0; i < rates.Count; i++)
        {
            if (rates[i] is null)
            {
                errors.Add(RateInvalid(FormattableString.Invariant($"rates[{i}]"), "A rate row is missing."));
                continue;
            }

            if (CheckPercent(c.Treatment, rates[i].Percent) is { } problem)
            {
                errors.Add(RateInvalid(FormattableString.Invariant($"rates[{i}].percent"), problem));
            }

            if (rates.Take(i).Any(r => r is not null && r.ValidFrom == rates[i].ValidFrom))
            {
                errors.Add(new TypedError(
                    FinanceErrors.TaxRateDuplicateDate,
                    FormattableString.Invariant($"Two rates are valid from {rates[i].ValidFrom:yyyy-MM-dd}."),
                    FormattableString.Invariant($"rates[{i}].validFrom"),
                    "rate-date-unique"));
            }
        }

        if (c.Treatment == TaxTreatment.Normal && rates.Count == 0)
        {
            errors.Add(new TypedError(FinanceErrors.TaxRateRequired, "A normal tax category needs at least one rate.", "rates", "rate-required"));
        }

        CheckTaxPoint(c.TaxPoint, errors);
        CheckAccounts(company, c.PayableAccount, c.DeductibleAccount, c.ReverseChargePayableAccount, reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.TaxCategory(company, c.Code);
        if (reads.Get<TaxCategoryState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.TaxCategoryDuplicate,
                $"Tax category {c.Code} already exists.",
                "code",
                "tax-category-unique",
                new SuggestedCommand(Rules.Name<UpdateTaxCategory>(), "Change the existing category, or add a rate with tax.set-rate.")));
        }

        return Decision.Emit(stream, new TaxCategoryCreated(
            c.Code,
            c.Name,
            c.Treatment,
            rates.OrderBy(r => r.ValidFrom).ToArray(),
            c.TaxPoint,
            c.PayableAccount,
            c.DeductibleAccount,
            c.ReverseChargePayableAccount,
            c.ReportCode,
            c.InvoiceNote));
    }

    public static Decision UpdateCategory(UpdateTaxCategory c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = Rules.IsCode(c.Code) ? FinanceStreams.TaxCategory(company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<TaxCategoryState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(CategoryNotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && Rules.IsBlank(c.Name))
        {
            errors.Add(NameRequired());
        }

        if (c.TaxPoint is not null)
        {
            CheckTaxPoint(c.TaxPoint, errors);
        }

        CheckAccounts(company, c.PayableAccount, c.DeductibleAccount, c.ReverseChargePayableAccount, reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            TaxPoint = c.TaxPoint ?? state.TaxPoint,
            PayableAccount = c.PayableAccount ?? state.PayableAccount,
            DeductibleAccount = c.DeductibleAccount ?? state.DeductibleAccount,
            ReverseChargePayableAccount = c.ReverseChargePayableAccount ?? state.ReverseChargePayableAccount,
            ReportCode = c.ReportCode ?? state.ReportCode,
            InvoiceNote = c.InvoiceNote ?? state.InvoiceNote,
        };

        // Rates is the same list instance in both, so record equality compares the settings only.
        return next == state
            ? Decision.None
            : Decision.Emit(stream, new TaxCategoryUpdated(
                state.Code,
                state.Version + 1,
                next.Name,
                next.TaxPoint,
                next.PayableAccount,
                next.DeductibleAccount,
                next.ReverseChargePayableAccount,
                next.ReportCode,
                next.InvoiceNote));
    }

    public static Decision SetRate(SetTaxRate c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var stream = Rules.IsCode(c.Category) ? FinanceStreams.TaxCategory(reads.Context.Company, c.Category) : default;
        var state = Rules.IsCode(c.Category) ? reads.Get<TaxCategoryState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(CategoryNotFound(c.Category, "category"));
        }

        if (CheckPercent(state.Treatment, c.Percent) is { } problem)
        {
            return Decision.Refuse(RateInvalid("percent", problem));
        }

        return state.Rates.Any(r => r.ValidFrom == c.ValidFrom && r.Percent == c.Percent)
            ? Decision.None
            : Decision.Emit(stream, new TaxRateSet(state.Code, state.Version + 1, c.ValidFrom, c.Percent));
    }

    public static TaxCategoryState? Apply(TaxCategoryState? state, Event e) => e switch
    {
        TaxCategoryCreated c => new TaxCategoryState(
            c.Code, c.Name, c.Treatment, c.Rates, c.TaxPoint, c.PayableAccount, c.DeductibleAccount, c.ReverseChargePayableAccount, c.ReportCode, c.InvoiceNote, 1),
        TaxCategoryUpdated u when state is not null => state with
        {
            Name = u.Name,
            TaxPoint = u.TaxPoint,
            PayableAccount = u.PayableAccount,
            DeductibleAccount = u.DeductibleAccount,
            ReverseChargePayableAccount = u.ReverseChargePayableAccount,
            ReportCode = u.ReportCode,
            InvoiceNote = u.InvoiceNote,
            Version = u.Version,
        },
        TaxRateSet r when state is not null => state with
        {
            Rates = state.Rates.Where(x => x.ValidFrom != r.ValidFrom).Append(new TaxRate(r.ValidFrom, r.Percent)).OrderBy(x => x.ValidFrom).ToArray(),
            Version = r.Version,
        },
        _ => state,
    };

    public static TypedError CategoryNotFound(string? code, string? field) => new(
        FinanceErrors.TaxCategoryNotFound,
        $"Tax category '{code}' does not exist.",
        field,
        "tax-category-exists",
        new SuggestedCommand(Rules.Name<CreateTaxCategory>(), "Create the tax category first."));

    private static string? CheckPercent(TaxTreatment treatment, decimal percent)
    {
        if (percent is < 0m or > 100m)
        {
            return "A rate is between 0 and 100 percent.";
        }

        if (decimal.Round(percent, 4) != percent)
        {
            return "A rate has at most 4 decimals.";
        }

        return percent != 0m && treatment is TaxTreatment.ZeroRated or TaxTreatment.Exempt or TaxTreatment.OutsideScope
            ? $"A {treatment} category charges no tax; its rates must be 0."
            : null;
    }

    private static void CheckTaxPoint(TaxPointRule? rule, List<TypedError> errors)
    {
        var valid = rule is not null && (rule.Basis == TaxPointBasis.DayOfFollowingMonthOrDocumentDate
            ? rule.DayOfFollowingMonth is >= 1 and <= 28
            : rule.DayOfFollowingMonth is null && Enum.IsDefined(rule.Basis));
        if (!valid)
        {
            errors.Add(new TypedError(
                FinanceErrors.TaxPointInvalid,
                "A tax point rule needs a basis; a day of the following month (1–28) is given only with the day-of-following-month basis.",
                "taxPoint",
                "tax-point-rule"));
        }
    }

    private static void CheckAccounts(CompanyId company, string? payable, string? deductible, string? reverseCharge, IReadContext reads, List<TypedError> errors)
    {
        Rules.CheckOptionalAccount(company, payable, "payableAccount", reads, errors);
        Rules.CheckOptionalAccount(company, deductible, "deductibleAccount", reads, errors);
        Rules.CheckOptionalAccount(company, reverseCharge, "reverseChargePayableAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, payable, "payableAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, deductible, "deductibleAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, reverseCharge, "reverseChargePayableAccount", reads, errors);
    }

    private static TypedError NameRequired() => new(FinanceErrors.TaxNameRequired, "The tax category needs a name.", "name", "name-required");

    private static TypedError RateInvalid(string field, string message) => new(FinanceErrors.TaxRateInvalid, message, field, "rate-range");
}
