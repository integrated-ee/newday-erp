using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Random sequences of setup commands over a small key space: simulate equals execute, refused
/// plans change nothing, replay rebuilds identical state, and the setup stays consistent.
/// </summary>
public sealed class FinancePropertyTests
{
    private static readonly string[] Accounts = ["1000", "1100", "1200"];
    private static readonly string?[] OptionalAccounts = [null, "1000", "1100", "1200"];
    private static readonly string[] Groups = ["DOMESTIC", "FOREIGN"];
    private static readonly string[] ProductGroups = ["SERVICES", "GOODS"];
    private static readonly string[] ResourceGroups = ["CONSULTING", "DEV"];
    private static readonly string?[] OptionalProductGroups = [null, "SERVICES", "GOODS"];
    private static readonly string[] TaxCodes = ["STD", "ZERO"];
    private static readonly DateOnly[] RateDates = [new(2024, 1, 1), new(2025, 1, 1), new(2026, 7, 1)];
    private static readonly decimal[] Percents = [0m, 9m, 20m, 24m];

    private static readonly Gen<Command> SetupCommands = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), Gen.OneOf(AccountCategory.Asset, AccountCategory.Liability, AccountCategory.Income), (id, no, category) =>
            (Command)new CreateAccount(id, no, "Account " + no, category)),
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), Gen.OneOf(new string?[] { null, "Renamed", "Other" }), Gen.OneOf(new bool?[] { null, true, false }), Gen.OneOf(new long?[] { null, 1, 2 }), (id, no, name, blocked, version) =>
            (Command)new UpdateAccount(id, no, name, null, null, blocked, version)),
        Gen.Select(Gen.Guid, Gen.OneOf(Groups), Gen.OneOf(OptionalAccounts), (id, code, receivables) =>
            (Command)new CreateCustomerPostingGroup(id, code, "Group " + code, receivables)),
        Gen.Select(Gen.Guid, Gen.OneOf(Groups), Gen.OneOf(OptionalAccounts), (id, code, receivables) =>
            (Command)new UpdateCustomerPostingGroup(id, code, null, receivables)),
        Gen.Select(Gen.Guid, Gen.OneOf(Groups), Gen.OneOf(OptionalAccounts), (id, code, payables) =>
            (Command)new CreateVendorPostingGroup(id, code, "Vendor " + code, payables)),
        Gen.Select(Gen.Guid, Gen.OneOf(ProductGroups), (id, code) =>
            (Command)new CreateProductPostingGroup(id, code, "Product " + code)),
        Gen.Select(Gen.Guid, Gen.OneOf(ResourceGroups), Gen.OneOf(OptionalProductGroups), Gen.OneOf(OptionalAccounts), (id, code, product, cost) =>
            (Command)new CreateResourcePostingGroup(id, code, "Resource " + code, product, cost)),
        Gen.Select(Gen.Guid, Gen.OneOf(ResourceGroups), Gen.OneOf(OptionalProductGroups), Gen.OneOf(OptionalAccounts), (id, code, product, cost) =>
            (Command)new UpdateResourcePostingGroup(id, code, null, Optional.Of(product), cost)),
        Gen.Select(Gen.Guid, Gen.OneOf(Groups), Gen.OneOf(ProductGroups), Gen.OneOf(OptionalAccounts), Gen.OneOf(OptionalAccounts), (id, business, product, sales, purchase) =>
            (Command)new SetGeneralPostingSetup(id, business, product, sales, purchase)),
        Gen.Select(Gen.Guid, Gen.OneOf(TaxCodes), Gen.OneOf(TaxTreatment.Normal, TaxTreatment.ZeroRated), Gen.OneOf(Percents), Gen.OneOf(OptionalAccounts), (id, code, treatment, percent, payable) =>
            (Command)new CreateTaxCategory(id, code, "Tax " + code, treatment, [new TaxRate(RateDates[0], percent)], new TaxPointRule(TaxPointBasis.SupplyDate), PayableAccount: payable)),
        Gen.Select(Gen.Guid, Gen.OneOf(TaxCodes), Gen.OneOf(RateDates), Gen.OneOf(Percents), (id, code, date, percent) =>
            (Command)new SetTaxRate(id, code, date, percent)));

    private static InMemoryKernel NewKernel()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        var created = kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany()));
        return created.Succeeded ? kernel : throw new InvalidOperationException("The company of the property test could not be created.");
    }

    [Fact]
    public void Any_sequence_of_setup_commands_is_simulatable_atomic_replayable_and_consistent() =>
        KernelProperties.Check(NewKernel, SetupCommands, iterations: 100, invariant: kernel =>
        {
            foreach (var no in Accounts)
            {
                // An account's version is 1 plus one per accepted change.
                var stream = FinanceStreams.Account(Company, no);
                if (kernel.State<AccountState>(stream) is { } account)
                {
                    Assert.Equal(1 + kernel.Log.Count(e => e.Stream == stream && e.Event is AccountUpdated), account.Version);
                }
            }

            foreach (var code in Groups)
            {
                // A posting group never points at an account that does not exist.
                if (kernel.State<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(Company, code))?.ReceivablesAccount is { } receivables)
                {
                    Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Company, receivables)));
                }

                // A general posting setup row always points at existing business and product groups.
                foreach (var product in ProductGroups)
                {
                    if (kernel.State<GeneralPostingSetupState>(FinanceStreams.GeneralPostingSetup(Company, code, product)) is { } setup)
                    {
                        var hasBusiness = kernel.State<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(Company, setup.BusinessGroup)) is not null
                            || kernel.State<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(Company, setup.BusinessGroup)) is not null;
                        Assert.True(hasBusiness, $"General posting setup business group {setup.BusinessGroup} must exist.");
                        Assert.NotNull(kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, setup.ProductGroup)));
                    }
                }
            }

            foreach (var code in ResourceGroups)
            {
                if (kernel.State<ResourcePostingGroupState>(FinanceStreams.ResourcePostingGroup(Company, code)) is { } rg)
                {
                    if (rg.ProductGroup is { } pg)
                    {
                        Assert.NotNull(kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, pg)));
                    }

                    if (rg.CostAccount is { } cost)
                    {
                        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Company, cost)));
                    }
                }
            }

            foreach (var code in TaxCodes)
            {
                // Rate tables stay ordered by date, one row per date; untaxed treatments keep only 0% rows.
                if (kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, code)) is { } tax)
                {
                    Assert.True(tax.Rates.Zip(tax.Rates.Skip(1)).All(p => p.First.ValidFrom < p.Second.ValidFrom), $"Rates of {code} must be strictly ordered by date.");
                    Assert.True(tax.Treatment == TaxTreatment.Normal || tax.Rates.All(r => r.Percent == 0m), $"{code} charges no tax, so its rates must be 0.");
                }
            }
        });
}
