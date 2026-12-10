using System.Reflection;
using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R48: one contract (design rule 5). The CRM commands are C# records with en and et labels on the
/// command and on every field (and on every field of a CRM record nested in one); REST, MCP tools and UI
/// metadata are generated from them; <c>sales.post-invoice</c> gains the optional <c>quoteId</c>.
/// </summary>
public sealed class CrmContractTests
{
    private static readonly string[] Languages = ["en", "et"];

    /// <summary>Every command the spec names, in contract-name order.</summary>
    private static readonly string[] Contracts =
    [
        "contact.create",
        "contact.link-party",
        "contact.restore-version",
        "contact.unlink-party",
        "contact.update",
        "crm.complete-task",
        "crm.create-opportunity",
        "crm.define-pipeline",
        "crm.log-interaction",
        "crm.lose-opportunity",
        "crm.move-opportunity",
        "crm.reopen-opportunity",
        "crm.update-opportunity",
        "crm.win-opportunity",
        "sales.accept-quote",
        "sales.create-quote",
        "sales.decline-quote",
        "sales.expire-quote",
        "sales.issue-quote",
        "sales.revise-quote",
        "sales.update-quote",
    ];

    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static (Type Type, string Contract)[] CrmCommands() =>
        [.. Catalog.Commands
            .Where(c => c.Key.Assembly == typeof(CrmModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    [Fact]
    public void R48_the_crm_module_handles_exactly_the_commands_of_the_spec()
    {
        // A missing one is a missing feature, an extra one an unreviewed contract.
        Assert.Equal(Contracts, CrmCommands().Select(c => c.Contract).ToArray());
    }

    [Fact]
    public void R48_every_crm_command_has_exactly_one_non_blank_title_per_language()
    {
        var problems = CrmCommands().SelectMany(c => Problems(c.Contract, c.Type.GetCustomAttributes<LabelAttribute>(inherit: false))).ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void R48_every_field_of_a_crm_command_and_its_nested_records_has_exactly_one_non_blank_label_per_language()
    {
        var fields = Fields();
        var problems = fields.SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>())).ToArray();

        Assert.Empty(problems);
        // Guards the walk itself, so the label test cannot pass on an empty list.
        var names = fields.Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();
        Assert.Contains("CreateContact.companyContactId", names);
        Assert.Contains("DefinePipeline.stages", names);
        Assert.Contains("PipelineStage.probability", names);
        Assert.Contains("CreateSalesQuote.lines", names);
        Assert.Contains("LogInteraction.occurredAt", names);
    }

    [Fact]
    public void R48_the_contracts_generate_with_a_rest_endpoint_a_simulate_endpoint_and_an_mcp_tool_per_crm_command()
    {
        var contracts = ContractSet.Generate(Catalog);
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var paths = contracts.ToOpenApi()["paths"]!.AsObject().Select(p => p.Key).ToArray();

        foreach (var name in Contracts)
        {
            var command = contracts.FindCommand(name);
            Assert.NotNull(command);
            Assert.Contains(command.ToolName, tools);
            Assert.Contains($"/commands/{name}", paths);
            Assert.Contains($"/commands/{name}/simulate", paths); // simulate works for every new command
        }
    }

    [Fact]
    public void R48_the_invoice_command_gains_an_optional_quote_reference()
    {
        var invoice = ContractSet.Generate(Catalog).FindCommand("sales.post-invoice")!;

        var quoteId = Assert.Single(invoice.Fields, f => f.Path == "quoteId");
        Assert.False(quoteId.Required);
        Assert.Equal(CrmReadNames.Quote, quoteId.Reference);
        Assert.Equal(["en", "et"], quoteId.Labels.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void R48_crm_references_point_to_lookups_the_catalog_has()
    {
        // A field that references an entity without a lookup is a picker that can never be filled in.
        // The quote lines carry the shipment references of orders O2 (#139), whose lookups the Orders module provides;
        // quotes refuse those fields (decision on #194). Orders, with the Inventory and Purchasing modules it builds on,
        // joins this test's catalog only.
        var catalog = ModuleCatalog.Build([.. AllModules(), new PurchasingModule(), new InventoryModule(), new OrdersModule()]);
        var contracts = ContractSet.Generate(catalog);
        var lookups = catalog.Lookups.Select(l => l.Entity).ToHashSet(StringComparer.Ordinal);

        var dangling = Contracts
            .SelectMany(name => contracts.FindCommand(name)!.Fields.Where(f => f.Reference is not null).Select(f => (name, f.Path, f.Reference!)))
            .Where(r => !lookups.Contains(r.Item3))
            .Select(r => $"{r.name}.{r.Path} -> {r.Item3}")
            .ToArray();

        Assert.Empty(dangling);
    }

    /// <summary>Every positional parameter except commandId of the CRM commands and of the CRM records nested in them.</summary>
    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in CrmCommands())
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

            if (type.IsClass && type.Assembly == typeof(CrmModule).Assembly)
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
