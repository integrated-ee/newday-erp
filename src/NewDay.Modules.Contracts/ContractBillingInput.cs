using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>
/// The scheduler's <see cref="IScheduledInput"/> of <c>contract.run-billing</c> (spec C32 and §9 decision 1, #304). It
/// sets the billing date to the occurrence's date in the schedule's time zone and keeps the step's contract code. Built
/// with a kernel, it pre-checks a run over all contracts: it simulates the single-contract run of each contract with a
/// due period never invoiced, in walk order (the due date of its oldest such period, then code), and lists the refused
/// ones in <see cref="RunContractBilling.Refused"/>, so the run leaves them out instead of being refused whole. It never
/// writes. Without a kernel, without committed state, or for a run for one contract it does no pre-check.
/// </summary>
public sealed class ContractBillingInput : IScheduledInput
{
    /// <summary>The fewest contracts checked for a refusal of every one with the same first code to refuse the occurrence (spec §9 decision 1.6).</summary>
    public const int SystemicAtLeast = 10;

    /// <summary>The kind of the derived id of a pre-check's simulated run (spec §9 decision 1.3).</summary>
    private const string PreCheckKind = "contract-precheck";

    private static readonly string PostInvoice = ContractNameAttribute.Of(typeof(PostSalesInvoice))!;

    private readonly Func<IKernel>? _factory;
    private IKernel? _kernel;

    /// <summary>An input that never pre-checks (spec §9 decision 1): <c>refused</c> stays null and the run is atomic.</summary>
    public ContractBillingInput()
    {
    }

    /// <summary>
    /// An input that pre-checks a run over all contracts by simulation through the kernel (spec §9 decision 1, #304). The
    /// factory is called at the first pre-check, so the input can be registered before the kernel exists.
    /// </summary>
    /// <param name="kernel">Gives the kernel to simulate with.</param>
    public ContractBillingInput(Func<IKernel> kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        _factory = kernel;
    }

    /// <inheritdoc />
    public string Command => "contract.run-billing";

    /// <inheritdoc />
    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var arguments = string.Create(CultureInfo.InvariantCulture, $"steps[{request.Step}].arguments");
        if (request.Command is not RunContractBilling run)
        {
            return new ScheduledInputResult(null, [new TypedError(ScheduleErrorCodes.InvalidArguments, $"The step is not {Command}.", arguments, "step-command")]);
        }

        // Always the occurrence's own date (open question 12): a stale date in the arguments never bills an old day again.
        // The input always overwrites refused, also a list the schedule's arguments named (spec C60 f).
        var command = run with { BillingDate = request.OccurrenceDate, Refused = null };
        if (run.ContractCode is not null || _factory is null || request.State is not { } state)
        {
            return new ScheduledInputResult(command, []);
        }

        var tenant = request.Context.Tenant;
        var company = request.Context.Company;
        var date = request.OccurrenceDate;

        // Period first (decision 1.1): a date that cannot be posted on is the run's own refusal, so nothing is simulated.
        var calendar = (await state.GetStateAsync(tenant, Periods.Calendar(company), cancellationToken).ConfigureAwait(false))?.State as PeriodCalendar;
        if (!PeriodCalendar.Check(calendar, date, PostInvoice).Allowed)
        {
            return new ScheduledInputResult(command, []);
        }

        var walk = await WalkAsync(state, tenant, company, date, cancellationToken).ConfigureAwait(false);
        var kernel = _kernel ??= _factory();
        var occurrence = Schedules.OccurrenceKey(request.Occurrence);
        var context = request.Context with
        {
            Provenance = new Provenance($"Pre-check of contract billing (schedule {request.Schedule}, occurrence {occurrence})."),
        };
        var refused = new List<ContractRefusal>();
        var passed = 0;
        var checkedCount = 0;
        TypedError? firstError = null;
        var allRefusedAlike = true;
        foreach (var code in walk)
        {
            var id = DerivedIds.For(tenant, PreCheckKind, company.Value.ToString("D"), request.Schedule, occurrence, request.Step.ToString(CultureInfo.InvariantCulture), code);
            var result = await kernel.SimulateAsync(context, CommandPlan.Of(new RunContractBilling(id, date, code)), cancellationToken).ConfigureAwait(false);
            checkedCount++;
            var errors = result.Errors;
            if (result.Succeeded || errors.Count == 0)
            {
                allRefusedAlike = false;
                if (++passed == ContractsModule.MaxPeriodsPerRun)
                {
                    break;
                }

                continue;
            }

            // A plan-level refusal (policy, access, a feature gate, an archived company) is about the plan, not the
            // contract, and would refuse every other simulation alike: the walk stops, nothing more is listed, and the
            // occurrence meets it as before (decision 1.4). It is never a systemic refusal of the contracts.
            if (errors.Any(IsPlanLevel))
            {
                return new ScheduledInputResult(command with { Refused = refused.Count == 0 ? null : refused }, []);
            }

            firstError ??= errors[0];
            allRefusedAlike &= errors[0].Code == firstError.Code;
            refused.Add(new ContractRefusal(code, [.. errors.Select(Stored)]));
            if (refused.Count == BillingHandlers.MaxRefused)
            {
                break;
            }
        }

