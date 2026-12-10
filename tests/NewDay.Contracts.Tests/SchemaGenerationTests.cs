using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Scenario M1, part 1: JSON Schemas are generated from the command records and agree with the
/// deserializer that reads commands. One definition per contract (design rule 5): if the schema an
/// agent or UI validates against disagreed with what the server accepts, every client would be wrong.
/// </summary>
public sealed class SchemaGenerationTests
{
    private static CommandContract Contract(string name) =>
        ToyHost.ToyContracts().FindCommand(name) ?? throw new InvalidOperationException($"No contract {name}.");

    private static JsonObject Property(JsonObject schema, string name) => Obj(Obj(schema["properties"])[name]);

    [Fact]
    public void Every_registered_command_and_event_gets_a_contract_ordered_by_name_with_module_and_tool_name()
    {
        // [SCENARIO] Contract names are the stable public identity (route, tool, schema); order is
        // ordinal by name so generated files never reshuffle; the tool name is the name with '.' and
        // '-' turned into '_' because providers only accept [a-z0-9_].
        var contracts = ToyHost.ToyContracts();

        Assert.Equal(new[] { "toy.deposit", "toy.issue-invoice", "toy.open-account" }, contracts.Commands.Select(c => c.Name).ToArray());
        Assert.Equal(new[] { "toy_deposit", "toy_issue_invoice", "toy_open_account" }, contracts.Commands.Select(c => c.ToolName).ToArray());
        Assert.All(contracts.Commands, c => Assert.Equal("toy", c.Module));
        Assert.Equal(typeof(Deposit), contracts.Commands[0].CommandType);
        Assert.Equal(new[] { "toy.account-opened", "toy.deposited", "toy.invoice-issued" }, contracts.Events.Select(e => e.Name).ToArray());
        Assert.Equal(typeof(Deposited), contracts.Events[1].EventType);
        Assert.All(contracts.Events, e => Assert.Equal("toy", e.Module));
    }

    [Fact]
    public void A_command_is_found_by_contract_name_or_tool_name_and_an_unknown_name_gives_null()
    {
        // [SCENARIO] REST routes and MCP tools both resolve commands through FindCommand; REST accepts
        // either spelling, MCP only knows tool names.
        var contracts = ToyHost.ToyContracts();

        Assert.Equal("toy.issue-invoice", contracts.FindCommand("toy.issue-invoice")?.Name);
        Assert.Equal("toy.issue-invoice", contracts.FindCommand("toy_issue_invoice")?.Name);
        Assert.Null(contracts.FindCommand("toy.nope"));
        Assert.Null(contracts.FindCommand("toy.deposited")); // an event is not a command
    }

