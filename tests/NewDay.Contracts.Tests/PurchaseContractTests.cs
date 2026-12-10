using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec purchases P51 and P53: the shipped distribution's contracts carry the vendor and purchase commands, generated
/// from the C# records (design rule 5), as JSON Schemas, MCP tools with provider-safe schemas, and UI metadata with
/// English and Estonian labels; the checked-in <c>contracts/</c> files are what CI compares
/// (<see cref="ContractDriftTests"/>).
/// </summary>
public sealed class PurchaseContractTests
{
    private static readonly string[] Commands =
    [
        "vendor.create",
        "vendor.update",
        "vendor.restore-version",
        "vendor.request-bank-account-change",
        "vendor.confirm-bank-account-change",
        "vendor.reject-bank-account-change",
        "vendor.propose-vat-treatment", // vat-treatment-person-only T71
        "vendor.accept-vat-treatment",
        "vendor.reject-vat-treatment",
        "purchase.post-invoice",
        "purchase.post-credit-memo",
        "purchase.post-standalone-credit-memo", // standalone-credit-memos SCM60 (#405)
        "purchase.reverse-credit-memo",
        "posting.create-vendor-group",
        "posting.update-vendor-group",
    ];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Theory]
    [InlineData("vendor.create", "vendor_create")]
    [InlineData("vendor.confirm-bank-account-change", "vendor_confirm_bank_account_change")]
    [InlineData("purchase.post-invoice", "purchase_post_invoice")]
    [InlineData("purchase.post-credit-memo", "purchase_post_credit_memo")]
    [InlineData("posting.create-vendor-group", "posting_create_vendor_group")]
    public void P51_the_distribution_ships_each_purchase_command_as_an_MCP_tool(string contract, string tool)
    {
        var command = Shipped().FindCommand(contract);

        Assert.NotNull(command);
        Assert.Equal(tool, command.ToolName);
        Assert.Equal(contract, Shipped().FindCommand(tool)?.Name);
    }

    [Fact]
    public void P51_every_purchase_tool_schema_is_provider_safe()
    {
        var contracts = Shipped();

        foreach (var name in Commands)
        {
            var command = contracts.FindCommand(name);
            Assert.True(command is not null, $"The distribution must ship {name}.");
            ProviderSchema.AssertSafe(command!.ToolInputSchema(), command.ToolName);
        }
    }

    [Fact]
    public void P53_the_purchase_invoice_tool_has_the_fields_an_agent_fills_and_requires_the_vendors_invoice_number_and_date()
    {
        // [SCENARIO] P53: Claude simulates a purchase invoice from the tool's schema alone; the vendor's own number and
        // date are required, the lines carry account and tax category.
        var schema = Shipped().FindCommand("purchase.post-invoice")!.ToolInputSchema();

        Assert.Equal(
            new[] { "commandId", "currency", "documentDate", "dueDate", "inboundEInvoiceId", "lines", "postingDate", "supplyDate", "vendorId", "vendorInvoiceNo" },
            Keys(schema["properties"]));
        Assert.Equal(
            new[] { "commandId", "documentDate", "lines", "postingDate", "vendorId", "vendorInvoiceNo" },
            Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        var line = Obj(Obj(Obj(Obj(schema["properties"])["lines"])["items"])["properties"]);
        // Changed for spec vat-from-item T29: purchase lines may name a product posting group (decision 4).
        // Changed for spec orders OR201 (#139): lines may name a receipt line, and then leave the account out.
        // Changed for spec orders O3 S3 (#139): the line type, shared with the standalone credit memo, gains the return line
        // reference (refused on an invoice line).
        // Changed for spec manufacturing M3 (#516), O-M2, MF192 and erratum E31: a line may be a landed-cost charge on a
        // receipt line (chargeReceiptNo, chargeReceiptLineNo).
        Assert.Equal(new[] { "account", "chargeReceiptLineNo", "chargeReceiptNo", "description", "dimensions", "productGroup", "quantity", "receiptLineNo", "receiptNo", "returnLineNo", "returnShipmentNo", "taxCategory", "unitPrice" }, line.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void P51_the_vendor_create_tool_takes_bank_accounts_as_iban_and_bic()
    {
        var schema = Shipped().FindCommand("vendor.create")!.ToolInputSchema();

        var account = Obj(Obj(Obj(Obj(schema["properties"])["bankAccounts"])["items"])["properties"]);
        Assert.Equal(new[] { "bic", "iban" }, account.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("bankAccounts", Strings(schema["required"]));
    }

    [Fact]
    public void P51_the_confirmation_requires_the_version_the_person_looked_at()
    {
        // [SCENARIO] P17: without expectedVersion a confirmation could ride on a change swapped in afterwards.
        var schema = Shipped().FindCommand("vendor.confirm-bank-account-change")!.ToolInputSchema();

        Assert.Equal(new[] { "commandId", "expectedVersion", "vendorId" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void P18_a_bank_account_request_without_its_list_is_refused_on_bankAccounts(bool sendNull)
    {
        // [SCENARIO] Review of PR #223: the list is required (an empty list removes every account); a null or a
        // left-out list never reaches the handler as "no accounts".
        var input = new System.Text.Json.Nodes.JsonObject { ["commandId"] = Guid.NewGuid(), ["vendorId"] = Guid.NewGuid() };
        if (sendNull)
        {
            input["bankAccounts"] = null;
        }

        var result = CommandReader.Read(Shipped().FindCommand("vendor.request-bank-account-change")!, System.Text.Json.JsonSerializer.SerializeToElement(input));

        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "bankAccounts", "required"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public void P51_the_ui_metadata_labels_every_purchase_command_in_english_and_estonian()
    {
        var metadata = Shipped().ToUiMetadata();
        var commands = Arr(metadata["commands"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);

        foreach (var name in Commands)
        {
            Assert.True(commands.ContainsKey(name), $"UI metadata must list {name}.");
            var labels = Obj(commands[name]["labels"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])), $"{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])), $"{name} needs an Estonian label.");
        }

        Assert.Equal("Post purchase invoice", Str(Obj(commands["purchase.post-invoice"]["labels"])["en"]));
        Assert.Equal("Kinnita ostuarve", Str(Obj(commands["purchase.post-invoice"]["labels"])["et"]));
    }

    [Fact]
    public void P51_the_posted_purchase_events_are_in_the_contracts()
    {
        var metadata = Shipped().ToUiMetadata();
        var events = Arr(metadata["events"]).Select(e => Str(Obj(e)["name"])).ToArray();

        Assert.Contains("purchase.invoice-posted", events);
        Assert.Contains("purchase.credit-memo-posted", events);
        Assert.Contains("purchase.invoice-credited", events);
        Assert.Contains("posting.vendor-group-created", events);
    }
}
