using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The reader accepts exactly what the schema allows where the test author flagged a possible gap:
/// decimals beyond their declared <c>[Scale]</c> (the schema's multipleOf) and enums sent as integers.
/// Added by the implementer after the test-author's open questions 1 and 2.
/// </summary>
public sealed class ReaderStrictnessTests
{
    private static CommandReadResult Read(string command, JsonObject input) =>
        CommandReader.Read(ToyHost.ToyContracts().FindCommand(command)!, JsonSerializer.SerializeToElement(input));

    [Fact]
    public void An_amount_with_more_decimals_than_its_scale_is_refused_with_its_field()
    {
        var result = Read("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A1", 12.345m));

        var error = Assert.Single(result.Errors);
        Assert.Null(result.Command);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("amount", error.Field);
        Assert.Equal("scale", error.Rule);
    }

    [Fact]
    public void An_amount_at_its_scale_or_with_trailing_zeros_is_read()
    {
        Assert.True(Read("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A1", 12.34m)).Succeeded);
        Assert.True(Read("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A1", 12.3400m)).Succeeded);
    }

    [Fact]
    public void A_nested_quantity_beyond_its_scale_is_refused_with_the_item_path_and_prefix()
    {
        var invoice = Payloads.Invoice(Guid.NewGuid(), "A1");
        invoice["lines"]![1]!["quantity"] = 1.2345m;

        var result = CommandReader.Read(
            ToyHost.ToyContracts().FindCommand("toy.issue-invoice")!, JsonSerializer.SerializeToElement(invoice), "steps[0].input");

        var error = Assert.Single(result.Errors);
        Assert.Equal("steps[0].input.lines[1].quantity", error.Field);
        Assert.Equal("scale", error.Rule);
    }

    [Fact]
    public void An_enum_sent_as_its_integer_value_is_refused()
    {
        var input = Payloads.OpenAccount(Guid.NewGuid(), "A1", "Alice");
        input["kind"] = 1;

        var result = Read("toy.open-account", input);

        Assert.Equal(ContractErrorCodes.InvalidPayload, Assert.Single(result.Errors).Code);
        Assert.Null(result.Command);
    }
}
