using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia;

/// <summary>
/// Spec slice-3/tax-returns K54–K55: the local fake of the tax authority's channel checks a KMD file like the authority
/// would (a declaration of the company, for the period, in the period's version) and never touches the network; with
/// the filing worker it completes an electronic KMD filing.
/// </summary>
public sealed class LocalEmtaChannelTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static TaxReturnFiled FiledNovember(string? channel = null) =>
        Filed(Run(NewKernel(TaxReturnTestData.Modules(), NovemberDocuments()), File(Kmd, November, channel)));

    private static TaxFilingSubmission Submission(TaxReturnFiled filed, string? content = null)
    {
        var text = content ?? filed.File.Content;
        return new TaxFilingSubmission(Tenant, Company, Kmd, filed.PeriodStart, filed.FilingNo, TaxFilingKind.Original, filed.Filer, filed.File with { Content = text, Hash = Sha256(text) });
    }

    [Fact]
    public async Task K54_the_fake_accepts_the_companys_declaration_with_a_reference_from_the_file_hash()
    {
        // [SCENARIO] K54.
        var filed = FiledNovember();

        var receipt = await new LocalEmtaFilingChannel().SubmitAsync(Submission(filed), Ct);

        Assert.Equal((TaxFilingOutcome.Accepted, "LOCAL-" + filed.File.Hash["sha256:".Length..][..12]), (receipt.Outcome, receipt.Reference));
        Assert.Empty(receipt.Problems);
        Assert.Equal(KmdReturn.ChannelCode, new LocalEmtaFilingChannel().Code);
    }

    [Theory]
    [InlineData("<version>KMD6</version>", "<version>KMD5</version>", "version")]
    [InlineData("<taxPayerRegCode>12345678</taxPayerRegCode>", "<taxPayerRegCode>87654321</taxPayerRegCode>", "tax-payer-code")]
    [InlineData("<month>11</month>", "<month>10</month>", "period")]
    public async Task K54_the_fake_rejects_a_declaration_that_is_not_the_companys_or_the_periods(string from, string to, string problem)
    {
        var filed = FiledNovember();

        var receipt = await new LocalEmtaFilingChannel().SubmitAsync(Submission(filed, filed.File.Content.Replace(from, to, StringComparison.Ordinal)), Ct);

        Assert.Equal((TaxFilingOutcome.Rejected, (string?)null), (receipt.Outcome, receipt.Reference));
        Assert.Contains(problem, receipt.Problems);
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?><invoice/>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE vatDeclaration [<!ENTITY x \"y\">]><vatDeclaration>&x;</vatDeclaration>")]
    public async Task K54_the_fake_rejects_what_is_not_a_declaration(string content)
    {
        var filed = FiledNovember();

        var receipt = await new LocalEmtaFilingChannel().SubmitAsync(Submission(filed, content), Ct);

        Assert.Equal(TaxFilingOutcome.Rejected, receipt.Outcome);
        Assert.Contains("not-a-declaration", receipt.Problems);
    }

    [Fact]
    public async Task K55_an_electronic_KMD_filing_completes_through_the_worker_and_the_local_fake()
    {
        // [SCENARIO] K55.
        var kernel = NewKernel(TaxReturnTestData.Modules(), NovemberDocuments());
        var filed = Filed(Run(kernel, File(Kmd, November, KmdReturn.ChannelCode)));
        Assert.Equal(TaxFilingStatus.Pending, filed.Status);

        var outcome = await new TaxFilingWorker(kernel, kernel, [new LocalEmtaFilingChannel()], Tenant).HandleAsync(kernel.Log.Last(e => e.Event is TaxReturnFiled), Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        var filing = Period(kernel, Kmd, November)!.Filings.Single();
        Assert.Equal((TaxFilingStatus.Accepted, "LOCAL-" + filed.File.Hash["sha256:".Length..][..12]), (filing.Status, filing.Reference));
    }
}
