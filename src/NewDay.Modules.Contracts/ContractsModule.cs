using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Contracts;

/// <summary>
/// The recurring contracts module (spec docs/specs/slice-4/contracts.md): contracts (versioned records), their billing
/// ledgers and billing runs (event-sourced). Country-neutral. Billing runs <c>sales.post-invoice</c> as follow-up steps of
/// the same plan; the module contributes to <c>sales.post-invoice</c> and <c>sales.post-credit-memo</c> to mark periods
/// invoiced and credited. A scheduled run over all contracts is pre-checked by <see cref="ContractBillingInput"/>, so a
/// refused contract is left out and recorded instead of stopping the run (spec §9, #304); through
/// <see cref="IHostedModule"/> the module adds the home queue's items for contracts with an open billing refusal
/// (<see cref="ContractBillingQueueSource"/>).
/// </summary>
public sealed class ContractsModule : IHostedModule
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
            .Event<ContractBillingRefused>()
            .Event<ContractBillingRefusalCleared>()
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
            .ScheduledInput<RunContractBilling>(nameof(RunContractBilling.BillingDate), nameof(RunContractBilling.Refused))
            .ReadModel<ContractBillingRefusalRow>(ContractBillingRefusals.Model, 1, ContractBillingRefusals.Apply)
            .React(new BillingHandlers.Reactor())
            .Contribute(new BillingHandlers.InvoiceContributor())
            .Contribute(new BillingHandlers.CreditContributor())
            .Validate<CreateSchedule>(new OneBillingRunPerSchedule())
            .Validate<UpdateSchedule>(new OneBillingRunPerSchedule());
        ContractReads.Register(builder);
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        // One home queue item per contract with an open billing refusal (spec §9 decision 7), titled from the catalogue's
        // English texts of the installed modules' error codes.
        var assemblies = context.Modules.Select(m => m.GetType().Assembly).Append(typeof(TypedError).Assembly).Append(typeof(ModuleCatalog).Assembly);
        services.AddSingleton<IQueueSource>(new ContractBillingQueueSource(new ErrorTexts(assemblies)));
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ArgumentNullException.ThrowIfNull(routes);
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