    [Fact]
    public void The_root_is_a_closed_object_whose_required_list_is_the_constructor_parameters_without_defaults()
    {
        // [SCENARIO] The reader refuses unknown members and missing required constructor parameters,
        // so the schema must say additionalProperties false and require exactly commandId, accountNo
        // and amount; note has a default and is optional.
        var schema = Contract("toy.deposit").Schema();

        Assert.Equal("object", Str(schema["type"]));
        Assert.False(Bool(schema["additionalProperties"]), "Unknown members are refused, so additionalProperties must be false.");
        Assert.Equal(new[] { "accountNo", "amount", "commandId", "note" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "accountNo", "amount", "commandId" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Properties_required_and_nullability_agree_with_the_record_constructor_for_every_command()
    {
        // [SCENARIO] Checked independently by reflection over every toy and shipped command, so a
        // generator that drifts from ContractJson's reading rules (RespectRequiredConstructorParameters,
        // RespectNullableAnnotations, camelCase) fails here rather than in a client.
        var nullability = new NullabilityInfoContext();
        var contracts = ToyHost.ToyContracts().Commands
            .Concat(ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).Commands);

        foreach (var contract in contracts)
        {
            // [ServerFilled] members are left out of every contract (platform-hooks-invites.md Q4, Q5; #264).
            var all = Assert.Single(contract.CommandType.GetConstructors()).GetParameters();
            var parameters = all.Where(p => !IsServerFilled(contract.CommandType, p)).ToArray();
            var schema = contract.Schema();
            var properties = Obj(schema["properties"]);
            Assert.All(all.Except(parameters), p => Assert.False(properties.ContainsKey(JsonNamingPolicy.CamelCase.ConvertName(p.Name!)), $"{contract.Name}.{p.Name} is server-filled"));
            var camel = parameters.Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!)).ToArray();

            Assert.Equal(camel.Order(StringComparer.Ordinal).ToArray(), Keys(properties));
            // Required: a member without a default, or one marked [RequiredInContract] (ADR 0002 item 10: optional in
            // C# so a typed caller gets the handler's typed error, required on the wire, e.g. vatTreatment on create).
            Assert.Equal(
                parameters.Where(p => !p.HasDefaultValue || RequiredInContract(contract.CommandType, p)).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!)).Order(StringComparer.Ordinal).ToArray(),
                Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
            foreach (var parameter in parameters)
            {
                var property = Obj(properties[JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!)]);
                if (RequiredInContract(contract.CommandType, parameter) && property.ContainsKey("default"))
                {
                    Assert.Fail($"{contract.Name}.{parameter.Name}: a [RequiredInContract] member must not advertise a default.");
                }

                var nullable = nullability.Create(parameter).ReadState == NullabilityState.Nullable;
                if (nullable != Types(property["type"]).Contains("null", StringComparer.Ordinal))
                {
                    Assert.Fail($"{contract.Name}.{parameter.Name}: a {(nullable ? "nullable" : "non-nullable")} member must {(nullable ? "" : "not ")}have \"null\" in its schema type.");
                }
            }
        }
    }

    /// <summary>The member is marked <see cref="RequiredInContractAttribute"/> on its constructor parameter or its property.</summary>
    private static bool RequiredInContract(Type commandType, ParameterInfo parameter) =>
        parameter.GetCustomAttribute<RequiredInContractAttribute>() is not null
        || commandType.GetProperty(parameter.Name!)?.GetCustomAttribute<RequiredInContractAttribute>() is not null;

    private static bool IsServerFilled(Type command, ParameterInfo parameter) =>
        parameter.IsDefined(typeof(ServerFilledAttribute), inherit: false)
        || command.GetProperty(parameter.Name!)?.IsDefined(typeof(ServerFilledAttribute), inherit: false) == true;

    [Fact]
    public void Member_types_map_to_json_schema_types_and_formats()
    {
        // [SCENARIO] Numbers must be JSON numbers (Strict number handling refuses "100"), so a decimal
        // is "number" alone, never ["number","string"]; ids are uuids, dates are dates, enums are their
        // kebab-case wire names.
        var deposit = Contract("toy.deposit").Schema();
        var invoice = Contract("toy.issue-invoice").Schema();
        var open = Contract("toy.open-account").Schema();

        Assert.Equal(new[] { "string" }, Types(Property(deposit, "commandId")["type"]));
        Assert.Equal("uuid", Str(Property(deposit, "commandId")["format"]));
        Assert.Equal(new[] { "string" }, Types(Property(deposit, "accountNo")["type"]));
        Assert.Equal(new[] { "number" }, Types(Property(deposit, "amount")["type"]));
        Assert.Equal(new[] { "null", "string" }, Types(Property(deposit, "note")["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("date", Str(Property(invoice, "invoiceDate")["format"]));
        Assert.Equal(new[] { "array" }, Types(Property(invoice, "lines")["type"]));
        Assert.Equal(new[] { "current", "savings-plus" }, Strings(Property(open, "kind")["enum"]));
    }

    [Fact]
    public void Nested_records_are_closed_objects_with_their_own_required_members()
    {
        // [SCENARIO] The reader applies the same rules to invoice lines as to the command, so the item
        // schema must be closed and require every line member (none has a default).
        var items = Obj(Property(Contract("toy.issue-invoice").Schema(), "lines")["items"]);

        Assert.Equal("object", Str(items["type"]));
        Assert.False(Bool(items["additionalProperties"]), "Invoice lines refuse unknown members too.");
        Assert.Equal(new[] { "description", "quantity", "unitPrice" }, Keys(items["properties"]));
        Assert.Equal(new[] { "description", "quantity", "unitPrice" }, Strings(items["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Scale_becomes_x_scale_and_multipleOf_in_the_full_schema()
    {
        // [SCENARIO] Amounts are at currency precision (2), quantities here at 3: the full contract says
        // so with x-scale (for UIs) and multipleOf 10^-n (for validators). Members without [Scale] get neither.
        var deposit = Contract("toy.deposit").Schema();
        var line = Obj(Obj(Property(Contract("toy.issue-invoice").Schema(), "lines")["items"])["properties"]);

        Assert.Equal(2m, Num(Property(deposit, "amount")["x-scale"]));
        Assert.Equal(0.01m, Num(Property(deposit, "amount")["multipleOf"]));
        Assert.Equal(3m, Num(Obj(line["quantity"])["x-scale"]));
        Assert.Equal(0.001m, Num(Obj(line["quantity"])["multipleOf"]));
        Assert.Equal(2m, Num(Obj(line["unitPrice"])["x-scale"]));
        Assert.Equal(0.01m, Num(Obj(line["unitPrice"])["multipleOf"]));
        Assert.False(Property(deposit, "note").ContainsKey("x-scale"));
        Assert.False(Property(deposit, "accountNo").ContainsKey("multipleOf"));
    }

    [Fact]
    public void Labels_and_hints_become_title_description_and_x_keywords_on_the_root()
    {
        // [SCENARIO] English is the default language of title/description; every language is kept in
        // x-labels/x-hints for the UI; x-contract and x-module tie the schema to its contract.
        var deposit = Contract("toy.deposit");
        var schema = deposit.Schema();

        Assert.Equal("Deposit", Str(schema["title"]));
        Assert.Equal("Deposits money into an account.", Str(schema["description"]));
        Assert.Equal("toy.deposit", Str(schema["x-contract"]));
        Assert.Equal("toy", Str(schema["x-module"]));
        Assert.Equal("Deposit", Str(Obj(schema["x-labels"])["en"]));
        Assert.Equal("Sissemakse", Str(Obj(schema["x-labels"])["et"]));
        Assert.Equal("Deposits money into an account.", Str(Obj(schema["x-hints"])["en"]));
        Assert.Equal("Sissemakse", deposit.Labels["et"]);
        Assert.Equal("Deposits money into an account.", deposit.Hints["en"]);
    }

    [Fact]
    public void Member_labels_and_hints_become_title_description_and_x_keywords()
    {
        // [SCENARIO] Field captions and help text come from the record, in every language declared,
        // whether the attribute sits on the positional parameter or on the property.
        var deposit = Contract("toy.deposit").Schema();
        var line = Obj(Obj(Property(Contract("toy.issue-invoice").Schema(), "lines")["items"])["properties"]);

        var accountNo = Property(deposit, "accountNo");
        Assert.Equal("Account no.", Str(accountNo["title"]));
        Assert.Equal("Konto nr", Str(Obj(accountNo["x-labels"])["et"]));
        var note = Property(deposit, "note");
        Assert.Equal("Shown on the statement.", Str(note["description"]));
        Assert.Equal("Kuvatakse väljavõttel.", Str(Obj(note["x-hints"])["et"]));
        var description = Obj(line["description"]);
        Assert.Equal("Line text", Str(description["title"]));
        Assert.Equal("Rea tekst", Str(Obj(description["x-labels"])["et"]));
    }

    [Fact]
    public void Without_an_English_label_the_title_is_the_humanized_name()
    {
        // [SCENARIO] Every command and field must have an English caption even when the module author
        // gave none: "OpenAccount" -> "Open account", "CommandId" -> "Command id". A declared label in
        // another language does not replace the English fallback.
        var open = Contract("toy.open-account");
        var schema = open.Schema();
        var invoice = Contract("toy.issue-invoice").Schema();
        var line = Obj(Obj(Property(invoice, "lines")["items"])["properties"]);

        Assert.Equal("Open account", Str(schema["title"]));
        Assert.Equal("Open account", open.Labels["en"]);
        Assert.Equal("Ava konto", open.Labels["et"]);
        Assert.Equal("Open account", Str(Obj(schema["x-labels"])["en"]));
        Assert.Equal("Command id", Str(Property(schema, "commandId")["title"]));
        Assert.Equal("Amount", Str(Property(Contract("toy.deposit").Schema(), "amount")["title"]));
        Assert.Equal("Invoice date", Str(Property(invoice, "invoiceDate")["title"]));
        Assert.Equal("Unit price", Str(Obj(line["unitPrice"])["title"]));
        Assert.Equal("Command id", Str(Obj(Property(schema, "commandId")["x-labels"])["en"]));
    }

    [Fact]
    public void Without_hints_there_is_no_description_and_no_x_hints()
    {
        // [SCENARIO] Empty metadata is omitted rather than written as blanks, so a UI can tell "no
        // hint" from "an empty hint".
        var open = Contract("toy.open-account");
        var schema = open.Schema();

        Assert.Empty(open.Hints);
        Assert.False(schema.ContainsKey("description"));
        Assert.False(schema.ContainsKey("x-hints"));
        Assert.False(Property(schema, "accountNo").ContainsKey("x-hints"));
    }

    [Fact]
    public void Schema_returns_a_fresh_copy_each_call()
    {
        // [SCENARIO] Callers (the overlay of custom fields, tests) may edit what they get; that must
        // never change the contract everyone else sees.
        var contract = Contract("toy.deposit");

        contract.Schema()["title"] = "Changed";
        Obj(contract.ToolInputSchema()["properties"]).Remove("amount");

        Assert.Equal("Deposit", Str(contract.Schema()["title"]));
        Assert.True(Obj(contract.ToolInputSchema()["properties"]).ContainsKey("amount"));
    }

    [Fact]
    public void Event_contracts_carry_their_schema_labels_and_module()
    {
        // [SCENARIO] Events are contracts too (stored and replayed by name): the UI metadata needs
        // their schema and labels, and the German label shows events can declare any language.
        var deposited = Assert.Single(ToyHost.ToyContracts().Events, e => e.Name == "toy.deposited");
        var schema = deposited.Schema();

        Assert.Equal("Deposited", deposited.Labels["en"]);
        Assert.Equal("Eingezahlt", deposited.Labels["de"]);
        Assert.Equal("object", Str(schema["type"]));
        Assert.Equal(new[] { "accountNo", "amount", "note" }, Keys(schema["properties"]));
        Assert.Contains("null", Types(Property(schema, "note")["type"]));
    }
}

/// <summary>Scenario M1: the generated fields list a UI builds forms from.</summary>
public sealed class FieldContractTests
{
    private static FieldContract Field(string command, string path) =>
        Assert.Single(ToyHost.ToyContracts().FindCommand(command)!.Fields, f => f.Path == path);

    [Fact]
    public void Fields_flatten_every_member_but_the_command_id_with_nested_and_array_paths()
    {
        // [SCENARIO] commandId is generated by the client, never typed by a user; nested array members
        // are addressed as "lines[].quantity" and the array itself is a field too.
        var contracts = ToyHost.ToyContracts();

        Assert.Equal(
            new[] { "accountNo", "amount", "note" },
            contracts.FindCommand("toy.deposit")!.Fields.Select(f => f.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { "accountNo", "invoiceDate", "lines", "lines[].description", "lines[].quantity", "lines[].unitPrice" },
            contracts.FindCommand("toy.issue-invoice")!.Fields.Select(f => f.Path).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Field_kinds_required_nullable_scale_and_options_follow_the_record()
    {
        // [SCENARIO] Each kind decides the input widget; required/nullable decide validation; scale the
        // number of decimals shown; options the enum drop-down. Values pinned per member below.
        var accountNo = Field("toy.deposit", "accountNo");
        Assert.Equal(("text", true, false, (int?)null), (accountNo.Kind, accountNo.Required, accountNo.Nullable, accountNo.Scale));
        Assert.Null(accountNo.Options);
        Assert.Equal("Account no.", accountNo.Labels["en"]);
        Assert.Equal("Konto nr", accountNo.Labels["et"]);

        var amount = Field("toy.deposit", "amount");
        Assert.Equal(("number", true, false, (int?)2), (amount.Kind, amount.Required, amount.Nullable, amount.Scale));
        Assert.Equal("Amount", amount.Labels["en"]);

        var note = Field("toy.deposit", "note");
        Assert.Equal(("text", false, true, (int?)null), (note.Kind, note.Required, note.Nullable, note.Scale));
        Assert.Equal("Shown on the statement.", note.Hints["en"]);

        Assert.Equal("date", Field("toy.issue-invoice", "invoiceDate").Kind);
        Assert.Equal("array", Field("toy.issue-invoice", "lines").Kind);
        var quantity = Field("toy.issue-invoice", "lines[].quantity");
        Assert.Equal(("number", true, false, (int?)3), (quantity.Kind, quantity.Required, quantity.Nullable, quantity.Scale));
        Assert.Equal("Line text", Field("toy.issue-invoice", "lines[].description").Labels["en"]);

        var kind = Field("toy.open-account", "kind");
        Assert.Equal("enum", kind.Kind);
        Assert.Equal(new[] { "current", "savings-plus" }, kind.Options);
    }
}

/// <summary>Scenario M1: reading a command payload with the same rules the schema states.</summary>
public sealed class CommandReaderTests
{
    private static CommandContract DepositContract => ToyHost.ToyContracts().FindCommand("toy.deposit")!;

    private static JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);

    private static TypedError Refused(CommandReadResult read)
    {
        Assert.False(read.Succeeded, "The payload must be refused.");
        var error = Assert.Single(read.Errors);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        return error;
    }

    [Fact]
    public void A_valid_payload_reads_into_the_command_record()
    {
        // [SCENARIO] The decimal keeps its exact value (money is decimal, never double) and the
        // optional note defaults to null.
        var id = Guid.NewGuid();
        var read = CommandReader.Read(DepositContract, Element(Payloads.Deposit(id, "A-1", 100.10m)));

        Assert.True(read.Succeeded, string.Join("; ", read.Errors.Select(e => e.Message)));
        Assert.Empty(read.Errors);
        Assert.Equal(new Deposit(id, "A-1", 100.10m), Assert.IsType<Deposit>(read.Command));
    }

    [Fact]
    public void Enums_dates_and_nested_lines_read_from_their_wire_forms()
    {
        // [SCENARIO] The wire forms the schema advertises ("savings-plus", "2026-11-30", line objects)
        // are exactly what the reader accepts.
        var contracts = ToyHost.ToyContracts();
        var id = Guid.NewGuid();

        var open = CommandReader.Read(contracts.FindCommand("toy.open-account")!, Element(Payloads.OpenAccount(id, "B-2", "Bob")));
        var invoice = CommandReader.Read(contracts.FindCommand("toy.issue-invoice")!, Element(Payloads.Invoice(id, "A-1")));

        Assert.Equal(AccountKind.SavingsPlus, Assert.IsType<OpenAccount>(open.Command).Kind);
        var issued = Assert.IsType<IssueInvoice>(invoice.Command);
        Assert.Equal(new DateOnly(2026, 11, 30), issued.InvoiceDate);
        Assert.Equal(new InvoiceLine("Travel", 1.5m, 33.33m), issued.Lines[1]);
    }

    [Fact]
    public void A_number_sent_as_a_string_is_refused_naming_the_field()
    {
        // [SCENARIO] Strict number handling: "100" is not an amount. Accepting it would make the
        // schema ("type": "number") a lie and let agents send ambiguous text.
        var error = Refused(CommandReader.Read(DepositContract, Parse("""{"commandId":"6c1c3a52-07a4-4c39-9a51-6f0b6a0e1a01","accountNo":"A-1","amount":"100"}""")));

        Assert.Equal("amount", error.Field);
        Assert.Equal("schema", error.Rule);
    }

    [Fact]
    public void The_field_of_a_nested_problem_is_its_json_path_and_the_prefix_is_prepended()
    {
        // [SCENARIO] Agents fix a payload by its field path: "lines[1].quantity" inside a command and
        // "steps[0].input.lines[1].quantity" inside a plan.
        var invoice = ToyHost.ToyContracts().FindCommand("toy.issue-invoice")!;
        var payload = Payloads.Invoice(Guid.NewGuid(), "A-1");
        Obj(Arr(payload["lines"])[1])["quantity"] = "1.5";
        var input = Element(payload);

        Assert.Equal("lines[1].quantity", Refused(CommandReader.Read(invoice, input)).Field);
        Assert.Equal("steps[0].input.lines[1].quantity", Refused(CommandReader.Read(invoice, input, "steps[0].input")).Field);
    }

    [Fact]
    public void An_unknown_member_is_refused_as_the_schema_says()
    {
        // [SCENARIO] additionalProperties false in the schema; a typo like "ammount" must not be
        // silently dropped (the deposit would go through without the intended amount check).
        var error = Refused(CommandReader.Read(DepositContract, Parse("""{"commandId":"6c1c3a52-07a4-4c39-9a51-6f0b6a0e1a01","accountNo":"A-1","amount":5,"ammount":5}""")));

        Assert.Equal("schema", error.Rule);
    }

    [Fact]
    public void A_missing_required_member_is_refused()
    {
        // [SCENARIO] "amount" is required in the schema, so a payload without it must not read as 0.
        Refused(CommandReader.Read(DepositContract, Parse("""{"commandId":"6c1c3a52-07a4-4c39-9a51-6f0b6a0e1a01","accountNo":"A-1"}""")));
    }

    [Fact]
    public void Null_for_a_non_nullable_member_is_refused()
    {
        // [SCENARIO] accountNo has no "null" in its schema type, so the reader must refuse null too.
        Refused(CommandReader.Read(DepositContract, Parse("""{"commandId":"6c1c3a52-07a4-4c39-9a51-6f0b6a0e1a01","accountNo":null,"amount":5}""")));
    }

    [Fact]
    public void A_duplicated_member_is_refused()
    {
        // [SCENARIO] {"amount":1,"amount":1000} must not be resolved silently by last-wins.
        Refused(CommandReader.Read(DepositContract, Parse("""{"commandId":"6c1c3a52-07a4-4c39-9a51-6f0b6a0e1a01","accountNo":"A-1","amount":1,"amount":1000}""")));
    }

    [Fact]
    public void An_empty_command_id_is_refused_with_its_own_rule()
    {
        // [SCENARIO] The command id is the idempotency key; an empty one would make every client's
        // retries collide. Code, field and rule are pinned by the contract.
        var error = Refused(CommandReader.Read(DepositContract, Element(Payloads.Deposit(Guid.Empty, "A-1", 5m))));

        Assert.Equal("commandId", error.Field);
        Assert.Equal("command-id-required", error.Rule);
    }

    [Fact]
    public void A_non_object_payload_is_refused()
    {
        // [SCENARIO] An array or a string is not a command.
        Refused(CommandReader.Read(DepositContract, Parse("""[1,2,3]""")));
    }
}

/// <summary>A toy event with a member marked <see cref="OptionalInContractAttribute"/> (standalone credit memos SCM63, #405).</summary>
[ContractName("optional.marked")]
public sealed record OptionalMarked(string No, [OptionalInContract] string? InvoiceNo, string? Note, int Count, DateOnly On) : Event;

/// <summary>The same members as <see cref="OptionalMarked"/> without the attribute.</summary>
[ContractName("optional.plain")]
public sealed record OptionalPlain(string No, string? InvoiceNo, string? Note, int Count, DateOnly On) : Event;

/// <summary>A command so the toy module has something to handle.</summary>
[ContractName("optional.touch")]
public sealed record OptionalTouch(Guid CommandId) : Command(CommandId);

public sealed class OptionalInContractModule : IModule
{
    public string Name => "optional";

    public void Register(IModuleBuilder builder) =>
        builder.Event<OptionalMarked>().Event<OptionalPlain>().Handle<OptionalTouch>((_, _) => Decision.None);
}

/// <summary>
/// Review follow-up minor 1 (#405, orchestrator on #194): <c>[OptionalInContract]</c> drops exactly its member from
/// <c>required</c> and changes nothing else in the schema: the member stays listed with its <c>["string","null"]</c> type,
/// and the other members, their types and the rest of the schema are those of the same record without the attribute.
/// </summary>
public sealed class OptionalInContractSchemaTests
{
    private static JsonObject Schema(string name) =>
        Assert.Single(ContractSet.Generate(ModuleCatalog.Build([new OptionalInContractModule()])).Events, e => e.Name == name).Schema();

    [Fact]
    public void OptionalInContract_drops_the_member_from_required_and_changes_nothing_else()
    {
        var marked = Schema("optional.marked");
        var plain = Schema("optional.plain");

        // Without the attribute a nullable member without default is required (ContractJson's reading rules).
        Assert.Equal(new[] { "count", "invoiceNo", "no", "note", "on" }, Strings(plain["required"]).Order(StringComparer.Ordinal).ToArray());
        // With it, only invoiceNo leaves required.
        Assert.Equal(new[] { "count", "no", "note", "on" }, Strings(marked["required"]).Order(StringComparer.Ordinal).ToArray());

        // The member stays, nullable, with no default.
        var invoiceNo = Obj(Obj(marked["properties"])["invoiceNo"]);
        Assert.Equal(new[] { "null", "string" }, Types(invoiceNo["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.False(invoiceNo.ContainsKey("default"), "An optional-in-contract member must not invent a default.");

        // Everything but required (and the two records' names and labels) is identical to the record without the attribute.
        static string WithoutRequired(JsonObject schema)
        {
            var copy = schema.DeepClone().AsObject();
            copy.Remove("required");
            foreach (var key in new[] { "title", "$id", "description", "x-contract", "x-labels" }.Where(copy.ContainsKey))
            {
                copy.Remove(key);
            }

            return copy.ToJsonString();
        }

        Assert.Equal(WithoutRequired(plain), WithoutRequired(marked));
    }
}