        if (checkedCount >= SystemicAtLeast && allRefusedAlike && firstError is not null)
        {
            return new ScheduledInputResult(null, [Systemic(firstError, arguments, checkedCount)]);
        }

        return new ScheduledInputResult(command with { Refused = refused.Count == 0 ? null : refused }, []);
    }

    /// <summary>
    /// True for an error about the plan rather than the contract: a policy (<c>policy.*</c>), access (<c>auth.*</c>), a
    /// feature that is not enabled or an archived company.
    /// </summary>
    private static bool IsPlanLevel(TypedError error) =>
        error.Code.StartsWith("policy.", StringComparison.Ordinal)
        || error.Code.StartsWith("auth.", StringComparison.Ordinal)
        || error.Code is FeatureErrorCodes.NotEnabled or CompanyArchiveErrorCodes.Archived;

    /// <summary>
    /// The contracts with a due period never invoiced on <paramref name="date"/>, in walk order: the due date of the
    /// contract's oldest such period, then contract code (spec §9 decisions 1.2 and 5).
    /// </summary>
    private static async Task<IReadOnlyList<string>> WalkAsync(IStateStore state, TenantId tenant, CompanyId company, DateOnly date, CancellationToken cancellationToken)
    {
        var directory = (await state.GetStateAsync(tenant, ContractStreamsInternal.Directory(company), cancellationToken).ConfigureAwait(false))?.State as ContractDirectoryState;
        var walk = new List<(DateOnly Due, string Code)>();
        foreach (var code in (directory?.Codes ?? []).Distinct(StringComparer.Ordinal))
        {
            if ((await state.GetStateAsync(tenant, ContractStreams.Contract(company, code), cancellationToken).ConfigureAwait(false))?.State is not ContractState contract)
            {
                continue;
            }

            var billing = (await state.GetStateAsync(tenant, ContractStreams.Billing(company, code), cancellationToken).ConfigureAwait(false))?.State as ContractBillingState;
            var due = ContractRules.DuePeriods(contract, billing, date);
            if (due.Count > 0)
            {
                walk.Add((due[0].Due, code));
            }
        }

        return [.. walk.OrderBy(w => w.Due).ThenBy(w => w.Code, StringComparer.Ordinal).Select(w => w.Code)];
    }

    /// <summary>An error as <c>contract.billing-refused</c> stores it (decision 3): without the message and the suggestion's reason, which may name the customer.</summary>
    private static BillingError Stored(TypedError error) =>
        new(error.Code, error.Field, error.Rule, error.Args is { Count: > 0 } args ? new Dictionary<string, string>(args, StringComparer.Ordinal) : null, error.Suggestion?.Command);

    /// <summary>
    /// The input error of a systemic refusal (decision 1.6, C58): the first refused contract's error with its code, rule,
    /// args and suggested command, on the step's arguments, with the extra arg <c>contracts</c> (how many were checked).
    /// Its message and the suggestion's reason are neutral, because the contract's own may name the customer.
    /// </summary>
    private static TypedError Systemic(TypedError first, string arguments, int contracts)
    {
        var args = new Dictionary<string, string>(first.Args ?? new Dictionary<string, string>(), StringComparer.Ordinal)
        {
            ["contracts"] = contracts.ToString(CultureInfo.InvariantCulture),
        };
        return new TypedError(
            first.Code,
            FormattableString.Invariant($"Every one of the {contracts} contracts checked was refused with {first.Code}, so the billing run did not run."),
            arguments,
            first.Rule,
            first.Suggestion is { } suggestion ? new SuggestedCommand(suggestion.Command, "Fix what the error names for these contracts; the next occurrence bills them.") : null,
            args);
    }
}
