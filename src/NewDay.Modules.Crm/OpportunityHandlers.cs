using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>
/// Handlers of the pipeline (a versioned settings record, spec R10–R12) and of opportunities (event-sourced,
/// spec R13–R21). An opportunity never posts to the ledger.
/// </summary>
internal static partial class OpportunityHandlers
{
    private const int MaxProbability = 100;

    public static Decision DefinePipeline(DefinePipeline c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        if (c.Stages is null || c.Stages.Count == 0)
        {
            return Decision.Refuse(new TypedError(CrmErrors.PipelineNoStages, "The pipeline needs at least one stage.", "stages", "stages-required"));
        }

        var errors = new List<TypedError>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < c.Stages.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"stages[{i}]");
            var stage = c.Stages[i];
            if (stage?.Code is not { } code || !StageCode().IsMatch(code))
            {
                errors.Add(new TypedError(
                    CrmErrors.PipelineStageCodeInvalid,
                    $"Stage code '{stage?.Code}' must be 1 to 20 uppercase letters, digits, '-' or '_'.",
                    at + ".code",
                    "stage-code-format"));
            }
            else if (!codes.Add(code))
            {
                errors.Add(new TypedError(CrmErrors.PipelineDuplicateStage, $"Stage code '{code}' is used twice.", at + ".code", "stage-code-unique"));
            }

            if (stage is null || string.IsNullOrWhiteSpace(stage.Name))
            {
                errors.Add(new TypedError(CrmErrors.PipelineStageNameRequired, "Every stage needs a name.", at + ".name", "stage-name-required"));
            }

