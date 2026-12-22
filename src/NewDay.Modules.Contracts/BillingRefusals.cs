using NewDay.Kernel;

namespace NewDay.Modules.Contracts;

// Public types of spec docs/specs/slice-4/contracts.md §9.2 (#304): a refused contract does not stop the billing run.
// The pre-check is ContractBillingInput, the run and the ledger fold are in BillingHandlers, the queue source and its
// read model in ContractBillingRefusals.

/// <summary>A stored typed error without message or reason (spec §9 decision 3): what a refused contract was refused with.</summary>
/// <param name="Code">The error code, e.g. <c>customer.blocked</c>.</param>
/// <param name="Field">The field it is on, or null.</param>
/// <param name="Rule">The rule broken, or null.</param>
/// <param name="Args">The error's typed args, or null.</param>
/// <param name="SuggestedCommand">The contract name of the suggested command, or null.</param>
[Label("en", "Billing error")]
[Label("et", "Arveldamise viga")]
public sealed record BillingError(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule,
    [Label("en", "Arguments"), Label("et", "Argumendid")] IReadOnlyDictionary<string, string>? Args,
    [Label("en", "Suggested command"), Label("et", "Soovitatud käsk")] string? SuggestedCommand);

/// <summary>An entry of <see cref="RunContractBilling.Refused"/>: a contract the pre-check found refused, and why.</summary>
/// <param name="Code">The contract code.</param>
/// <param name="Errors">The errors of its simulated run, stripped of message and reason.</param>
[Label("en", "Refused contract")]
[Label("et", "Keeldutud leping")]
public sealed record ContractRefusal(
    [Label("en", "Contract"), Label("et", "Leping")] string Code,
    [Label("en", "Errors"), Label("et", "Vead")] IReadOnlyList<BillingError> Errors);

/// <summary>A billing run left a contract out because its billing was refused (stream <see cref="ContractStreams.Billing"/>).</summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The contract's oldest due, never invoiced period: its first day.</param>
/// <param name="PeriodEnd">That period's last day.</param>
/// <param name="BillingDate">The run's billing date.</param>
/// <param name="Errors">Why it was refused.</param>
[ContractName("contract.billing-refused")]
[Label("en", "Contract billing refused")]
[Label("et", "Lepingu arveldamisest keelduti")]
public sealed record ContractBillingRefused(
    string Code,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly BillingDate,
    [NotPersonalData("codes, fields, rules and typed args only")] IReadOnlyList<BillingError> Errors) : Event;

/// <summary>The open refusal of a contract became stale and was closed by <c>contract.update</c> (stream <see cref="ContractStreams.Billing"/>).</summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The refused period's first day.</param>
[ContractName("contract.billing-refusal-cleared")]
[Label("en", "Contract billing problem cleared")]
[Label("et", "Lepingu arveldamise probleem kõrvaldatud")]
public sealed record ContractBillingRefusalCleared(string Code, DateOnly PeriodStart) : Event;

/// <summary>The open refusal of a contract's billing (<see cref="ContractBillingState.Refusal"/>).</summary>
/// <param name="PeriodStart">The refused period's first day.</param>
/// <param name="PeriodEnd">The refused period's last day.</param>
/// <param name="FirstBillingDate">The billing date it was first refused on.</param>
/// <param name="LatestBillingDate">The largest billing date of its refusals.</param>
/// <param name="Errors">The errors of the latest refusal.</param>
public sealed record ContractOpenRefusal(DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly FirstBillingDate, DateOnly LatestBillingDate, IReadOnlyList<BillingError> Errors);

/// <summary>An error of a contract's billing problem as the contract record shows it.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Field">The field, or null.</param>
/// <param name="Rule">The rule, or null.</param>
/// <param name="Args">The typed args, or null.</param>
/// <param name="SuggestedCommand">The suggested command's contract name, or null.</param>
[Label("en", "Billing error")]
[Label("et", "Arveldamise viga")]
public sealed record ContractBillingErrorView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule,
    [Label("en", "Arguments"), Label("et", "Argumendid")] IReadOnlyDictionary<string, string>? Args,
    [Label("en", "Suggested command"), Label("et", "Soovitatud käsk")] string? SuggestedCommand);

/// <summary>A contract's open billing problem as the contract record shows it (spec §9 decision 7).</summary>
/// <param name="PeriodStart">The refused period's first day.</param>
/// <param name="PeriodEnd">The refused period's last day.</param>
/// <param name="FirstBillingDate">The billing date it was first refused on.</param>
/// <param name="LatestBillingDate">The largest billing date of its refusals.</param>
/// <param name="Errors">The errors.</param>
[Label("en", "Billing problem")]
[Label("et", "Arveldamise probleem")]
public sealed record ContractBillingProblemView(
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Period end"), Label("et", "Perioodi lõpp")] DateOnly PeriodEnd,
    [Label("en", "First refused on"), Label("et", "Esmakordselt keelduti")] DateOnly FirstBillingDate,
    [Label("en", "Latest refused on"), Label("et", "Viimati keelduti")] DateOnly LatestBillingDate,
    [Label("en", "Errors"), Label("et", "Vead"), StoredErrors] IReadOnlyList<ContractBillingErrorView> Errors);
