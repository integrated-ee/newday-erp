using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>Handlers of contracts as master data (spec contracts C1–C5, C19–C22). Pure.</summary>
internal static class ContractHandlers
{
    public static Decision Create(CreateContract c, IReadContext reads)
    {
        if (ContractRules.BaseCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(ContractRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var codeValid = ContractRules.IsCode(c.Code);
        if (!codeValid)
        {
            errors.Add(new TypedError(
                ContractErrors.CodeInvalid,
                $"'{c.Code}' is not a valid contract code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.",
                "code",
                "code-format"));
        }
        else if (reads.Use<ContractState, bool>(ContractStreams.Contract(company, c.Code), s => s is not null))
        {
            errors.Add(new TypedError(
                ContractErrors.Exists,
                $"Contract {c.Code} already exists.",
                "code",
                "contract-unique",
                new SuggestedCommand(ContractRules.Name<UpdateContract>(), "Change the existing contract instead.")));
        }

        if (string.IsNullOrWhiteSpace(c.Description))
        {
            errors.Add(new TypedError(ContractErrors.DescriptionRequired, "The contract needs a description.", "description", "description-required"));
        }

        if (c.CustomerId == Guid.Empty || !reads.Use<CustomerState, bool>(SalesStreams.Customer(company, c.CustomerId), s => s is not null))
        {
            errors.Add(ContractRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        ContractRules.CheckLines(c.Lines, reads, errors);
        var currency = c.Currency ?? accounting.Code;
        if (ContractRules.CurrencyDecimals(currency, reads) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{currency}' does not exist.",
                "currency",
                "currency-exists",
                args: ErrorArgs.Of(("currency", currency))));
        }

        ContractRules.CheckEndDate(c.StartDate, c.Interval, c.EndDate, errors);
        ContractRules.CheckBillFrom(c.StartDate, c.Interval, c.EndDate, c.BillFrom, c.BillFrom is null ? "startDate" : "billFrom", reads, errors);
        if (ContractRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var state = new ContractState(c.Code, c.CustomerId, c.Description, c.StartDate, c.EndDate, c.Interval, c.Timing, currency, c.Reference, [.. c.Lines], [], 1, c.BillFrom);
        return Decision.Save(ContractStreams.Contract(company, c.Code), state)
            .AndEmit(ContractStreamsInternal.Directory(company), new ContractCreated(c.Code, c.CustomerId));
    }

    public static Decision Update(UpdateContract c, IReadContext reads)
    {
        if (ContractRules.Contract(c.Code, reads) is not { } state)
        {
            return Decision.Refuse(ContractRules.NotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                ContractErrors.VersionConflict,
                FormattableString.Invariant($"Contract {state.Code} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        if (c.Description is not null && string.IsNullOrWhiteSpace(c.Description))
        {
            errors.Add(new TypedError(ContractErrors.DescriptionRequired, "The contract needs a description.", "description", "description-required"));
        }

        if (c.Lines is not null)
        {
            ContractRules.CheckLines(c.Lines, reads, errors);
        }

        if (c.EndDate is { } endDate)
        {
            var before = errors.Count;
            ContractRules.CheckEndDate(state.StartDate, state.Interval, endDate.Value, errors);
            if (errors.Count == before && endDate.Value is { } end)
            {
                var billed = (ContractRules.Billing(state.Code, reads)?.Periods ?? [])
                    .Where(p => p.CreditMemoNo is null && p.PeriodEnd > end)
                    .OrderBy(p => p.PeriodStart)
                    .FirstOrDefault();
                if (billed is not null)
                {
                    errors.Add(new TypedError(
                        ContractErrors.EndDateBilled,
                        $"The period {ContractRules.Day(billed.PeriodStart)} – {ContractRules.Day(billed.PeriodEnd)} after the end date is invoiced on {billed.InvoiceNo}.",
                        "endDate",
                        "end-after-invoiced-periods",
                        new SuggestedCommand(ContractNameAttribute.Of(typeof(PostSalesCreditMemo))!, $"Credit invoice {billed.InvoiceNo} first.")));
                }
            }
        }

        if (c.BillFrom is { } billFrom && billFrom.Value != state.BillFrom)
        {
            // Checked only when given and different from the stored one, so closing a period never blocks other changes (open
            // question 15) and the record's Edit, which sends it back as stored, is not refused for it (ADR 0061, CE7).
            var end = c.EndDate is { } given ? given.Value : state.EndDate;
            ContractRules.CheckBillFrom(state.StartDate, state.Interval, end, billFrom.Value, "billFrom", reads, errors);
        }

        if (ContractRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Description = c.Description ?? state.Description,
            Lines = c.Lines is null ? state.Lines : [.. c.Lines],
            EndDate = c.EndDate is { } e ? e.Value : state.EndDate,
            Reference = c.Reference is { } r ? r.Value : state.Reference,
            BillFrom = c.BillFrom is { } b ? b.Value : state.BillFrom,
        };
        var same = next.Description == state.Description
            && next.EndDate == state.EndDate
            && next.Reference == state.Reference
            && next.BillFrom == state.BillFrom
            && ContractRules.SameLines(next.Lines, state.Lines);
        if (same)
        {
            return Decision.None;
        }

        var company = reads.Context.Company;
        var decision = Decision.Save(ContractStreams.Contract(company, state.Code), next with { Version = state.Version + 1 });

        // An open billing refusal whose period is no longer the first period to bill is stale (spec §9 decision 7, C64).
        var billing = ContractRules.Billing(state.Code, reads);
        if (billing?.Refusal is { } open && ContractRules.FirstToBill(next, billing)?.Start != open.PeriodStart)
        {
            decision = decision.AndEmit(ContractStreams.Billing(company, state.Code), new ContractBillingRefusalCleared(state.Code, open.PeriodStart));
        }

        return decision;
    }

    public static Decision IndexPrices(IndexContractPrices c, IReadContext reads)
    {
        if (ContractRules.Contract(c.Code, reads) is not { } state)
        {
            return Decision.Refuse(ContractRules.NotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.Percent == 0m || c.Percent <= -100m || c.Percent > 100m || !ContractRules.HasDecimals(c.Percent, ContractRules.PercentDecimals))
        {
            errors.Add(new TypedError(
                ContractErrors.IndexPercentInvalid,
                FormattableString.Invariant($"The percent {c.Percent} must be more than −100 and at most 100, not 0, with at most {ContractRules.PercentDecimals} decimals."),
                "percent",
                "percent-within-limits"));
        }

        if (ContractPeriods.StartingOn(state.StartDate, state.Interval, state.EndDate, c.EffectiveFrom) is null)
        {
            errors.Add(new TypedError(
                ContractErrors.IndexDateNotPeriodStart,
                $"Contract {state.Code} has no billing period starting on {ContractRules.Day(c.EffectiveFrom)}.",
                "effectiveFrom",
                "index-on-period-start"));
        }
        else if ((ContractRules.Billing(state.Code, reads)?.Periods ?? []).FirstOrDefault(p => p.CreditMemoNo is null && p.PeriodStart >= c.EffectiveFrom) is { } billed)
        {
            errors.Add(new TypedError(
                ContractErrors.IndexDateBilled,
                $"The period from {ContractRules.Day(billed.PeriodStart)} is already invoiced on {billed.InvoiceNo}.",
                "effectiveFrom",
                "index-before-invoiced-periods"));
        }
        else if (state.Indexations.Any(i => i.EffectiveFrom == c.EffectiveFrom))
        {
            errors.Add(new TypedError(
                ContractErrors.IndexExists,
                $"Contract {state.Code} already has an indexation from {ContractRules.Day(c.EffectiveFrom)}.",
                "effectiveFrom",
                "one-indexation-per-date"));
        }

        if (ContractRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Indexations = [.. state.Indexations.Append(new ContractIndexation(c.EffectiveFrom, c.Percent)).OrderBy(i => i.EffectiveFrom)],
            Version = state.Version + 1,
        };
        return Decision.Save(ContractStreams.Contract(reads.Context.Company, state.Code), next);
    }

    /// <summary>The company directory fold.</summary>
    public static ContractDirectoryState? ApplyDirectory(ContractDirectoryState? state, Event e) => e switch
    {
        ContractCreated created => new ContractDirectoryState([.. state?.Codes ?? [], created.Code]),
        _ => state,
    };
}
