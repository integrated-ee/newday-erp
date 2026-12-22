using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Review of #876 (docs/specs/sales-invoice-drafts.md, <i>Reads</i>): the invoice draft's record names its quote as a
/// reference to the quote record, as <c>sales.post-invoice</c> does, so the record page links the quote and a reader of the
/// metadata knows what the id is.
/// </summary>
public sealed class InvoiceDraftQuoteReferenceTests
{
    [Fact]
    public void The_draft_records_quote_is_a_reference_to_the_same_record_as_the_invoices()
    {
        var ui = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor)
            .ToUiMetadata();
        var record = Arr(ui["records"]).Select(Obj).Single(r => Str(r["entity"]) == "sales-invoice-draft");
        var quote = Arr(record["fields"]).Select(Obj).Single(f => Str(f["name"]) == "quoteId");
        var post = Arr(ui["commands"]).Select(Obj).Single(c => Str(c["name"]) == "sales.post-invoice");
        var posted = Arr(post["fields"]).Select(Obj).Single(f => Str(f["path"]) == "quoteId");

        Assert.Equal("reference", Str(quote["type"]));
        Assert.Equal("sales-quote", Str(posted["reference"]));
        Assert.Equal(Str(posted["reference"]), Str(Obj(quote["reference"])["entity"]));
    }
}