            if (stage is not null && stage.Probability is < 0 or > MaxProbability)
            {
                errors.Add(new TypedError(
                    CrmErrors.PipelineProbabilityInvalid,
                    FormattableString.Invariant($"A stage's probability is 0 to {MaxProbability} %; got {stage.Probability}."),
                    at + ".probability",
                    "probability-range"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = CrmStreams.Pipeline(reads.Context.Company);
        var current = reads.Get<PipelineState>(stream);
        return current is not null && CrmRules.Same(current.Stages, c.Stages)
            ? Decision.None
            : Decision.Save(stream, new PipelineState([.. c.Stages]));
    }

    public static Decision Create(CreateOpportunity c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.OpportunityId == Guid.Empty)
        {
            errors.Add(new TypedError(CrmErrors.OpportunityIdRequired, "The new opportunity needs an id.", "opportunityId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        if (CrmRules.Contact(c.ContactId, reads) is null)
        {
            errors.Add(CrmRules.ContactNotFound(c.ContactId, "contactId"));
        }

        var (currency, currencyError) = CrmRules.Currency(reads.Context.Company, c.Currency, "currency", reads);
        CheckAmount(c.Amount, currencyError is null ? currency : null, currencyError, errors);
        var pipeline = CrmRules.Pipeline(reads);
        var stage = c.Stage ?? pipeline.Stages[0].Code;
        if (!InPipeline(stage, pipeline))
        {
            errors.Add(CrmRules.StageNotFound(stage, pipeline));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = CrmStreams.Opportunity(reads.Context.Company, c.OpportunityId);
        if (reads.Get<OpportunityState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.OpportunityExists,
                $"Opportunity {c.OpportunityId:D} already exists.",
                "opportunityId",
                "opportunity-unique",
                new SuggestedCommand(CrmRules.Name<UpdateOpportunity>(), "Change the existing opportunity instead.")));
        }

        return Decision.Emit(stream, new OpportunityCreated(
            c.OpportunityId,
            c.Name,
            c.ContactId,
            c.Amount,
            currency.Code,
            c.ExpectedCloseDate,
            stage,
            CrmRules.Text(c.OwnerId) ?? CrmRules.DefaultOwner(reads)));
    }

    public static Decision Update(UpdateOpportunity c, IReadContext reads)
    {
        if (Open(c.OpportunityId, reads) is not { } found)
        {
            return Decision.Refuse(OpenErrors(c.OpportunityId, reads));
        }

        var (stream, state) = found;
        var errors = new List<TypedError>();
        if (c.Name is not null && string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        if (c.ContactId is { } contact && contact != state.ContactId && CrmRules.Contact(contact, reads) is null)
        {
            errors.Add(CrmRules.ContactNotFound(contact, "contactId"));
        }

        var (currency, currencyError) = CrmRules.Currency(reads.Context.Company, c.Currency ?? state.Currency, "currency", reads);
        var amount = c.Amount ?? state.Amount;
        if (c.Amount is not null || c.Currency is not null)
        {
            CheckAmount(amount, currencyError is null ? currency : null, currencyError, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var updated = new OpportunityUpdated(
            state.OpportunityId,
            c.Name ?? state.Name,
            c.ContactId ?? state.ContactId,
            amount,
            currency.Code,
            c.ExpectedCloseDate ?? state.ExpectedCloseDate,
            CrmRules.Text(c.OwnerId) ?? state.OwnerId);
        var unchanged = updated == new OpportunityUpdated(state.OpportunityId, state.Name, state.ContactId, state.Amount, state.Currency, state.ExpectedCloseDate, state.OwnerId);
        return unchanged ? Decision.None : Decision.Emit(stream, updated);
    }

    public static Decision Move(MoveOpportunity c, IReadContext reads)
    {
        // The stage is checked against the current pipeline first (spec R16), so a removed stage is refused
        // even for an opportunity that is still in it (R12).
        var errors = new List<TypedError>();
        var pipeline = CrmRules.Pipeline(reads);
        if (!InPipeline(c.Stage, pipeline))
        {
            errors.Add(CrmRules.StageNotFound(c.Stage, pipeline));
        }

        var found = Open(c.OpportunityId, reads);
        if (found is null)
        {
            errors.AddRange(OpenErrors(c.OpportunityId, reads));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var (stream, state) = found!.Value;
        return state.Stage == c.Stage
            ? Decision.None
            : Decision.Emit(stream, new OpportunityStageChanged(state.OpportunityId, state.Stage, c.Stage));
    }

    public static Decision Win(WinOpportunity c, IReadContext reads)
    {
        if (Open(c.OpportunityId, reads) is not { } found)
        {
            return Decision.Refuse(OpenErrors(c.OpportunityId, reads));
        }

        return Decision.Emit(found.Stream, new OpportunityWon(c.OpportunityId, c.ClosedOn, CrmRules.Text(c.Reason)));
    }

    public static Decision Lose(LoseOpportunity c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var found = Open(c.OpportunityId, reads);
        if (found is null)
        {
            errors.AddRange(OpenErrors(c.OpportunityId, reads));
        }

        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(new TypedError(CrmErrors.OpportunityReasonRequired, "Say why the opportunity was lost.", "reason", "loss-reason-required"));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(found!.Value.Stream, new OpportunityLost(c.OpportunityId, c.ClosedOn, c.Reason));
    }

    public static Decision Reopen(ReopenOpportunity c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var stream = CrmStreams.Opportunity(reads.Context.Company, c.OpportunityId);
        var state = reads.Get<OpportunityState>(stream);
        var errors = new List<TypedError>();
        if (state is null)
        {
            errors.Add(CrmRules.OpportunityNotFound(c.OpportunityId, "opportunityId"));
        }
        else if (state.Status == OpportunityStatus.Open)
        {
            errors.Add(new TypedError(CrmErrors.OpportunityNotClosed, $"Opportunity {c.OpportunityId:D} is open.", "opportunityId", "reopen-closed-only"));
        }

        var pipeline = CrmRules.Pipeline(reads);
        var stage = c.Stage ?? pipeline.Stages[0].Code;
        if (!InPipeline(stage, pipeline))
        {
            errors.Add(CrmRules.StageNotFound(stage, pipeline));
        }

        return errors.Count > 0 ? Decision.Refuse(errors) : Decision.Emit(stream, new OpportunityReopened(c.OpportunityId, stage));
    }

    public static OpportunityState? Apply(OpportunityState? state, Event e) => e switch
    {
        OpportunityCreated c => new OpportunityState(c.OpportunityId, c.Name, c.ContactId, c.Amount, c.Currency, c.ExpectedCloseDate, c.Stage, c.OwnerId, OpportunityStatus.Open, null, null),
        OpportunityUpdated u when state is not null => state with
        {
            Name = u.Name,
            ContactId = u.ContactId,
            Amount = u.Amount,
            Currency = u.Currency,
            ExpectedCloseDate = u.ExpectedCloseDate,
            OwnerId = u.OwnerId,
        },
        OpportunityStageChanged s when state is not null => state with { Stage = s.To },
        OpportunityWon w when state is not null => state with { Status = OpportunityStatus.Won, ClosedOn = w.ClosedOn, CloseReason = w.Reason },
        OpportunityLost l when state is not null => state with { Status = OpportunityStatus.Lost, ClosedOn = l.ClosedOn, CloseReason = l.Reason },
        OpportunityReopened r when state is not null => state with { Status = OpportunityStatus.Open, Stage = r.Stage, ClosedOn = null, CloseReason = null },
        _ => state,
    };

    /// <summary>The opportunity when it exists and is open; null otherwise (<see cref="OpenErrors"/> says why).</summary>
    private static (StreamId Stream, OpportunityState State)? Open(Guid opportunityId, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return null;
        }

        var stream = CrmStreams.Opportunity(reads.Context.Company, opportunityId);
        return reads.Get<OpportunityState>(stream) is { Status: OpportunityStatus.Open } state ? (stream, state) : null;
    }

    private static TypedError[] OpenErrors(Guid opportunityId, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return [CrmRules.CompanyNotFound()];
        }

        var state = reads.Get<OpportunityState>(CrmStreams.Opportunity(reads.Context.Company, opportunityId));
        return state is null
            ? [CrmRules.OpportunityNotFound(opportunityId, "opportunityId")]
            :
            [
                new TypedError(
                    CrmErrors.OpportunityClosed,
                    $"Opportunity {opportunityId:D} is {state.Status.ToString().ToLowerInvariant()}; reopen it first.",
                    "opportunityId",
                    "opportunity-open",
                    new SuggestedCommand(CrmRules.Name<ReopenOpportunity>(), "Reopen the opportunity first.")),
            ];
    }

    /// <summary>An amount is 0 or more, at the currency's precision (spec R15, R53).</summary>
    private static void CheckAmount(decimal amount, Currency? currency, TypedError? currencyError, List<TypedError> errors)
    {
        if (currencyError is not null)
        {
            errors.Add(currencyError);
        }

        if (amount < 0m || (currency is { } c && decimal.Round(amount, c.Decimals) != amount))
        {
            errors.Add(new TypedError(
                CrmErrors.OpportunityAmountInvalid,
                FormattableString.Invariant($"The amount must be 0 or more with at most {currency?.Decimals} decimals; got {amount}."),
                "amount",
                "amount-at-currency-precision"));
        }
    }

    private static bool InPipeline(string? stage, PipelineState pipeline) => pipeline.Stages.Any(s => s.Code == stage);

    private static TypedError NameRequired() =>
        new(CrmErrors.OpportunityNameRequired, "The opportunity needs a name.", "name", "name-required");

    [GeneratedRegex("^[A-Z0-9_-]{1,20}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex StageCode();
}
