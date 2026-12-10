using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders;

/// <summary>
/// The order posting setup (<c>order.set-posting-setup</c>) and the protection of GRNI and SNI accounts through finance's
/// <see cref="FinanceSlots.AccountUses"/> slot (docs/specs/orders.md §1).
/// </summary>
internal static class OrderSetupHandlers
{
    /// <summary>The use of a GRNI account in <see cref="FinanceSlots.AccountUses"/>.</summary>
    public const string GrniUse = "grni";

    /// <summary>The use of an SNI account in <see cref="FinanceSlots.AccountUses"/>.</summary>
    public const string ShippedNotInvoicedUse = "shipped-not-invoiced";

    public static Decision Set(SetOrderPostingSetup c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is null)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var groupValid = FinanceCodes.IsValid(c.ProductGroup);
        if (!groupValid || !reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, c.ProductGroup), s => s is not null))
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{c.ProductGroup}' does not exist.",
                "productGroup",
                "product-group-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateProductPostingGroup))!, "Create the product posting group first."),
                ErrorArgs.Of(("group", c.ProductGroup))));
        }

        var stream = groupValid ? OrderStreams.PostingSetup(company, c.ProductGroup) : (StreamId?)null;
        var existing = stream is { } s ? reads.Get<OrderPostingSetupState>(s) : null;
        CheckHeldAccount(company, c.GrniAccount, existing?.GrniAccount, existing?.ProductGroup, GrniUse, "grniAccount", reads, errors);
        if (c.ShippedNotInvoicedAccount == c.GrniAccount)
        {
            errors.Add(new TypedError(
                OrderErrors.AccountsSame,
                "Goods received not invoiced and shipped not invoiced need two different accounts.",
                "shippedNotInvoicedAccount",
                "order-accounts-differ",
                args: ErrorArgs.Of(("account", c.ShippedNotInvoicedAccount))));
        }
        else
        {
            CheckHeldAccount(company, c.ShippedNotInvoicedAccount, existing?.ShippedNotInvoicedAccount, existing?.ProductGroup, ShippedNotInvoicedUse, "shippedNotInvoicedAccount", reads, errors);
        }

        if (PostingSetup.DirectPostingAccount(company, c.CogsAccount, "cogsAccount", reads) is { Error: { } cogs })
        {
            errors.Add(cogs);
        }

        if (PostingSetup.DirectPostingAccount(company, c.PriceDifferenceAccount, "priceDifferenceAccount", reads) is { Error: { } difference })
        {
            errors.Add(difference);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Emit(stream!.Value, new OrderPostingSetupSet(c.ProductGroup, c.GrniAccount, c.ShippedNotInvoicedAccount, c.CogsAccount, c.PriceDifferenceAccount));
    }

    /// <summary>
    /// A GRNI or SNI account: fixed once set; it exists, is not blocked, allows no direct posting, and has no use but this
    /// role of orders (the same account in the same role of another group is one use).
    /// </summary>
    private static void CheckHeldAccount(CompanyId company, string account, string? current, string? group, string use, string field, IReadContext reads, List<TypedError> errors)
    {
        if (current is not null && current != account)
        {
            errors.Add(new TypedError(
                OrderErrors.AccountLocked,
                $"This account of {group} is {current} and cannot change.",
                field,
                "order-account-fixed",
                args: ErrorArgs.Of(("productGroup", group), ("account", current))));
            return;
        }

        var state = FinanceCodes.IsValid(account) ? reads.Get<AccountState>(FinanceStreams.Account(company, account)) : null;
        if (state is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.AccountNotFound,
                $"Account '{account}' does not exist.",
                field,
                "account-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, "Create the account first."),
                ErrorArgs.Of(("account", account))));
            return;
        }

        if (state.Blocked)
        {
            errors.Add(new TypedError(FinanceErrors.AccountBlocked, $"Account {account} is blocked.", field, "account-not-blocked", args: ErrorArgs.Of(("account", account))));
            return;
        }

        if (state.DirectPosting)
        {
            errors.Add(new TypedError(
                OrderErrors.AccountAllowsDirectPosting,
                $"Account {account} allows direct posting; only order documents may post to it.",
                field,
                "order-account-no-direct-posting",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Turn direct posting off on account {account}."),
                ErrorArgs.Of(("account", account))));
        }

        var other = reads.Provide(FinanceSlots.AccountUses, company)
            .FirstOrDefault(u => u.Account == account && !(u.Owner == OrdersModule.ModuleName && u.Use == use));
        if (other is not null)
        {
            errors.Add(new TypedError(
                FinanceErrors.AccountInUse,
                $"Account {account} is already used as {other.Use} by {other.Owner}.",
                field,
                "account-one-use",
                args: ErrorArgs.Of(("account", account), ("use", other.Use), ("owner", other.Owner))));
        }
    }

    /// <summary>The posting setup stream's fold: the last setup set.</summary>
    public static OrderPostingSetupState? Apply(OrderPostingSetupState? state, Event e) =>
        e is OrderPostingSetupSet s ? new OrderPostingSetupState(s.ProductGroup, s.GrniAccount, s.ShippedNotInvoicedAccount, s.CogsAccount, s.PriceDifferenceAccount) : state;

    /// <summary>The account-uses row's key: the company of the setup stream.</summary>
    public static string UsesKey(StreamId stream, OrderPostingSetupSet e) => OrderStreams.CompanyOf(stream);

    /// <summary>The account-uses row's fold: every GRNI and SNI account a setup names, never removed.</summary>
    public static OrderAccountUsesRow? ApplyUses(OrderAccountUsesRow? row, OrderPostingSetupSet after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var grni = row?.Grni ?? [];
        var sni = row?.ShippedNotInvoiced ?? [];
        var addGrni = !grni.Contains(after.GrniAccount, StringComparer.Ordinal);
        var addSni = !sni.Contains(after.ShippedNotInvoicedAccount, StringComparer.Ordinal);
        if (row is not null && !addGrni && !addSni)
        {
            return row;
        }

        return new OrderAccountUsesRow(addGrni ? [.. grni, after.GrniAccount] : grni, addSni ? [.. sni, after.ShippedNotInvoicedAccount] : sni);
    }

    /// <summary>Lists every account a setup has named as GRNI or SNI, owned by orders, with no direct posting.</summary>
    internal sealed class AccountUsesProvider : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
    {
        public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(reads);
            var row = reads.Get<OrderAccountUsesRow>(OrderStreams.AccountUses(request));
            if (row is null)
            {
                return previous;
            }

            return
            [
                .. previous,
                .. row.Grni.Select(a => new AccountUse(a, GrniUse, OrdersModule.ModuleName, NoDirectPosting: true)),
                .. row.ShippedNotInvoiced.Select(a => new AccountUse(a, ShippedNotInvoicedUse, OrdersModule.ModuleName, NoDirectPosting: true)),
            ];
        }
    }
}
