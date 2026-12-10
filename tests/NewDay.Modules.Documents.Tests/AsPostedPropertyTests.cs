using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// The invariants of <c>docs/specs/documents-as-posted.md</c> (#262) over random histories (CsCheck): a rendered
/// document depends only on the log up to its posting; simulate equals commit for the postings and their issue
/// snapshot; replay rebuilds identical state.
/// </summary>
public sealed class AsPostedPropertyTests
{
    private static readonly string[] Categories = [EstonianTaxCategories.Standard, EstonianTaxCategories.EuServices];

    /// <summary>Valid IBANs (mod-97) the random profile changes choose from.</summary>
    private static readonly string[] Ibans = [Iban, "GB82WEST12345698765432"];

    private enum Kind
    {
        Invoice,
        CreditMemo,
        Profile,
        Category,
        Customer,
    }

    /// <summary>One random step of a history: what happens and its random inputs.</summary>
    private sealed record Step(Kind Kind, SalesLine[] Lines, string A, string B, int Choice);

    private static readonly Gen<SalesLine> LineGen =
        Gen.Select(Gen.Int[1, 5_000], Gen.Int[1, 2_000_000], Gen.OneOf(Categories), (q, p, category) =>
            new SalesLine("Item " + q.ToString(CultureInfo.InvariantCulture), q / 1000m, p / 10000m, EstonianPostingGroups.Services, category));

    private static readonly Gen<Step> StepGen = Gen.Select(
        Gen.Enum<Kind>(),
        LineGen.Array[1, 4],
        Gen.String[Gen.Char.AlphaNumeric, 1, 12],
        Gen.String[Gen.Char.AlphaNumeric, 1, 12],
        Gen.Int[0, 1],
        (kind, lines, a, b, choice) => new Step(kind, lines, a, b, choice));

    /// <summary>A posted document of the history: its type, number and the index of its posting command.</summary>
    private sealed record Posted(string Type, string No, int Index);

    /// <summary>Turns random steps into commands that all commit, and lists the documents they post.</summary>
    private static (Command[] Commands, Posted[] Documents) History(Step[] steps)
    {
        var commands = new List<Command>();
        var documents = new List<Posted>();
        var uncredited = new Queue<string>();
        var invoices = 0;
        var memos = 0;
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case Kind.Invoice:
                    var no = "SI-" + (++invoices).ToString(CultureInfo.InvariantCulture);
                    documents.Add(new Posted(DocumentTypes.SalesInvoice, no, commands.Count));
                    commands.Add(new PostSalesInvoice(Id(), CustomerC, Nov5, step.Lines));
                    uncredited.Enqueue(no);
                    break;
                case Kind.CreditMemo when uncredited.Count > 0:
                    var memo = "SC-" + (++memos).ToString(CultureInfo.InvariantCulture);
                    documents.Add(new Posted(DocumentTypes.SalesCreditMemo, memo, commands.Count));
                    commands.Add(CreditMemo(uncredited.Dequeue(), Nov6));
                    break;
                case Kind.Profile:
                    // #282: the seller is the finance company details; the bank accounts are LHV and WEST of SellerSetup.
                    commands.Add(new SetCompanyDetails(
                        Id(), CompanyName, CompanyRegNo, "EE" + step.B + "0", new PostalAddress("Street " + step.A), step.A + "@mail.example", null, step.B + ".example", [Ibans[step.Choice]]));
                    break;
                case Kind.Category:
                    commands.Add(new UpdateTaxCategory(Id(), Categories[step.Choice], Name: "Cat " + step.A, InvoiceNote: "Note " + step.B));
                    break;
                case Kind.Customer:
                    commands.Add(new UpdateCustomer(Id(), CustomerC, Name: "Cust " + step.A, Address: Optional.Of("Addr " + step.B)));
                    break;
                default:
                    break;
            }
        }

        return ([.. commands], [.. documents]);
    }

    private static InMemoryKernel Fresh(Command[] setup)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, setup);
        return kernel;
    }

    private static RecordedEvent PostingOf(InMemoryKernel kernel, Posted document) =>
        Assert.Single(kernel.Log, e => e.Event switch
        {
            SalesInvoicePosted i => document.Type == DocumentTypes.SalesInvoice && i.No == document.No,
            SalesCreditMemoPosted m => document.Type == DocumentTypes.SalesCreditMemo && m.No == document.No,
            _ => false,
        });

    private static async Task<string> RenderAsync(WorkerRig rig, RecordedEvent trigger)
    {
        var outcome = await rig.Worker.HandleAsync(trigger, Ct);
        return AsPostedTestData.HtmlOf(rig, outcome);
    }

    [Fact]
    public async Task Property_a_render_depends_only_on_the_log_up_to_the_documents_posting() =>
        await StepGen.Array[1, 8].SampleAsync(async steps =>
        {
            Command[] setup = [NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup()];
            var (commands, documents) = History(steps);
            var kernel = Fresh(setup);
            for (var i = 0; i < commands.Length; i++)
            {
                var isPosting = documents.Any(d => d.Index == i);
                var simulated = isPosting ? kernel.Simulate(TestContexts.Default, CommandPlan.Of(commands[i])) : null;
                var executed = Run(kernel, commands[i]);
                Assert.True(executed.Committed, $"Step {i} ({ContractNameAttribute.Of(commands[i].GetType())}) must commit: {Json(executed.Errors)}");
                if (simulated is not null)
                {
                    // Simulate equals commit, snapshot included.
                    Assert.Equal(
                        Json(executed.Events.Select(e => new { stream = e.Stream.ToString(), @event = (object)e.Event })),
                        Json(simulated.Events.Select(e => new { stream = e.Stream.ToString(), @event = (object)e.Event })));
                    Assert.Single(executed.Events, e => e.Event is DocumentIssued);
                }
            }

            // Every document is first rendered after the whole history, then rendered again with a reason.
            var rig = new WorkerRig(kernel);
            var first = new List<string>();
            foreach (var document in documents)
            {
                first.Add(await RenderAsync(rig, PostingOf(kernel, document)));
            }

            var again = new List<string>();
            foreach (var document in documents)
            {
                var request = new RequestDocumentRender(Id(), document.Type, document.No, "Copy");
                var requested = Run(kernel, request);
                Assert.True(requested.Committed, Json(requested.Errors));
                again.Add(await RenderAsync(rig, Assert.Single(kernel.Log, e => e.CommandId == request.CommandId && e.Event is DocumentRenderRequested)));
            }

            ReplayAssert.RebuildsIdenticalState(kernel);

            // The reference: a kernel that has only the commands up to and including the document's posting.
            for (var d = 0; d < documents.Length; d++)
            {
                var prefix = Fresh(setup);
                Given(prefix, commands[..(documents[d].Index + 1)]);
                var reference = await RenderAsync(new WorkerRig(prefix), PostingOf(prefix, documents[d]));
                Assert.Equal(reference, first[d]);
                Assert.Equal(reference, again[d]);
            }
        }, iter: 10, threads: 1);
}
