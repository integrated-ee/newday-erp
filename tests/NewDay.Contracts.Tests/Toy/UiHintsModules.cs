using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

// Commands carrying the UI hint attributes (spec docs/specs/slice-4/ui-hints.md, module "uh"). UhRecordPayment is the
// valid one the UH1–UH11 scenarios read; every other record breaks exactly one rule and is generated on its own.

/// <summary>The valid command with every hint (spec "Scenarios — generation").</summary>
[ContractName("uh.record-payment")]
[Label("en", "Record payment")]
[GroupLabel("notes", "en", "Notes")] // declared first on purpose: groups follow their first member, not attribute order
[GroupLabel("payment", "en", "Payment")]
[GroupLabel("payment", "et", "Makse")]
public sealed record UhRecordPayment(
    Guid CommandId,
    [NewId] Guid PaymentId,
    [Reference("customer")] Guid CustomerId,
    [Scale(2), Money("currency"), FieldGroup("payment"), Importance(FieldImportance.Primary)] decimal Amount,
    string Currency,
    [FieldGroup("payment"), Widget(FieldWidget.Lookup), Reference("bank-account")] string BankAccount,
    [Scale(4), Money] decimal Fee,
    [Scale(6)] decimal Rate,
    IReadOnlyList<UhLine> Lines,
    [FieldGroup("notes"), Importance(FieldImportance.Tertiary), Widget(FieldWidget.Text)] string? Note = null,
    [Hidden] string? Channel = null) : Command(CommandId);

/// <summary>A line: its unit price is in the command's currency.</summary>
public sealed record UhLine([Scale(6)] decimal Quantity, [Scale(6), Money("currency")] decimal UnitPrice);

/// <summary>A create command without any attribute: nothing is invented for it (UH5, UH10).</summary>
[ContractName("uh.create")]
public sealed record UhCreate(Guid CommandId, Guid UhId, string Name) : Command(CommandId);

/// <summary>The valid module.</summary>
public sealed class UiHintsModule : IModule
{
    public string Name => "uh";

    public void Register(IModuleBuilder builder) =>
        builder
            .Handle<UhRecordPayment>((_, _) => Decision.None)
            .Handle<UhCreate>((_, _) => Decision.None);
}

/// <summary>A module with one (broken) command, generated on its own.</summary>
public sealed class UhOneModule<TCommand> : IModule
    where TCommand : Command
{
    public string Name => "uh";

    public void Register(IModuleBuilder builder) => builder.Handle<TCommand>((_, _) => Decision.None);
}

/// <summary>An enum for the lookup widget.</summary>
public enum UhChoice
{
    /// <summary>One.</summary>
    One,

    /// <summary>Two.</summary>
    Two,
}

// UH3: [Money] misuse.
[ContractName("uh.money-on-int")]
public sealed record UhMoneyOnInt(Guid CommandId, [Money] int Count) : Command(CommandId);

[ContractName("uh.money-unknown-currency")]
public sealed record UhMoneyUnknownCurrency(Guid CommandId, [Money("curr")] decimal Amount, string Currency) : Command(CommandId);

[ContractName("uh.money-currency-not-text")]
public sealed record UhMoneyCurrencyNotText(Guid CommandId, [Money("rate")] decimal Amount, decimal Rate) : Command(CommandId);

// UH6: group misuse.
[ContractName("uh.group-undeclared")]
public sealed record UhGroupUndeclared(Guid CommandId, [FieldGroup("terms")] string Name) : Command(CommandId);

[ContractName("uh.group-unused")]
[GroupLabel("payment", "en", "Payment")]
[GroupLabel("spare", "en", "Spare")]
public sealed record UhGroupUnused(Guid CommandId, [FieldGroup("payment")] string Name) : Command(CommandId);

[ContractName("uh.group-no-english")]
[GroupLabel("payment", "et", "Makse")]
public sealed record UhGroupNoEnglish(Guid CommandId, [FieldGroup("payment")] string Name) : Command(CommandId);

[ContractName("uh.group-on-line")]
[GroupLabel("payment", "en", "Payment")]
public sealed record UhGroupOnLine(Guid CommandId, [FieldGroup("payment")] string Name, IReadOnlyList<UhGroupedLine> Lines) : Command(CommandId);

