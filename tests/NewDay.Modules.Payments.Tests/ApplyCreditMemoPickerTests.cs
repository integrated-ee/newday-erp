using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/ui-polish.md U39a–U39c (#267): the <c>settlement.apply-credit-memo</c> form scopes its *Applies to* picker
/// to the credit memo's party (<c>partyOf</c> = <c>$creditMemoNo</c>), as the payment and settlement forms do (U36).
/// Before, the command had no designed view and the picker offered every party's open items.
/// </summary>
public sealed class ApplyCreditMemoPickerTests
{
    private const string ApplyCreditMemoView = "settlement.apply-credit-memo";

    private static readonly DateOnly Nov22 = new(2026, 11, 22);

    private static LookupDefinition OpenItemLookup(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PaymentReadNames.OpenItem);

    private static async Task<string[]> PartyOfAsync(InMemoryKernel kernel, string documentNo, string text = "")
    {
        var options = await OpenItemLookup(kernel).SearchAsync(
            OpenItemReads.Scope(kernel, kernel),
            new LookupRequest(text, LookupDefinition.MaxLimit, new Dictionary<string, string> { ["partyOf"] = documentNo }),
            Ct);
        return [.. options.Select(o => o.Id)];
    }

    /// <summary>
    /// U39b: U31's world (A = CustomerC: SI-1, SI-2, PR-1 open, SI-4 credited by SC-1; B = CustomerD: SI-3; V: PI-1) plus A's standalone credit
    /// memo SC-2 of 124.00 (one EXEMPT SERVICES line), open and applied to nothing.
    /// </summary>
    private static InMemoryKernel U39Kernel() =>
        NewKernel(
            NewCustomer(),
            NewCustomer(CustomerD, CustomerDName),
            NewVendor(),
            V1Invoice(),
            Invoice124(),
            Invoice124(CustomerD),
            Invoice124(),
            CreditMemo("SI-4", Nov5),
            Receive(50m),
            PurchaseInvoice("PI-1", 100m),
            new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov20, "2025-0142", [new SalesLine("Discount", 1m, 124.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)]));

    // ---- U39a the shipped form -----------------------------------------------------------------------------------

    private static JsonElement ShippedView(string id)
    {
        var views = NewKernel().Catalog.Views.Select(v => JsonElement.Parse(v)).Where(v => v.GetProperty("id").GetString() == id).ToArray();
        Assert.True(views.Length == 1, $"The payments module must ship exactly one view '{id}'; found {views.Length}.");
        return views[0];
    }

    [Fact]
    public void U39a_the_apply_credit_memo_form_scopes_applies_to_to_the_credit_memos_party_and_nothing_else()
    {
        // [SCENARIO] U39a: without it the form is generated and its picker is company-wide (another party's invoices).
        var view = ShippedView(ApplyCreditMemoView);

        var lookupFilter = view.GetProperty("fieldHints").GetProperty("applications[].documentNo").GetProperty("lookupFilter");

        Assert.Equal(["partyOf"], lookupFilter.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("$creditMemoNo", lookupFilter.GetProperty("partyOf").GetString());
    }

    [Fact]
    public void U39a_the_apply_credit_memo_form_is_a_form_of_the_command_with_header_and_applies_to_sections()
    {
        var view = ShippedView(ApplyCreditMemoView);

        Assert.Equal("form", view.GetProperty("kind").GetString());
        Assert.Equal("settlement.apply-credit-memo", view.GetProperty("command").GetString());
        Assert.Equal("journal-lines", view.GetProperty("preview").GetString());
        Assert.Equal(("Apply credit memo", "Seo kreeditarve"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));

        var sections = view.GetProperty("sections").EnumerateArray().ToArray();
        string[] Fields(JsonElement section) => [.. section.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];
        Assert.Equal(2, sections.Length);
        Assert.Equal(["creditMemoNo", "postingDate"], Fields(sections[0]));
        Assert.Equal(["applications"], Fields(sections[1]));
        Assert.Equal(("Applies to", "Seotud dokumendid"), (sections[1].GetProperty("title").GetProperty("en").GetString(), sections[1].GetProperty("title").GetProperty("et").GetString()));
    }

    [Fact]
    public void U39a_every_form_of_a_command_that_applies_to_open_items_scopes_its_picker()
    {
        // [SCENARIO] U39a and U39e with U36: every shipped command whose applications[].documentNo picks an open item has
        // a designed form that names a party filter for that picker; without one its generated form offers every
        // party's open items. The set is read from the whole distribution's contract, so a new command is guarded too.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var metadata = ContractSet.Generate(catalog).ToUiMetadata();
        var applying = metadata["commands"]!.AsArray()
            .Select(c => c!.AsObject())
            .Where(c => c["fields"]!.AsArray().Any(f =>
                (string?)f!["path"] == "applications[].documentNo" && (string?)f["reference"] == PaymentReadNames.OpenItem))
            .Select(c => (string)c["name"]!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("settlement.apply-credit-memo", applying);
        Assert.Contains("bank-entry.propose", applying);

        var forms = catalog.Views
            .Select(v => JsonElement.Parse(v))
            .Where(v => v.GetProperty("kind").GetString() == "form" && v.TryGetProperty("command", out var c) && applying.Contains(c.GetString()!))
            .ToArray();

        Assert.Equal(applying.Order(StringComparer.Ordinal), forms.Select(f => f.GetProperty("command").GetString()!).Distinct().Order(StringComparer.Ordinal));
        foreach (var form in forms)
        {
            var id = form.GetProperty("id").GetString();
            Assert.True(
                form.TryGetProperty("fieldHints", out var hints)
                && hints.TryGetProperty("applications[].documentNo", out var hint)
                && hint.TryGetProperty("lookupFilter", out var filter)
                && filter.EnumerateObject().Any(),
                $"The form '{id}' must scope its Applies to picker with a lookupFilter.");
        }
    }

    [Fact]
    public void U39e_the_propose_match_form_scopes_applies_to_to_the_proposed_party()
    {
        // [SCENARIO] U39e: bank-entry.propose names its party in partyId; before, it had no designed view and its
        // Applies to picker was company-wide.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var view = Assert.Single(catalog.Views.Select(v => JsonElement.Parse(v)), v => v.GetProperty("id").GetString() == "bank-entry.propose");

        Assert.Equal("form", view.GetProperty("kind").GetString());
        Assert.Equal("bank-entry.propose", view.GetProperty("command").GetString());
        Assert.Equal(("Propose match", "Tee sobitamise ettepanek"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        var filter = view.GetProperty("fieldHints").GetProperty("applications[].documentNo").GetProperty("lookupFilter");
        Assert.Equal(["partyId"], filter.EnumerateObject().Select(p => p.Name));
        Assert.Equal("$partyId", filter.GetProperty("partyId").GetString());
        var sections = view.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(["header", "applications"], sections.Select(x => x.GetProperty("id").GetString()));
        Assert.Equal(["applications"], sections[1].GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()));
    }

    // ---- U39b the picker of SC-2 ------------------------------------------------------------------------------------

    [Fact]
    public async Task U39b_partyOf_a_standalone_credit_memo_offers_its_partys_other_open_items_only()
    {
        // [SCENARIO] U39b: the Apply credit memo form with SC-2 (A's): A's open items except SC-2; never B's SI-3, never
        // V's PI-1, never SI-4's closed credit memo SC-1.
        var kernel = U39Kernel();
        Assert.Equal(-124.00m, Item(kernel, "SC-2").Remaining);

        Assert.Equal(["PR-1", "SI-1", "SI-2"], await PartyOfAsync(kernel, "SC-2"));
        Assert.Equal(["SI-1", "SI-2"], await PartyOfAsync(kernel, "SC-2", "si"));
        Assert.Empty(await PartyOfAsync(kernel, "SC-2", "sc"));
    }

    [Fact]
    public async Task U39b_after_applications_the_picker_offers_only_what_is_still_open()
    {
        // [SCENARIO] U39b (U31's "open items only"): SC-2 takes 124.00 of SI-1's 434.00, so SI-1 stays open and offered;
        // SI-2 credited in full by another standalone credit memo SC-3 is no longer offered.
        var kernel = U39Kernel();
        Run(kernel, new ApplyCreditMemo(Id(), "SC-2", Nov22, [Apply("SI-1")]));
        Run(kernel, new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov20, "2025-0143", [new SalesLine("Discount", 1m, 124.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)]));
        Run(kernel, new ApplyCreditMemo(Id(), "SC-3", Nov22, [Apply("SI-2")]));

        Assert.Equal(["PR-1", "SI-1"], await PartyOfAsync(kernel, "SC-2"));
    }

    // ---- U39c what the picker leaves out, the command refuses --------------------------------------------------------

    [Theory]
    [InlineData("SI-1", null)]
    [InlineData("SI-2", null)]
    [InlineData("SI-3", "settlement.party-mismatch")]
    [InlineData("PI-1", "settlement.party-mismatch")]
    public async Task U39c_the_command_takes_the_offered_invoices_and_refuses_the_other_parties_items(string documentNo, string? refusal)
    {
        var kernel = U39Kernel();
        var offered = await PartyOfAsync(kernel, "SC-2");

        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ApplyCreditMemo(Id(), "SC-2", Nov22, [Apply(documentNo)])));

        if (refusal is null)
        {
            Assert.Contains(documentNo, offered);
            Assert.True(result.Succeeded, $"SC-2 → {documentNo} must settle: {Json(result.Errors)}");
        }
        else
        {
            Assert.DoesNotContain(documentNo, offered);
            var error = Assert.Single(result.Errors);
            Assert.Equal((refusal, "applications[0].documentNo"), (error.Code, error.Field));
        }
    }
}
