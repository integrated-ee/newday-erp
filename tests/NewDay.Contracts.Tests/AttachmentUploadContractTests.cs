using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/file-upload.md (#371) on what the server ships: the purchase invoice form takes source documents
/// (FU17), purchase documents and vendors show attachments (FU15), and the new refusals have texts in both languages in
/// the generated UI metadata the web reads (the spec's table of error codes).
/// </summary>
public sealed class AttachmentUploadContractTests
{
    private static readonly Lazy<JsonObject> Metadata = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    private static IReadOnlyList<JsonElement> ShippedViews() =>
        [.. ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views.Select(v => JsonElement.Parse(v))];

    [Fact]
    public void FU17_the_shipped_purchase_invoice_form_takes_source_documents()
    {
        var view = ShippedViews().Single(v => v.GetProperty("id").GetString() == "purchase.invoice");

        Assert.Equal("form", view.GetProperty("kind").GetString());
        Assert.True(view.TryGetProperty("attachments", out var attachments), "purchase.invoice must say \"attachments\": true");
        Assert.Equal(JsonValueKind.True, attachments.ValueKind);
    }

    [Fact]
    public void FU17_only_form_views_say_attachments_and_always_as_a_boolean()
    {
        foreach (var view in ShippedViews())
        {
            if (!view.TryGetProperty("attachments", out var attachments))
            {
                continue;
            }

            var id = view.GetProperty("id").GetString();
            Assert.True(view.GetProperty("kind").GetString() == "form", $"{id}: only a form view may take attachments (the web refuses it otherwise)");
            Assert.True(attachments.ValueKind is JsonValueKind.True or JsonValueKind.False, $"{id}: attachments must be a boolean");
        }
    }

    [Theory]
    [InlineData("vendor")]
    [InlineData("purchase-invoice")]
    [InlineData("purchase-credit-memo")]
    [InlineData("general-journal")] // the #363 follow-up, added when #363 and #371 were integrated
    public void FU15_the_generated_metadata_shows_attachments_on_purchase_documents_and_vendors(string entity)
    {
        // contracts/ui-metadata.json is what GET /contracts serves (ContractDriftTests keeps them equal).
        var record = Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(Metadata.Value["records"]).Single(r => (string?)r!["entity"] == entity));

        Assert.True((bool?)record["attachments"], $"{entity} must declare attachments");
        Assert.Null(record["document"]);
    }

    [Theory]
    [InlineData("attachment.too-large", "The file is larger than 50 MB.", "Fail on suurem kui 50 MB.")]
    [InlineData("attachment.type-not-allowed", "This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV.", "Sellist faili ei saa lisada. Lisa PDF, pilt (PNG, JPEG või TIFF), XML või CSV.")]
    [InlineData("attachment.empty", "The file is empty.", "Fail on tühi.")]
    [InlineData("attachment.no-file", "Choose a file to upload.", "Vali üleslaaditav fail.")]
    [InlineData("attachment.media-type-not-allowed", "Files of this media type cannot be attached.", "Selle meediatüübiga faile ei saa lisada.")]
    public void New_refusals_have_their_texts_in_english_and_estonian(string code, string en, string et)
    {
        var errors = Assert.IsType<JsonObject>(Metadata.Value["messages"]!["errors"]);
        var entry = Assert.IsType<JsonObject>(errors[code], exactMatch: false);

        Assert.Equal(en, (string?)entry["message"]?["en"]);
        Assert.Equal(et, (string?)entry["message"]?["et"]);
    }
}
