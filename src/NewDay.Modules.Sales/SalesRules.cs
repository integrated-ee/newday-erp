using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>Checks and errors shared by the sales handlers.</summary>
internal static class SalesRules
{
    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>True when the context's company has been created (a value read: only its existence matters).</summary>
    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>The refusal for a reference to a customer that does not exist.</summary>
    public static TypedError CustomerNotFound(Guid customerId, string field) => new(
        SalesErrors.CustomerNotFound,
        $"Customer {customerId:D} does not exist.",
        field,
        "customer-exists",
        new SuggestedCommand(Name<CreateCustomer>(), "Create the customer first."));
}
