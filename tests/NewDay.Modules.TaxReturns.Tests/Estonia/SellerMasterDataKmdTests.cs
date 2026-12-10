using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia;

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md §5 (SM40–SM42, decision 10): a VAT return names the filer from the
/// finance company details (legal name and registration number), not from the company as it was created.
/// </summary>
public sealed class SellerMasterDataKmdTests
{
    private static string Golden(string name) =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "kmd", name), new System.Text.UTF8Encoding(false));

    private static SetCompanyDetails Details(string? registrationNumber, string legalName = "Demo Osaühing") =>
        new(Id(), legalName, registrationNumber, "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"));

    [Fact]
    public void SM40_the_KMD_file_and_the_filed_event_name_the_details_registration_number_and_legal_name()
    {
        // [SCENARIO] SM40: the company was created with 12345678; its details say 87654321. The file is the golden
        // November file with only the taxpayer code changed.
        var kernel = NewKernel(TaxReturnTestData.Modules(), NovemberDocuments());
        Run(kernel, Details("87654321"), TestContexts.SignedInNow);

        var filed = Filed(Run(kernel, File(Kmd, November)));

        Assert.Equal("KMD-87654321-2026-11.xml", filed.File.FileName);
        Assert.Equal("87654321", XDocument.Parse(filed.File.Content).Root!.Element("taxPayerRegCode")!.Value);
        Assert.Equal(
            Golden("kmd-2026-11.xml").Replace("<taxPayerRegCode>12345678</taxPayerRegCode>", "<taxPayerRegCode>87654321</taxPayerRegCode>", StringComparison.Ordinal),
            filed.File.Content);
        Assert.Equal(new TaxReturnFiler("Demo Osaühing", "87654321", "EE", "EUR"), filed.Filer);
    }

    [Fact]
    public void SM41_a_company_created_without_a_registration_number_can_file_once_its_details_have_one()
    {
        // [SCENARIO] SM41 (amends K51): the refusal now suggests company.set-details; after it the return files.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TaxReturnTestData.Modules()));
        Run(kernel, NewCompany(registrationNo: null));
        Run(kernel, ApplyPack());

        var refused = Try(kernel, File(Kmd, November));
        Run(kernel, Details("12345678", "Demo OÜ"), TestContexts.SignedInNow);
        var filed = Filed(Run(kernel, File(Kmd, November)));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((EstonianVatReturnErrors.RegistrationCodeRequired, "tax-payer-code"), (error.Code, error.Rule));
        Assert.Equal("company.set-details", error.Suggestion?.Command);
        Assert.Equal("12345678", XDocument.Parse(filed.File.Content).Root!.Element("taxPayerRegCode")!.Value);
        Assert.Equal(new TaxReturnFiler("Demo OÜ", "12345678", "EE", "EUR"), filed.Filer);
    }

    [Fact]
    public void SM41_details_without_a_registration_number_cannot_file_even_if_the_company_was_created_with_one()
    {
        // [SCENARIO] SM41: the details are the whole truth once they exist; clearing the number there is not undone by
        // the number the company was created with.
        var kernel = NewKernel(TaxReturnTestData.Modules());
        Run(kernel, Details(null), TestContexts.SignedInNow);

        var refused = Try(kernel, File(Kmd, November));

        Assert.Equal(EstonianVatReturnErrors.RegistrationCodeRequired, Assert.Single(refused.Errors).Code);
    }

    [Fact]
    public void SM42_simulating_a_filing_gives_the_file_the_commit_writes()
    {
        // [SCENARIO] SM42: simulate = commit with the filer read from the details.
        var kernel = NewKernel(TaxReturnTestData.Modules(), NovemberDocuments());
        Run(kernel, Details("87654321"), TestContexts.SignedInNow);
        Run(kernel, File(Kmd, November));

        var simulated = Filed(Simulate(kernel, File(Kmd, December)));
        var committed = Filed(Run(kernel, File(Kmd, December)));

        Assert.Equal("KMD-87654321-2026-12.xml", committed.File.FileName);
        Assert.Equal(Json(committed.File), Json(simulated.File));
        Assert.Equal(Json(committed.Filer), Json(simulated.Filer));
    }

    [Fact]
    public void SM42_a_details_change_after_filing_does_not_change_the_filed_return()
    {
        // [SCENARIO] SM42: the filed event keeps the filer it was filed with (it is a posted fact).
        var kernel = NewKernel(TaxReturnTestData.Modules(), NovemberDocuments());
        Run(kernel, Details("87654321"), TestContexts.SignedInNow);
        var filed = Filed(Run(kernel, File(Kmd, November)));

        Run(kernel, Details("11111111", "Someone Else OÜ"), TestContexts.SignedInNow);

        var stored = Assert.Single(kernel.Log.Select(e => e.Event).OfType<TaxReturnFiled>());
        Assert.Equal(Json(filed), Json(stored));
        Assert.Equal("87654321", stored.Filer.RegistrationNumber);
    }
}