public sealed record UhGroupedLine([FieldGroup("payment")] string Text);

// UH7: incompatible widgets.
[ContractName("uh.widget-date-on-string")]
public sealed record UhWidgetDateOnString(Guid CommandId, [Widget(FieldWidget.Date)] string Name) : Command(CommandId);

[ContractName("uh.widget-money-on-int")]
public sealed record UhWidgetMoneyOnInt(Guid CommandId, [Widget(FieldWidget.Money)] int Count) : Command(CommandId);

[ContractName("uh.widget-grid-on-string")]
public sealed record UhWidgetGridOnString(Guid CommandId, [Widget(FieldWidget.Grid)] string Name) : Command(CommandId);

[ContractName("uh.widget-lookup-on-plain-string")]
public sealed record UhWidgetLookupOnPlainString(Guid CommandId, [Widget(FieldWidget.Lookup)] string Name) : Command(CommandId);

[ContractName("uh.widget-number-on-list")]
public sealed record UhWidgetNumberOnList(Guid CommandId, [Widget(FieldWidget.Number)] IReadOnlyList<UhLine> Lines) : Command(CommandId);

// UH7: every compatible pair generates.
[ContractName("uh.widgets-compatible")]
public sealed record UhWidgetsCompatible(
    Guid CommandId,
    [Scale(2), Widget(FieldWidget.Number)] decimal Price,
    [Widget(FieldWidget.Number)] int Count,
    [Widget(FieldWidget.Lookup)] UhChoice Choice,
    [Widget(FieldWidget.Lookup)] bool Flag,
    [Widget(FieldWidget.Lookup), Reference("customer")] string CustomerCode,
    [Scale(2), Widget(FieldWidget.Money)] decimal Amount,
    [Widget(FieldWidget.Date)] DateOnly Day,
    [Widget(FieldWidget.Grid)] IReadOnlyList<UhLine> Lines,
    [Widget(FieldWidget.Text)] string Name) : Command(CommandId);

// UH9: [NewId] misuse.
[ContractName("uh.new-id-on-string")]
public sealed record UhNewIdOnString(Guid CommandId, [NewId] string Code) : Command(CommandId);

[ContractName("uh.new-id-with-reference")]
public sealed record UhNewIdWithReference(Guid CommandId, [NewId, Reference("customer")] Guid CustomerId) : Command(CommandId);

// UH12: [Hidden] on a required member.
[ContractName("uh.hidden-required")]
public sealed record UhHiddenRequired(Guid CommandId, [Hidden] string Channel) : Command(CommandId);

// UH13: the version covers the hints ("ver.rename" as in GenerationModules.cs).
[ContractName("ver.rename")]
[Label("en", "Rename")]
public sealed record RenameTertiary(Guid CommandId, [Importance(FieldImportance.Tertiary)] string Name) : Command(CommandId);

[ContractName("ver.rename")]
[Label("en", "Rename")]
[GroupLabel("main-data", "en", "Main data")]
public sealed record RenameGroupA(Guid CommandId, [FieldGroup("main-data")] string Name) : Command(CommandId);

[ContractName("ver.rename")]
[Label("en", "Rename")]
[GroupLabel("main-data", "en", "General")]
public sealed record RenameGroupB(Guid CommandId, [FieldGroup("main-data")] string Name) : Command(CommandId);

// UH3 (review of #199): a nested record shared by commands; its [Money] names a currency field with a typo, found
// neither on the line nor on either command that uses it.
public sealed record UhSharedTypoLine([Scale(2), Money("currncy")] decimal Price);

[ContractName("uh.shared-typo-a")]
public sealed record UhSharedTypoA(Guid CommandId, string Currency, IReadOnlyList<UhSharedTypoLine> Lines) : Command(CommandId);

[ContractName("uh.shared-typo-b")]
public sealed record UhSharedTypoB(Guid CommandId, string Currency, IReadOnlyList<UhSharedTypoLine> Lines) : Command(CommandId);

/// <summary>Both commands sharing the line with the typo.</summary>
public sealed class UhSharedTypoModule : IModule
{
    public string Name => "uh";

    public void Register(IModuleBuilder builder) =>
        builder
            .Handle<UhSharedTypoA>((_, _) => Decision.None)
            .Handle<UhSharedTypoB>((_, _) => Decision.None);
}
