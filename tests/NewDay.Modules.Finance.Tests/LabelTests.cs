using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// The finance module's registration and its UI labels. Labels are <see cref="LabelAttribute"/>s on
/// the command records and their positional parameters, so the record stays the one definition of
/// its contract (design rule 5) and the generator carries them into schemas, MCP tools and UI
/// metadata. Every finance command and field needs exactly one label per shipped language; enum
/// members have no labels yet (the attribute cannot target them).
/// </summary>
public sealed class LabelTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] Contracts =
    [
        "company.create",
        "company.open-fiscal-year",
        "account.create",
        "account.update",
        "dimension.create",
        "dimension.create-value",
        "dimension.set-global",
        "posting.create-customer-group",
        "posting.update-customer-group",
        "posting.set-general-setup",
        "posting.create-product-group",
        "posting.update-product-group",
        "tax.create-category",
        "tax.update-category",
        "tax.set-rate",
        "countrypack.apply",
    ];

    [Fact]
    public void The_finance_module_handles_every_setup_command_of_the_slice()
    {
        var registered = FinanceCommands().Select(c => c.Contract).ToArray();

        Assert.All(Contracts, c => Assert.Contains(c, registered));
        Assert.DoesNotContain("numbering.create-series", registered);
    }

    [Fact]
    public void Every_finance_command_has_exactly_one_non_blank_title_per_language()
    {
        var problems = FinanceCommands()
            .SelectMany(c => Problems(c.Contract, c.Type.GetCustomAttributes<LabelAttribute>(inherit: false)))
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void Every_field_of_a_finance_command_and_of_its_nested_records_has_exactly_one_non_blank_label_per_language()
    {
        var problems = Fields()
            .SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>()))
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void The_label_walk_covers_the_commands_their_fields_and_the_nested_records()
    {
        // Guards the walk itself, so the label tests cannot pass on an empty list.
        var commands = FinanceCommands().Select(c => c.Contract).ToArray();
        var fields = Fields().Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();

        Assert.True(commands.Length >= Contracts.Length, "Every slice command must be walked.");
        Assert.DoesNotContain(commands, c => c.StartsWith("period.", StringComparison.Ordinal) || c.StartsWith("number-series.", StringComparison.Ordinal));
        Assert.Contains("CreateCompany.companyId", fields);
        Assert.Contains("OpenFiscalYear.start", fields);
        Assert.Contains("CreateCustomerPostingGroup.receivablesAccount", fields);
        Assert.Contains("TaxRate.validFrom", fields);
        Assert.Contains("TaxPointRule.dayOfFollowingMonth", fields);
        Assert.DoesNotContain(fields, f => f.EndsWith(".commandId", StringComparison.Ordinal));
    }

    /// <summary>The commands finance registers itself; the catalog also lists the kernel's built-ins (period.*, number-series.define).</summary>
    private static (Type Type, string Contract)[] FinanceCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule()]).Commands
            .Where(c => c.Key.Assembly == typeof(FinanceModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    /// <summary>Every positional parameter except commandId of the finance commands and of the finance records nested in them (TaxRate, TaxPointRule).</summary>
    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in FinanceCommands())
        {
            AddFields(type, fields, seen);
        }

        return [.. fields];
    }

    private static void AddFields(Type recordType, List<(Type, ParameterInfo)> fields, HashSet<Type> seen)
    {
        if (!seen.Add(recordType))
        {
            return;
        }

        foreach (var parameter in recordType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters())
        {
            if (parameter.Name == nameof(Command.CommandId))
            {
                continue;
            }

            fields.Add((recordType, parameter));
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                type = type.GetGenericArguments()[0];
            }

            if (type.IsClass && type.Assembly == typeof(FinanceModule).Assembly)
            {
                AddFields(type, fields, seen);
            }
        }
    }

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
