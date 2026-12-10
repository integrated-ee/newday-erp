using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Givens of <c>docs/specs/documents-as-posted.md</c> (#262): "the company moves" (profile version 2), "STANDARD is
/// renamed", "the EU-SERVICES note changes", and helpers to find the posting's issue snapshot and to check which
/// seller a rendered document prints.
/// </summary>
public static class AsPostedTestData
{
    public const string MovedAddress = "Pärnu mnt 22, 10141 Tallinn";

    public const string MovedVatNo = "EE777777777";

    public const string MovedEmail = "billing@moved.example";

    public const string MovedPhone = "+372 611 1111";

    public const string MovedWebsite = "moved.example";

    /// <summary>A valid foreign IBAN (mod-97), as in spec D8.</summary>
    public const string MovedIban = "GB82WEST12345698765432";

    public const string Email = "arved@demo.ee";

    public const string Phone = "+372 600 0000";

    public const string Website = "demo.ee";

    /// <summary>STANDARD's name in the Estonian pack.</summary>
    public const string StandardName = "Standardmäär";

    public const string RenamedStandard = "Tavamäär (uus)";

    /// <summary>EU-SERVICES's invoice note in the Estonian pack.</summary>
    public const string EuServicesNote = "pöördmaksustamine";

    public const string MovedEuServicesNote = "Reverse charge (moved)";

    /// <summary>
    /// "The company moves": every printed field of the seller changes (finance company details version 2 after
    /// <see cref="DocumentsTestData.Seller"/>; spec seller-master-data D2). Bank account WEST exists from
    /// <see cref="DocumentsTestData.SellerSetup"/>.
    /// </summary>
    public static SetCompanyDetails CompanyMoves() =>
        new(Id(), CompanyName, CompanyRegNo, MovedVatNo, new PostalAddress("Pärnu mnt 22", PostalCode: "10141", City: "Tallinn"), MovedEmail, MovedPhone, MovedWebsite, [MovedIban]);

    /// <summary>"STANDARD is renamed".</summary>
    public static UpdateTaxCategory RenameStandard() => new(Id(), EstonianTaxCategories.Standard, Name: RenamedStandard);

    /// <summary>"The EU-SERVICES note changes".</summary>
    public static UpdateTaxCategory ChangeEuServicesNote() => new(Id(), EstonianTaxCategories.EuServices, InvoiceNote: MovedEuServicesNote);

    /// <summary>The stream of a document's issue snapshot: <c>documents.issued/{company}:{type}:{no}</c>.</summary>
    public static StreamId IssuedStream(string documentType, string documentNo) =>
        StreamId.For("documents.issued", DocumentStreams.Document(Company, documentType, documentNo).Key);

    /// <summary>The seller of profile version 1 (<see cref="Profile"/>).</summary>
    public static SellerSnapshot Seller1(long companyVersion) =>
        new(CompanyName, CompanyRegNo, CompanyVatNo, CompanyAddress, Email, Phone, Website, [new SellerBankAccount(Iban, "LHV Pank", "LHVBEE22")], companyVersion, 1);

    /// <summary>The seller after <see cref="CompanyMoves"/> on profile version 1.</summary>
    public static SellerSnapshot Seller2(long companyVersion) =>
        new(CompanyName, CompanyRegNo, MovedVatNo, MovedAddress, MovedEmail, MovedPhone, MovedWebsite, [new SellerBankAccount(MovedIban, "Westbank", "WESTGB22")], companyVersion, 2);

    public static long CompanyVersion(InMemoryKernel kernel) => kernel.State<CompanyState>(FinanceStreams.Company(Company))!.Version;

    public static long CategoryVersion(InMemoryKernel kernel, string code) => kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, code))!.Version;

    /// <summary>The one issue snapshot of a document in a result, with its stream.</summary>
    public static (StreamId Stream, DocumentIssued Issued) IssuedIn(ExecutionResult result, string documentType, string documentNo)
    {
        var emitted = Assert.Single(result.Events, e => e.Event is DocumentIssued d && d.DocumentType == documentType && d.DocumentNo == documentNo);
        return (emitted.Stream, (DocumentIssued)emitted.Event);
    }

    /// <summary>The one issue snapshot of a document in the kernel's log.</summary>
    public static DocumentIssued IssuedOf(InMemoryKernel kernel, string documentType, string documentNo) =>
        (DocumentIssued)Assert.Single(kernel.Log, e => e.Event is DocumentIssued d && d.DocumentType == documentType && d.DocumentNo == documentNo).Event;

    /// <summary>The HTML the renderer got for a rendered outcome (matched by its content hash).</summary>
    public static string HtmlOf(WorkerRig rig, RenderOutcome outcome)
    {
        Assert.True(outcome.Kind == RenderOutcomeKind.Rendered, $"{outcome.DocumentType} {outcome.DocumentNo} must render, but was {outcome.Kind}: {Json(outcome.Failure)}");
        return rig.Pdf.Calls.First(c => HtmlHash(c) == outcome.Rendered!.HtmlSha256).Html;
    }

    /// <summary>The visible text of the latest rendered version of a document among <paramref name="outcomes"/>.</summary>
    public static string TextOf(WorkerRig rig, IEnumerable<RenderOutcome> outcomes, string documentType, string documentNo) =>
        Text(HtmlOf(rig, outcomes.Last(o => o.DocumentType == documentType && o.DocumentNo == documentNo && o.Kind == RenderOutcomeKind.Rendered)));

    /// <summary>The text prints profile version 1's seller and STANDARD's pack name, and nothing of the moved company or the new name.</summary>
    public static void AssertPrintsTheSellerAsPosted(string text)
    {
        Assert.Contains(CompanyAddress, text, StringComparison.Ordinal);
        Assert.Contains(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.Contains(Iban, text, StringComparison.Ordinal);
        Assert.Contains(Email, text, StringComparison.Ordinal);
        Assert.Contains(StandardName, text, StringComparison.Ordinal);
        AssertPrintsNothingOfTheMove(text);
    }

    /// <summary>
    /// As <see cref="AssertPrintsTheSellerAsPosted"/> for a credit memo: credit memos print no payment block, so no
    /// bank account (the approved golden <c>system.sales-credit-memo.en.html</c> has none).
    /// </summary>
    public static void AssertCreditMemoPrintsTheSellerAsPosted(string text)
    {
        Assert.Contains(CompanyAddress, text, StringComparison.Ordinal);
        Assert.Contains(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.Contains(Email, text, StringComparison.Ordinal);
        Assert.Contains(StandardName, text, StringComparison.Ordinal);
        AssertPrintsNothingOfTheMove(text);
    }

    /// <summary>As <see cref="AssertPrintsTheMovedSeller"/> for a credit memo (no bank account printed).</summary>
    public static void AssertCreditMemoPrintsTheMovedSeller(string text)
    {
        Assert.Contains(MovedAddress, text, StringComparison.Ordinal);
        Assert.Contains(MovedVatNo, text, StringComparison.Ordinal);
        Assert.Contains(MovedEmail, text, StringComparison.Ordinal);
        Assert.Contains(RenamedStandard, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyAddress, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Email, text, StringComparison.Ordinal);
        Assert.DoesNotContain(StandardName, text, StringComparison.Ordinal);
    }

    /// <summary>Nothing of "the company moves" or "STANDARD is renamed".</summary>
    public static void AssertPrintsNothingOfTheMove(string text)
    {
        Assert.DoesNotContain(MovedAddress, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Pärnu mnt 22", text, StringComparison.Ordinal);
        Assert.DoesNotContain(MovedVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(MovedIban, text, StringComparison.Ordinal);
        Assert.DoesNotContain(MovedWebsite, text, StringComparison.Ordinal);
        Assert.DoesNotContain(RenamedStandard, text, StringComparison.Ordinal);
    }

    /// <summary>The text prints the moved company and the new STANDARD name, and none of profile version 1's address, VAT number or IBAN.</summary>
    public static void AssertPrintsTheMovedSeller(string text)
    {
        Assert.Contains(MovedAddress, text, StringComparison.Ordinal);
        Assert.Contains(MovedVatNo, text, StringComparison.Ordinal);
        Assert.Contains(MovedIban, text, StringComparison.Ordinal);
        Assert.Contains(RenamedStandard, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyAddress, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, text, StringComparison.Ordinal);
        Assert.DoesNotContain(StandardName, text, StringComparison.Ordinal);
    }
}
