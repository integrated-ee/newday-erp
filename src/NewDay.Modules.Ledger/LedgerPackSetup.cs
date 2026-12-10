using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// Gives a company the ledger setup of the country pack applied to it (slot <see cref="LedgerSlots.PackSetup"/>), as a
/// follow-up step of the same plan, when it has none yet: a pack never overrules a setup the company chose. Runs after
/// finance's pack steps, so the accounts the setup names exist by then (as the payment setup, spec Y60).
/// The same follow-up runs after an automatic pack update (spec auto-pack-updates section 1): creating a setup only
/// when the company has none is additive, so it carries the automatic path's command id.
/// </summary>
internal sealed class LedgerPackSetup : ISyncReactor<CountryPackApplied>, ISyncReactor<CountryPackAdditionsApplied>
{
    /// <summary>The step key of the ledger setup, for its deterministic command id.</summary>
    internal const string StepKey = "ledger-setup";

    public IEnumerable<Command> React(CountryPackApplied @event, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(reads);
        return Setup(@event.PackCode, reads, company => SetupPacks.StepCommandId(reads.Context.Tenant, company, @event.PackCode, @event.Version, StepKey));
    }

    public IEnumerable<Command> React(CountryPackAdditionsApplied @event, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(reads);
        return Setup(@event.PackCode, reads, company => SetupPacks.AutoStepCommandId(reads.Context.Tenant, company, @event.PackCode, @event.Version, StepKey));
    }

    private static IEnumerable<Command> Setup(string packCode, IReadContext reads, Func<CompanyId, Guid> commandId)
    {
        var company = reads.Context.Company;
        if (reads.Get<LedgerSetupState>(LedgerStreams.Setup(company)) is not null
            || reads.Provide(LedgerSlots.PackSetup, new LedgerPackSetupRequest(packCode)) is not { } defaults)
        {
            return [];
        }

        var id = commandId(company);
        return
        [
            new SetLedgerSetup(
                id,
                defaults.UnrealizedGainsAccount ?? "",
                defaults.UnrealizedLossesAccount ?? "",
                defaults.YearEndResultAccount ?? ""),
        ];
    }
}
