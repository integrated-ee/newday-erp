using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The sales assistant module (spec <c>docs/specs/sales-assistant.md</c>, #582): sales accounts, settings, the stored
/// list of follow-ups and its feedback, the decision rule <c>follow-up.signals</c>, the activity read model and the
/// reads. Reads the states and events of Finance, Sales, CRM, Orders and Payments; no other module learns about it.
/// Stub of increment A, tests first.
/// </summary>
public sealed class SalesAssistantModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "sales-assistant";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder) => throw new NotImplementedException();
}
