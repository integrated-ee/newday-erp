using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md SM21 and SM60: the company details commands are generated contracts
/// with English and Estonian labels, the document profile command has only the default language, and the
/// <c>documents.document-issued</c> snapshot keeps exactly its shape, with the logo of #503 (design rule 5: generated from the C# records).
/// </summary>
public sealed class SellerMasterDataContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void SM60_company_set_details_has_the_seller_fields_labelled_in_both_languages()
    {
        // [SCENARIO] SM60
        var command = Shipped().FindCommand("company.set-details");

        Assert.NotNull(command);
        Assert.False(command!.Internal);
        Assert.Equal("finance", command.Module);
        var schema = command.ToolInputSchema();
        Assert.Equal(
            new[] { "address", "bankAccounts", "commandId", "email", "expectedVersion", "legalName", "phone", "registrationNumber", "vatNumber", "website" },
            Keys(schema["properties"]));
        Assert.Contains("legalName", Strings(schema["required"]));
        Assert.DoesNotContain("vatNumber", Strings(schema["required"]));
        Assert.DoesNotContain("bankAccounts", Strings(schema["required"]));

        var fields = command.Fields.ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (var path in new[] { "legalName", "registrationNumber", "vatNumber", "address", "address.street", "address.street2", "address.postalCode", "address.city", "address.region", "email", "phone", "website", "bankAccounts", "expectedVersion" })
        {
            Assert.True(fields.ContainsKey(path), $"company.set-details must have field {path}.");
            Assert.False(string.IsNullOrWhiteSpace(fields[path].Labels.GetValueOrDefault("en")), $"{path} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(fields[path].Labels.GetValueOrDefault("et")), $"{path} needs an Estonian label.");
        }

        Assert.True(fields["legalName"].Required);
        Assert.True(fields["address.street"].Required);
        Assert.False(fields["address.city"].Required);
        Assert.Equal("array", fields["bankAccounts"].Kind);
    }

    [Fact]
    public void SM60_company_restore_details_version_takes_a_version()
    {
        // [SCENARIO] SM60 / SM6
        var command = Shipped().FindCommand("company.restore-details-version");

        Assert.NotNull(command);
        Assert.Equal(new[] { "commandId", "version" }, Keys(command!.ToolInputSchema()["properties"]));
        Assert.Contains("version", Strings(command.ToolInputSchema()["required"]));
    }

    [Fact]
    public void SM60_the_document_profile_command_has_only_the_default_language()
    {
        // [SCENARIO] SM60 / SM23
        var command = Shipped().FindCommand("documents.set-company-profile")!;

        Assert.Equal(new[] { "commandId", "defaultLanguage" }, Keys(command.ToolInputSchema()["properties"]));
    }

    [Fact]
    public void SM21_the_issue_snapshot_event_keeps_its_shape()
    {
        // [SCENARIO] SM21: the same members, the address one string, the bank account three members.
        var schema = Obj(Obj(Arr(Shipped().ToUiMetadata()["events"]).Select(Obj).Single(e => Str(e["name"]) == "documents.document-issued"))["schema"]);
        var seller = Obj(Obj(schema["properties"])["seller"]);

        Assert.Equal(new[] { "documentNo", "documentType", "logo", "seller", "taxCategories" }, Keys(schema["properties"]));
        Assert.Equal(
            new[] { "address", "bankAccounts", "companyVersion", "email", "name", "phone", "profileVersion", "registrationNumber", "vatNumber", "website" },
            Keys(seller["properties"]));
        Assert.Contains("string", Types(Obj(Obj(seller["properties"])["address"])["type"]));
        Assert.DoesNotContain("object", Types(Obj(Obj(seller["properties"])["address"])["type"]));
        var account = Obj(Obj(Obj(seller["properties"])["bankAccounts"])["items"]);
        Assert.Equal(new[] { "bankName", "bic", "iban" }, Keys(account["properties"]));
    }
}
