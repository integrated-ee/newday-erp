using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// ADR 0009 item 7: a JSON null or a left-out member that the command record needs is refused readably -
/// contract.invalid-payload, field = the member path without "$." (with the plan prefix where one applies),
/// rule "required", message "{field} is required." - instead of the serializer's message, which named .NET
/// types ("NewDay.Modules.Sales.SalesLine") and reader positions ("LineNumber"). Other malformed input keeps
/// today's behaviour.
/// </summary>
public sealed class ReaderRequiredValueTests
{
    private static CommandReadResult Read(string command, JsonObject input, string? prefix = null) =>
        CommandReader.Read(ToyHost.ToyContracts().FindCommand(command)!, JsonSerializer.SerializeToElement(input), prefix);

    private static CommandContract Shipped(string command)
    {
        var contract = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).FindCommand(command);
        Assert.NotNull(contract);
        return contract;
    }

    private static void AssertRequired(CommandReadResult result, string field)
    {
        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal(field, error.Field);
        Assert.Equal("required", error.Rule);
        Assert.Equal(field + " is required.", error.Message);
        Assert.DoesNotContain("NewDay.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("LineNumber", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_decimal_member_is_required_on_its_name()
    {
        // [SCENARIO] ADR 0009 item 7: a cleared amount field arrives as JSON null; the caller is told which member
        // is missing in words a person and an agent can act on.
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input["amount"] = null;

        AssertRequired(Read("toy.deposit", input), "amount");
    }

    [Fact]
    public void A_left_out_required_member_is_required_on_its_name()
    {
        // [SCENARIO] ADR 0009 item 7: leaving the member out is the same mistake as sending null.
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input.Remove("amount");

        AssertRequired(Read("toy.deposit", input), "amount");
    }

    [Fact]
    public void A_null_non_nullable_text_member_is_required_on_its_name()
    {
        // [SCENARIO] ADR 0009 item 7: the rule covers every member the record needs, not only numbers - a null
        // account number is just as missing.
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input["accountNo"] = null;

        AssertRequired(Read("toy.deposit", input), "accountNo");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_missing_quantity_in_a_nested_line_is_required_on_the_line_path(bool sendNull)
    {
        // [SCENARIO] ADR 0009 item 7: the web form marks the right row from the field, so the path names the line:
        // "lines[1].quantity is required.".
        var invoice = Payloads.Invoice(Guid.NewGuid(), "A1");
        var line = Assert.IsType<JsonObject>(invoice["lines"]![1]);
        if (sendNull)
        {
            line["quantity"] = null;
        }
        else
        {
            line.Remove("quantity");
        }

        AssertRequired(Read("toy.issue-invoice", invoice), "lines[1].quantity");
    }

    [Fact]
    public void In_a_plan_the_required_field_carries_the_step_prefix()
    {
        // [SCENARIO] ADR 0009 item 7 with the existing prefix rule for MCP and simulate plans: the field is
        // "steps[0].input.lines[0].quantity", and the message names the same path.
        var invoice = Payloads.Invoice(Guid.NewGuid(), "A1");
        Assert.IsType<JsonObject>(invoice["lines"]![0])["quantity"] = null;

        AssertRequired(Read("toy.issue-invoice", invoice, "steps[0].input"), "steps[0].input.lines[0].quantity");
    }

    [Fact]
    public void A_null_quantity_on_a_sales_invoice_line_is_required_without_type_names()
    {
        // [SCENARIO] ADR 0009 item 7, the case that was reported: sales.post-invoice with an empty quantity used to
        // answer "The JSON value could not be converted to NewDay.Modules.Sales.SalesLine. Path: $.lines[0].quantity
        // | LineNumber: 0 | ..."; now it is "lines[0].quantity is required.".
        var input = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = Guid.NewGuid(),
            ["postingDate"] = "2026-11-05",
            ["lines"] = new JsonArray(new JsonObject
            {
                ["description"] = "Consulting",
                ["quantity"] = null,
                ["unitPrice"] = 100.00m,
                ["productGroup"] = "SERVICES",
                ["taxCategory"] = "STANDARD",
            }),
        };

        AssertRequired(CommandReader.Read(Shipped("sales.post-invoice"), JsonSerializer.SerializeToElement(input)), "lines[0].quantity");
    }

    [Fact]
    public void Null_payment_terms_on_customer_create_are_read_as_not_given()
    {
        // [SCENARIO] ADR 0009 items 6-7: paymentTermsDays is optional on customer.create, so JSON null is read (the
        // handler then applies the 14-day default) instead of being refused as a missing value.
        var input = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = Guid.NewGuid(),
            ["name"] = "Acme OÜ",
            ["postingGroup"] = "DOMESTIC",
            ["paymentTermsDays"] = null,
            ["vatTreatment"] = "domestic", // required on create (spec vat-from-item decision 5, 30 Nov)
        };

        var result = CommandReader.Read(Shipped("customer.create"), JsonSerializer.SerializeToElement(input));

        Assert.True(result.Succeeded, "customer.create with null paymentTermsDays must be read; got " + JsonSerializer.Serialize(result.Errors.Select(e => new { e.Code, e.Field, e.Message })));
    }

    [Fact]
    public void A_value_of_the_wrong_type_keeps_todays_refusal_and_is_not_called_required()
    {
        // [SCENARIO] ADR 0009 item 7 changes only missing values: a number sent as a string is still
        // contract.invalid-payload on its field, but it is not "required" - the value is there, just wrong.
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input["amount"] = "5";

        var result = Read("toy.deposit", input);

        var error = Assert.Single(result.Errors);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("amount", error.Field);
        Assert.NotEqual("required", error.Rule);
    }

    [Theory]
    [InlineData("nmae")]
    [InlineData("Amount")]
    public void An_unknown_or_wrongly_cased_member_sent_as_null_is_not_called_required(string member)
    {
        // [SCENARIO] Review finding: an agent with a stale schema that sends "oldField": null (or a wrongly cased
        // "Amount": null) must hear that the member is unknown, not be told to supply it. The contract options
        // match member names exactly, so "Amount" is not "amount".
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input[member] = null;

        var error = Assert.Single(Read("toy.deposit", input).Errors);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.NotEqual("required", error.Rule);
        Assert.DoesNotContain("is required", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_optional_member_is_still_read()
    {
        // [SCENARIO] Only members the record needs are required; a nullable optional member may be null.
        var input = Payloads.Deposit(Guid.NewGuid(), "A1", 5m);
        input["note"] = null;

        Assert.True(Read("toy.deposit", input).Succeeded);
    }
}
