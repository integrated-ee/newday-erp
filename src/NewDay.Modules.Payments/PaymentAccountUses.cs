using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>
/// Lists the accounts the company's payment setup names in Finance's <see cref="FinanceSlots.AccountUses"/> slot
/// (docs/specs/inventory.md, "Protected accounts"): the write-off gains and losses accounts and the realised exchange
/// gains and losses accounts, owner <see cref="PaymentsModule.ModuleName"/>. These accounts may allow direct posting, so
/// none of the uses blocks it.
/// </summary>
internal sealed class PaymentAccountUses : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
{
    public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Get<PaymentSetupState>(PaymentStreams.Setup(request)) is not { } setup)
        {
            return previous;
        }

        (string? Account, string Use)[] named =
        [
            (setup.WriteOffGainsAccount, "write-off-gains"),
            (setup.WriteOffLossesAccount, "write-off-losses"),
            (setup.RealizedGainsAccount, "realised-exchange-gains"),
            (setup.RealizedLossesAccount, "realised-exchange-losses"),
        ];
        return
        [
            .. previous,
            .. named
                .Where(n => !string.IsNullOrEmpty(n.Account))
                .Select(n => new AccountUse(n.Account!, n.Use, PaymentsModule.ModuleName, false)),
        ];
    }
}
