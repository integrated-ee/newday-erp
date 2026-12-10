using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// The currency commands are finance commands like the others: registered by the finance module and
/// labelled in both shipped languages on the record (ADR 0005 item 12), so the generated schemas, MCP
/// tools and UI metadata need no second definition.
/// </summary>
public sealed class CurrencyLabelTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly Type[] CurrencyCommands = [typeof(CreateCurrency), typeof(SetExchangeRate)];

    [Fact]
    public void The_finance_module_registers_the_currency_commands_under_their_contract_names()
    {
        var commands = ModuleCatalog.Build([new FinanceModule()]).Commands;

        Assert.Equal("currency.create", commands[typeof(CreateCurrency)]);
        Assert.Equal("currency.set-exchange-rate", commands[typeof(SetExchangeRate)]);
    }

    [Fact]
    public void Every_currency_command_and_field_has_exactly_one_non_blank_label_per_language()
    {
        var problems = CurrencyCommands
            .SelectMany(type => Problems(type.Name, type.GetCustomAttributes<LabelAttribute>(inherit: false))
                .Concat(Parameters(type).SelectMany(p => Problems($"{type.Name}.{p.Name}", p.GetCustomAttributes<LabelAttribute>()))))
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void The_label_walk_sees_every_field_but_the_command_id()
    {
        // Guards the walk, so the label test cannot pass on an empty list.
        Assert.Equal(new[] { "Code", "Name", "Decimals" }, Parameters(typeof(CreateCurrency)).Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "Currency", "ValidFrom", "Rate" }, Parameters(typeof(SetExchangeRate)).Select(p => p.Name).ToArray());
    }

    private static ParameterInfo[] Parameters(Type record) =>
        [.. record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters()
            .Where(p => p.Name != nameof(Command.CommandId))];

    private static IEnumerable<string> Problems(string what, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var matching = list.Where(l => l.Language == language).ToArray();
            if (matching.Length != 1)
            {
                yield return FormattableString.Invariant($"{what}: {matching.Length} '{language}' labels, expected exactly one");
            }
            else if (string.IsNullOrWhiteSpace(matching[0].Text))
            {
                yield return $"{what}: the '{language}' label is blank";
            }
        }
    }
}
