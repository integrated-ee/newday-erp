using NewDay.Kernel;

namespace NewDay.Modules.Contracts;

/// <summary>
/// The recurring contracts module (spec docs/specs/slice-4/contracts.md): contracts (versioned records), their billing
/// ledgers and billing runs (event-sourced). Country-neutral. Billing runs <c>sales.post-invoice</c> as follow-up steps of
/// the same plan; the module contributes to <c>sales.post-invoice</c> and <c>sales.post-credit-memo</c> to mark periods
/// invoiced and credited.
/// </summary>
public sealed class ContractsModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "contracts";

    /// <summary>The most periods one billing run invoices (spec open question 4).</summary>
    public const int MaxPeriodsPerRun = 50;

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Contracts", "Lepingud", "Recurring contracts and their invoicing.", "Korduvad lepingud ja nende arveldamine."));
        builder
            .Event<ContractCreated>()
            .Event<ContractBillingRequested>()
            .Event<ContractPeriodInvoiced>()
            .Event<ContractPeriodCredited>()
            .Event<ContractBillingRunCompleted>()
            .Record<ContractState>(ContractStreams.ContractCategory)
            .Projection<ContractDirectoryState>(ContractStreamsInternal.DirectoryCategory, ContractHandlers.ApplyDirectory)
            .Projection<ContractBillingRequestState>(ContractStreamsInternal.RequestCategory, BillingHandlers.ApplyRequest)
            .Projection<ContractBillingState>(ContractStreams.BillingCategory, BillingHandlers.ApplyBilling)
            .Projection<ContractBillingRunsState>(ContractStreams.RunCategory, BillingHandlers.ApplyRuns)
            .SyncProjection<ContractPeriodInvoiced, ContractInvoiceLink>(
                ContractStreamsInternal.InvoiceLinkCategory,
                (stream, e) => ContractStreamsInternal.CompanyPart(stream) + ":" + Uri.EscapeDataString(e.InvoiceNo),
                BillingHandlers.ApplyInvoiceLink)
            .Handle<CreateContract>(ContractHandlers.Create)
            .Handle<UpdateContract>(ContractHandlers.Update)
            .Handle<IndexContractPrices>(ContractHandlers.IndexPrices)
            .Handle<RunContractBilling>(BillingHandlers.RunBilling)
            .Handle<BillContractPeriod>(BillingHandlers.BillPeriod)
            .ScheduledInput<RunContractBilling>(nameof(RunContractBilling.BillingDate))
            .React(new BillingHandlers.Reactor())
            .Contribute(new BillingHandlers.InvoiceContributor())
            .Contribute(new BillingHandlers.CreditContributor())
            .Validate<CreateSchedule>(new OneBillingRunPerSchedule())
            .Validate<UpdateSchedule>(new OneBillingRunPerSchedule());
        ContractReads.Register(builder);
    }
}

/// <summary>
/// At most one <c>contract.run-billing</c> step per schedule (spec C45, open question 16): one run takes at most 52 of a
/// plan's 100 steps, so two could exceed the budget and refuse every occurrence.
/// </summary>
internal sealed class OneBillingRunPerSchedule : ICommandValidator<CreateSchedule>, ICommandValidator<UpdateSchedule>
{
    private const string RunBilling = "contract.run-billing";

    public IEnumerable<TypedError> Validate(CreateSchedule command, IReadContext reads) => Check(command?.Steps);

    public IEnumerable<TypedError> Validate(UpdateSchedule command, IReadContext reads) => Check(command?.Steps);

    private static IEnumerable<TypedError> Check(IReadOnlyList<ScheduledStep>? steps)
    {
        var seen = false;
        for (var i = 0; i < (steps?.Count ?? 0); i++)
        {
            if (steps![i]?.Command != RunBilling)
            {
                continue;
            }

            if (seen)
            {
                yield return new TypedError(
                    ContractErrors.RunBillingOncePerSchedule,
                    "A schedule can have only one contract.run-billing step.",
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"steps[{i}].command"),
                    "run-billing-once-per-schedule");
                yield break;
            }

            seen = true;
        }
    }
}

/// <summary>
/// The scheduler's <see cref="IScheduledInput"/> of <c>contract.run-billing</c> (spec C32): sets the billing date to the
/// occurrence's date in the schedule's time zone and keeps the step's contract code. No I/O.
/// </summary>
public sealed class ContractBillingInput : IScheduledInput
{
    /// <summary>An input that never pre-checks (spec §9 decision 1): <c>refused</c> stays null and the run is atomic.</summary>
    public ContractBillingInput()
    {
    }

    /// <summary>
    /// An input that pre-checks a run over all contracts by simulation through the kernel (spec §9 decision 1, #304). The
    /// factory is called at the first pre-check. STUB: not implemented yet.
    /// </summary>
    /// <param name="kernel">Gives the kernel to simulate with.</param>
    public ContractBillingInput(Func<IKernel> kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        throw new NotImplementedException("#304: the pre-checking contract billing input is not implemented yet.");
    }

    /// <inheritdoc />
    public string Command => "contract.run-billing";

    /// <inheritdoc />
    public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Command is not RunContractBilling run)
        {
            return Task.FromResult(new ScheduledInputResult(
                null,
                [new TypedError(
                    ScheduleErrorCodes.InvalidArguments,
                    $"The step is not {Command}.",
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"steps[{request.Step}].arguments"),
                    "step-command")]));
        }

        // Always the occurrence's own date (open question 12): a stale date in the arguments never bills an old day again.
        return Task.FromResult(new ScheduledInputResult(run with { BillingDate = request.OccurrenceDate }, []));
    }
}
