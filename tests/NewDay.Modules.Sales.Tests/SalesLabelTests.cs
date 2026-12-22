using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// The sales module's registration and its UI labels. Labels are <see cref="LabelAttribute"/>s on the
/// command records and their positional parameters (ADR 0005 item 12), so the generated schemas, MCP
/// tools and UI metadata carry English and Estonian from the one record (design rule 5). Every sales
/// command, every field and every field of a sales record nested in one (the invoice line) needs
/// exactly one non-blank label per shipped language.
/// </summary>
public sealed class SalesLabelTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] Contracts =
    [
        "customer.create",
        "customer.update",
        "customer.restore-version",
        "customer.propose-vat-treatment", // vat-treatment-person-only T71
        "customer.accept-vat-treatment",
        "customer.reject-vat-treatment",
        "sales.post-invoice",
        "sales.save-invoice-draft", // sales-invoice-drafts (#350)
        "sales.discard-invoice-draft",
        "sales.post-credit-memo",
        "sales.post-standalone-credit-memo", // standalone-credit-memos SCM60 (#405)
        "sales.reverse-credit-memo",
        "sales.mark-internal-correction", // annex-internal-pairs AP7, AP36 (#435)
        "sales.unmark-internal-correction",
    ];

    [Fact]
    public void The_sales_module_handles_exactly_the_customer_and_sales_commands_of_the_slice()
    {
        // [SCENARIO] Slice 1 sections 4 and 5 name these five commands; a missing one is a missing feature,
        // an extra one an unreviewed contract.
        Assert.Equal(Contracts.Order(StringComparer.Ordinal), SalesCommands().Select(c => c.Contract).ToArray());
    }

    [Fact]
    public void Every_sales_command_has_exactly_one_non_blank_title_per_language()
    {
        var problems = SalesCommands()
            .SelectMany(c => Problems(c.Contract, c.Type.GetCustomAttributes<LabelAttribute>(inherit: false)))
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void Every_field_of_a_sales_command_and_of_its_nested_records_has_exactly_one_non_blank_label_per_language()
    {
        var problems = Fields()
            .SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>()))
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void The_label_walk_covers_the_commands_their_fields_and_the_invoice_line()
    {
        // Guards the walk itself, so the label tests cannot pass on an empty list.
        var fields = Fields().Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();

        Assert.Contains("CreateCustomer.customerId", fields);
        Assert.Contains("UpdateCustomer.expectedVersion", fields);
        Assert.Contains("RestoreCustomerVersion.version", fields);
        Assert.Contains("PostSalesInvoice.lines", fields);
        Assert.Contains("PostSalesInvoice.currency", fields);
        Assert.Contains("PostSalesCreditMemo.invoiceNo", fields);
        Assert.Contains("SalesLine.description", fields);
        Assert.Contains("SalesLine.taxCategory", fields);
        Assert.Contains("SalesLine.dimensions", fields);
        Assert.DoesNotContain(fields, f => f.EndsWith(".commandId", StringComparison.Ordinal));
    }

    /// <summary>The commands sales registers itself; the catalog also lists finance's and the kernel's.</summary>
    private static (Type Type, string Contract)[] SalesCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new SalesModule()]).Commands
            .Where(c => c.Key.Assembly == typeof(SalesModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    /// <summary>Every positional parameter except commandId of the sales commands and of the sales records nested in them (SalesLine).</summary>
    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in SalesCommands())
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

            if (type.IsClass && type.Assembly == typeof(SalesModule).Assembly)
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
