using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Givens of spec <c>docs/specs/slice-4/custom-fields.md</c>: the customer fields of its test data table, the invoice
/// fields, the actors, and run helpers that simulate before they execute (design rule 3) and check that a refusal
/// changes nothing.
/// </summary>
public static class CustomFieldTestData
{
    public const string CustomerEntity = "customer";

    public const string InvoiceEntity = "sales-invoice";

    /// <summary>The company's customer field set.</summary>
    public static StreamId CustomerFields => CustomFields.Record(Company, CustomerEntity);

    /// <summary>The company's sales invoice field set.</summary>
    public static StreamId InvoiceFields => CustomFields.Record(Company, InvoiceEntity);

    /// <summary>Customer C's record.</summary>
    public static StreamId C => SalesStreams.Customer(Company, CustomerC);

    /// <summary>An agent acting on its own, a plugin and the system, in the default tenant and company.</summary>
    public static CommandContext As(ActorKind kind) =>
        TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null };

    public static IReadOnlyDictionary<string, string> Labels(string en, string? et = null) =>
        et is null
            ? new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en }
            : new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    public static CustomFieldOption Option(string key, string en, string? et = null) => new(key, Labels(en, et));

    public static JsonElement J(string json) => JsonElement.Parse(json);

    public static CustomValues V(string json) => CustomValues.Parse(json);

    /// <summary>A field of any type on any entity with nothing but the name, labels and type.</summary>
    public static AddCustomField Field(string name, CustomFieldType type, string entity = CustomerEntity) =>
        new(Id(), entity, name, Labels(name.Replace('_', ' '), name.Replace('_', ' ') + " (et)"), type);

    // --- The spec's test data table -------------------------------------------------------------------------------

    public static AddCustomField Region(bool required = false) =>
        new(Id(), CustomerEntity, "region", Labels("Region", "Piirkond"), CustomFieldType.Option,
            Required: required,
            Options: [Option("north", "North", "Põhi"), Option("south", "South", "Lõuna")],
            Placement: new CustomFieldPlacement(CustomFieldGroup.Main, 10));

    public static AddCustomField CreditLimit() =>
        new(Id(), CustomerEntity, "credit_limit", Labels("Credit limit", "Krediidilimiit"), CustomFieldType.Money,
            Min: 0m, Max: 1_000_000m, Placement: new CustomFieldPlacement(CustomFieldGroup.Main, 20));

    public static AddCustomField ContractEnd() =>
        new(Id(), CustomerEntity, "contract_end", Labels("Contract end", "Lepingu lõpp"), CustomFieldType.Date,
            Placement: new CustomFieldPlacement(CustomFieldGroup.More, 10));

    public static AddCustomField Vip(bool required = false) =>
        new(Id(), CustomerEntity, "vip", Labels("VIP", "Püsiklient"), CustomFieldType.YesNo,
            Required: required, Default: J("false"), Placement: new CustomFieldPlacement(CustomFieldGroup.Main, 30));

    public static AddCustomField AccountManager(int maxLength = 20) =>
        new(Id(), CustomerEntity, "account_manager", Labels("Account manager", "Kliendihaldur"), CustomFieldType.Text,
            MaxLength: maxLength, Placement: new CustomFieldPlacement(CustomFieldGroup.Main, 5));

    public static AddCustomField Score() =>
        new(Id(), CustomerEntity, "score", Labels("Score", "Hinne"), CustomFieldType.Number,
            Min: 0m, Max: 10m, Decimals: 1, Placement: new CustomFieldPlacement(CustomFieldGroup.More, 20));

    public static AddCustomField Parent() =>
        new(Id(), CustomerEntity, "parent", Labels("Parent company", "Emaettevõte"), CustomFieldType.Link,
            LinkTo: CustomerEntity, Placement: new CustomFieldPlacement(CustomFieldGroup.More, 30));

    /// <summary>Every customer field of the table, in the table's order.</summary>
    public static Command[] AllCustomerFields() => [Region(), CreditLimit(), ContractEnd(), Vip(), AccountManager(), Score(), Parent()];

    public static AddCustomField ProjectCode() =>
        new(Id(), InvoiceEntity, "project_code", Labels("Project code", "Projekti kood"), CustomFieldType.Text,
            Required: true, Placement: new CustomFieldPlacement(CustomFieldGroup.Main, 0));

    public static AddCustomField CostCenter() =>
        new(Id(), InvoiceEntity, "cost_center", Labels("Cost center", "Kulukoht"), CustomFieldType.Option,
            Options: [Option("ops", "Operations", "Tootmine"), Option("sales", "Sales", "Müük")]);

    public static UpdateCustomField Change(string name, string entity = CustomerEntity) => new(Id(), entity, name);

    public static RemoveCustomField Remove(string name, string entity = CustomerEntity) => new(Id(), entity, name);

    /// <summary>Customer C (or another id) as <see cref="SalesTestData.NewCustomer"/> creates it, with these custom values.</summary>
    public static CreateCustomer NewCustomerWith(CustomValues? custom, Guid? customerId = null) => NewCustomer(customerId) with { Custom = custom };

    /// <summary>A change of customer C: only the given members.</summary>
    public static UpdateCustomer ChangeC(CustomValues? custom = null, string? name = null) => new(Id(), CustomerC, Name: name, Custom: custom);

    /// <summary>An invoice to C (V1's lines) with these custom values.</summary>
    public static PostSalesInvoice InvoiceWith(CustomValues? custom) => V1Invoice() with { Custom = custom };

    // --- Kernel and runs ------------------------------------------------------------------------------------------

    /// <summary>Company EE with the pack, then <paramref name="givenByPerson"/> each as its own plan by a person.</summary>
    public static InMemoryKernel Books(params Command[] givenByPerson) => NewKernel(null, givenByPerson);

    public static CustomFieldSet? FieldSet(InMemoryKernel kernel, string entity = CustomerEntity) =>
        kernel.State<CustomFieldSet>(CustomFields.Record(Company, entity));

    public static CustomFieldDefinition Definition(InMemoryKernel kernel, string name, string entity = CustomerEntity)
    {
        var set = FieldSet(kernel, entity);
        Assert.NotNull(set);
        var field = set.Find(name);
        Assert.True(field is not null, $"The {entity} field set must have '{name}'; it has {string.Join(", ", set.Fields.Select(f => f.Name))}.");
        return field;
    }

    public static CustomerState StateOfC(InMemoryKernel kernel)
    {
        var state = kernel.State<CustomerState>(C);
        Assert.NotNull(state);
        return state;
    }

    /// <summary>Everything a command can change, for "changed nothing" checks.</summary>
    public static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        Numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => n.Key + "#" + n.Value).ToArray(),
        States = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Key + "@" + s.Value.Version + "=" + Json(s.Value.State)).ToArray(),
    });

    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
    }).ToArray());

    /// <summary>Simulates the plan (which must change nothing), executes it, and asserts both results agree.</summary>
    public static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.True(before == Snapshot(kernel), "A simulation must change nothing.");
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary>Runs the plan as a person (or <paramref name="context"/>); it must be accepted.</summary>
    public static ExecutionResult Ok(InMemoryKernel kernel, params Command[] commands) => Ok(kernel, TestContexts.Default, commands);

    public static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.True(result.Succeeded, $"Must be accepted, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Runs the plan as a person; it must be refused and change nothing. Returns every error.</summary>
    public static IReadOnlyList<TypedError> Refused(InMemoryKernel kernel, params Command[] commands) => Refused(kernel, TestContexts.Default, commands);

    public static IReadOnlyList<TypedError> Refused(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var before = Snapshot(kernel);
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.False(result.Committed, "Expected a refusal, but the plan committed.");
        Assert.False(result.Succeeded);
        Assert.True(before == Snapshot(kernel), "A refused plan must change nothing.");
        return result.Errors;
    }

    /// <summary>Asserts the refusal has an error with this code on this field (and rule, when given); returns it.</summary>
    public static TypedError Has(IReadOnlyList<TypedError> errors, string code, string? field, string? rule = null)
    {
        var match = errors.FirstOrDefault(e => e.Code == code && e.Field == field && (rule is null || e.Rule == rule));
        Assert.True(match is not null, $"Expected {code} on '{field}'{(rule is null ? "" : $" rule '{rule}'")}; got {Json(errors)}");
        return match;
    }

    /// <summary>Asserts the refusal is exactly this one error (code, field and, when given, rule).</summary>
    public static TypedError Only(IReadOnlyList<TypedError> errors, string code, string? field, string? rule = null)
    {
        Assert.True(errors.Count == 1, $"Expected only {code} on '{field}'; got {Json(errors)}");
        return Has(errors, code, field, rule);
    }

    /// <summary>Custom values compare by key and JSON value (numbers by value).</summary>
    public static void AssertCustom(CustomValues? expected, CustomValues? actual)
    {
        var e = expected is null || expected.Count == 0 ? null : expected;
        var a = actual is null || actual.Count == 0 ? null : actual;
        Assert.True(
            e is null ? a is null : e.Equals(a),
            $"Custom values differ.{Environment.NewLine}Expected: {e?.ToString() ?? "(none)"}{Environment.NewLine}Actual:   {a?.ToString() ?? "(none)"}");
    }

    /// <summary>A value as a decimal (fails unless it is a JSON number).</summary>
    public static decimal Number(JsonElement value)
    {
        Assert.Equal(JsonValueKind.Number, value.ValueKind);
        return value.GetDecimal();
    }
}
