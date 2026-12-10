using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/slice-1-hardening.md H8-H10, decision 1: an <see cref="Optional{T}"/> member tells "left out"
/// (keep) from "given as null" (clear) at the contract boundary, and keeps that difference through kernel
/// storage (audit, idempotency fingerprints) and in the generated schema ("nullable, not required").
/// </summary>
public sealed class OptionalMemberTests
{
    private static readonly Guid Customer = new("00000000-0000-4000-8000-0000000c1ea1");

    private static CommandContract Update() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).FindCommand("customer.update")!;

    private static UpdateCustomer Read(JsonObject members)
    {
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = Customer };
        foreach (var (name, value) in members)
        {
            input[name] = value?.DeepClone();
        }

        var result = CommandReader.Read(Update(), JsonSerializer.SerializeToElement(input));
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Message)));
        return Assert.IsType<UpdateCustomer>(result.Command);
    }

    [Fact]
    public void A_member_given_as_null_is_given_with_a_null_value_and_one_left_out_is_null()
    {
        var command = Read(new JsonObject { ["vatNumber"] = null, ["paymentTermsDays"] = null, ["address"] = "Narva mnt 5" });

        Assert.NotNull(command.VatNumber);
        Assert.Null(command.VatNumber.Value);
        Assert.NotNull(command.PaymentTermsDays);
        Assert.Null(command.PaymentTermsDays.Value);
        Assert.Equal("Narva mnt 5", command.Address?.Value);
        Assert.Null(command.RegistrationNumber);
    }

    [Fact]
    public void Kernel_storage_writes_a_given_null_and_leaves_a_left_out_member_out_so_the_command_reads_back_the_same()
    {
        var command = Read(new JsonObject { ["vatNumber"] = null, ["paymentTermsDays"] = 30 });

        var json = JsonNode.Parse(KernelJson.Serialize(command))!.AsObject();
        Assert.True(json.ContainsKey("vatNumber"));
        Assert.Null(json["vatNumber"]);
        Assert.Equal(30, json["paymentTermsDays"]!.GetValue<int>());
        Assert.False(json.ContainsKey("registrationNumber"));
        Assert.False(json.ContainsKey("address"));

        var back = JsonSerializer.Deserialize<UpdateCustomer>(KernelJson.Serialize(command), KernelJson.Options);
        Assert.Equal(command, back);
    }

    [Fact]
    public void Clearing_and_leaving_out_are_different_commands_for_idempotency()
    {
        var id = Guid.NewGuid();
        var clear = new UpdateCustomer(id, Customer, VatNumber: Optional.Clear<string?>());
        var keep = new UpdateCustomer(id, Customer);

        Assert.NotEqual(clear, keep);
        Assert.NotEqual(KernelJson.Canonical(clear), KernelJson.Canonical(keep));
    }

    [Fact]
    public void In_csharp_left_out_or_null_keeps_Of_gives_a_value_and_Clear_clears()
    {
        var command = new UpdateCustomer(Guid.NewGuid(), Customer, PaymentTermsDays: null, VatNumber: Optional.Of("EE100000001"), Address: Optional.Clear<string?>());

        Assert.Null(command.PaymentTermsDays);
        Assert.Null(command.RegistrationNumber);
        Assert.Equal("EE100000001", command.VatNumber?.Value);
        Assert.NotNull(command.Address);
        Assert.Null(command.Address.Value);
    }

    [Fact]
    public void A_wrong_value_type_is_refused_on_the_members_own_path()
    {
        // Minor 2 of the review: the value is read through its own converter, so the error names the member.
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = Customer, ["paymentTermsDays"] = "30" };

        var result = CommandReader.Read(Update(), JsonSerializer.SerializeToElement(input));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("paymentTermsDays", error.Field);
    }

    [Fact]
    public void The_schema_says_nullable_and_not_required_with_the_members_labels()
    {
        var schema = Update().Schema();
        var vat = schema["properties"]!["vatNumber"]!.AsObject();

        Assert.Equal(["string", "null"], vat["type"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal("VAT number", vat["title"]!.GetValue<string>());
        Assert.Equal(["integer", "null"], schema["properties"]!["paymentTermsDays"]!["type"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.DoesNotContain("vatNumber", schema["required"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public void The_schema_marks_optional_members_drops_their_default_and_says_what_null_does()
    {
        // Review M1 and B1: no "default": null (the default is "left out"), x-null-clears for forms, and a
        // description agents read. Name keeps on null, so it carries none of this.
        var schema = Update().Schema();
        var vat = schema["properties"]!["vatNumber"]!.AsObject();
        var terms = schema["properties"]!["paymentTermsDays"]!.AsObject();
        var name = schema["properties"]!["name"]!.AsObject();

        Assert.False(vat.ContainsKey("default"));
        Assert.True(vat["x-null-clears"]!.GetValue<bool>());
        Assert.Contains("null clears it", vat["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("Left empty, the customer gets 14 days.", terms["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(name.ContainsKey("x-null-clears"));
        Assert.True(Update().Fields.Single(f => f.Path == "vatNumber").NullClears);
        Assert.False(Update().Fields.Single(f => f.Path == "name").NullClears);
    }
}
