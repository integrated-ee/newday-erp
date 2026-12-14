using System.Reflection;
using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts C37, C39 and C40: one contract (design rule 5). The module handles exactly the spec's commands, each
/// with en and et labels on the command and every field (nested lines too); REST, simulate, MCP tools and UI metadata are
/// generated from them; the read surface has the contract record and list; every error code has en and et texts.
/// </summary>
public sealed class ContractSurfaceTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] Commands =
    [
        "contract.bill-period",
        "contract.create",
        "contract.index-prices",
        "contract.run-billing",
        "contract.update",
    ];

    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static (Type Type, string Contract)[] ModuleCommands() =>
        [.. Catalog.Commands
            .Where(c => c.Key.Assembly == typeof(ContractsModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    [Fact]
    public void C37_the_module_handles_exactly_the_commands_of_the_spec()
    {
        Assert.Equal(Commands, ModuleCommands().Select(c => c.Contract).ToArray());
        Assert.Contains(ContractsModule.ModuleName, Catalog.Modules);
    }

    [Fact]
    public void C37_the_module_registers_its_events()
    {
        var events = Catalog.Events.Values.ToHashSet(StringComparer.Ordinal);

        Assert.Contains("contract.period-invoiced", events);
        Assert.Contains("contract.period-credited", events);
        Assert.Contains("contract.billing-run-completed", events);

        // Amended by §9 (#304): the module also records a refused contract and a cleared refusal.
        Assert.Contains("contract.billing-refused", events);
        Assert.Contains("contract.billing-refusal-cleared", events);
    }

    [Fact]
    public void C37_every_command_and_event_has_exactly_one_non_blank_title_per_language()
    {
        var types = ModuleCommands().Select(c => c.Type)
            .Concat([typeof(ContractPeriodInvoiced), typeof(ContractPeriodCredited), typeof(ContractBillingRunCompleted), typeof(ContractBillingRefused), typeof(ContractBillingRefusalCleared)]);

        Assert.Empty(types.SelectMany(t => Problems(t.Name, t.GetCustomAttributes<LabelAttribute>(inherit: false))).ToArray());
    }

    [Fact]
    public void C37_every_field_of_a_command_and_its_nested_lines_has_exactly_one_non_blank_label_per_language()
    {
        var fields = Fields();
        var problems = fields.SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>())).ToArray();

        Assert.Empty(problems);
        var names = fields.Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();
        Assert.Contains("CreateContract.lines", names);
        Assert.Contains("ContractLine.unitPrice", names);
        Assert.Contains("RunContractBilling.billingDate", names);
        Assert.Contains("BillContractPeriod.periodStart", names);
    }

    [Fact]
    public void C37_the_contracts_generate_a_rest_endpoint_a_simulate_endpoint_and_an_mcp_tool_per_command()
    {
        var contracts = ContractSet.Generate(Catalog);
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var paths = contracts.ToOpenApi()["paths"]!.AsObject().Select(p => p.Key).ToArray();

        foreach (var name in Commands)
        {
            var command = contracts.FindCommand(name);
            Assert.NotNull(command);
            Assert.Equal(ContractsModule.ModuleName, command.Module);
            Assert.Contains(command.ToolName, tools);
            Assert.Contains($"/commands/{name}", paths);
            Assert.Contains($"/commands/{name}/simulate", paths);
        }
    }

    [Fact]
    public void C37_run_billing_takes_a_required_billing_date_and_an_optional_contract()
    {
        var run = ContractSet.Generate(Catalog).FindCommand("contract.run-billing")!;

        Assert.True(Assert.Single(run.Fields, f => f.Path == "billingDate").Required);
        var code = Assert.Single(run.Fields, f => f.Path == "contractCode");
        Assert.False(code.Required);
        Assert.Equal(ContractReadNames.Contract, code.Reference);

        // Amended by §9 (#304): the shipped contract is unchanged; the server-filled refused is in no generated contract.
        Assert.DoesNotContain(run.Fields, f => f.Path.StartsWith("refused", StringComparison.Ordinal));
    }

    [Fact]
    public void C37_references_point_to_lookups_the_catalog_has()
    {
        var contracts = ContractSet.Generate(Catalog);
        var lookups = Catalog.Lookups.Select(l => l.Entity).ToHashSet(StringComparer.Ordinal);

        var dangling = Commands
            .SelectMany(name => contracts.FindCommand(name)!.Fields.Where(f => f.Reference is not null).Select(f => (name, f.Path, f.Reference!)))
            .Where(r => !lookups.Contains(r.Item3))
            .Select(r => $"{r.name}.{r.Path} -> {r.Item3}")
            .ToArray();

        Assert.Empty(dangling);
        Assert.Contains(ContractReadNames.Contract, lookups);
    }

    [Fact]
    public void C39_the_read_surface_has_the_contract_record_and_the_contract_list_filtered_by_customer()
    {
        var catalog = Catalog;

        var record = Assert.Single(catalog.RecordReads, r => r.Entity == ContractReadNames.Contract);
        Assert.Equal(ContractStreams.ContractCategory, record.Category);
        var list = Assert.Single(catalog.Queries, q => q.Name == ContractReadNames.ContractList);
        Assert.Equal(ContractReadNames.Contract, list.Entity);
        Assert.Contains("customerId", list.Filters);
    }

    [Fact]
    public void C39_a_navigation_view_lists_the_contracts_in_english_and_estonian()
    {
        var views = string.Join("\n", Catalog.Views);

        Assert.Contains(ContractReadNames.ContractList, views, StringComparison.Ordinal);
        Assert.Contains("\"Contracts\"", views, StringComparison.Ordinal);
        Assert.Contains("\"Lepingud\"", views, StringComparison.Ordinal);
    }

    [Fact]
    public void C40_every_error_code_has_a_text_in_english_and_estonian_and_a_next_step_where_it_suggests_a_command()
    {
        var fields = typeof(ContractErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).ToArray();
        string[] spec =
        [
            "contract.code-invalid", "contract.exists", "contract.not-found", "contract.description-required", "contract.lines-required",
            "contract.line-description-required", "contract.line-quantity-invalid", "contract.line-unit-price-invalid", "contract.end-date-invalid",
            "contract.end-date-not-period-end", "contract.end-date-billed", "contract.version-conflict", "contract.index-percent-invalid",
            "contract.index-date-not-period-start", "contract.index-date-billed", "contract.index-exists", "contract.period-not-found",
            "contract.period-already-invoiced",
        ];
        Assert.Superset(spec.ToHashSet(StringComparer.Ordinal), fields.Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal));

        foreach (var field in fields)
        {
            var code = (string)field.GetRawConstantValue()!;
            Assert.StartsWith("contract.", code, StringComparison.Ordinal);
            var texts = field.GetCustomAttributes<TextAttribute>().ToArray();
            Assert.Equal(Languages, texts.Select(t => t.Language).Order(StringComparer.Ordinal).ToArray());
            Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t.Text), $"{code}: blank text"));
        }

        foreach (var suggesting in new[] { ContractErrors.Exists, ContractErrors.NotFound, ContractErrors.EndDateBilled, ContractErrors.PeriodAlreadyInvoiced })
        {
            var field = fields.Single(f => (string)f.GetRawConstantValue()! == suggesting);
            Assert.Equal(Languages, field.GetCustomAttributes<NextStepAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal).ToArray());
        }
    }

    [Fact]
    public void C40_error_codes_are_unique_and_do_not_reuse_event_names()
    {
        var codes = typeof(ContractErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();

        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("contract.period-invoiced", codes);
        Assert.DoesNotContain("contract.period-credited", codes);
    }

    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in ModuleCommands())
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

            if (type.IsClass && type.Assembly == typeof(ContractsModule).Assembly)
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
