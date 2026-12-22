using System.Globalization;
using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// #773 helpers for the e-invoicing close warning's open set: the warning exactly as PC53 gives it today (text, args,
/// suggestion), the full-scan oracle (a fold over every logged event), the open-set rows (<see cref="InboundOpenSet"/>),
/// what a close read and its footprint as the kernel counts it (period-close decision 17).
/// </summary>
public static class InboundOpenSetKit
{
    /// <summary>The suggestion's reason PC53 gives today.</summary>
    public const string NotPostedReason = "Post it as a purchase invoice, or discard it if it is not the company's.";

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The <c>e-invoice.not-posted</c> warning for one inbound e-invoice, word for word as the close gives it before #773.</summary>
    public static TypedError Warning(Guid inboundId, string number, DateOnly issueDate) =>
        new(
            EInvoiceErrors.NotPosted,
            $"The received e-invoice {number} of {Day(issueDate)} is not posted as a purchase invoice.",
            "start",
            "inbound-booked",
            new SuggestedCommand("purchase.post-invoice", NotPostedReason),
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["date"] = Day(issueDate),
                ["inboundId"] = inboundId.ToString("D"),
                ["number"] = number,
            });

    /// <summary>An inbound e-invoice as the oracle knows it: its parsed number and issue date (null when unreadable) and whether it is open.</summary>
    public sealed record OracleInbound(Guid InboundId, string? Number, DateOnly? IssueDate, bool Open);

    /// <summary>
    /// The full scan, as a fold over every logged event (independent of the module's folds): a receive with a parsed
    /// invoice and a recorded duplicate are open, an unreadable file never is; a discard closes it, a reopen opens it again
    /// (when it has a parsed invoice), a conversion closes it for good; accepting a duplicate, assigning a vendor and a
    /// proposal change nothing the warning reads.
    /// </summary>
    public static IReadOnlyDictionary<Guid, OracleInbound> Fold(IEnumerable<RecordedEvent> log)
    {
        var inbound = new Dictionary<Guid, OracleInbound>();
        foreach (var recorded in log)
        {
            switch (recorded.Event)
            {
                case EInvoiceReceived e:
                    inbound[e.InboundId] = new OracleInbound(e.InboundId, e.Invoice?.Number, e.Invoice?.IssueDate, e.Invoice is not null);
                    break;
                case EInvoiceDuplicateReceived e:
                    inbound[e.InboundId] = new OracleInbound(e.InboundId, e.Invoice.Number, e.Invoice.IssueDate, true);
                    break;
                case InboundEInvoiceDiscarded e:
                    inbound[e.InboundId] = inbound[e.InboundId] with { Open = false };
                    break;
                case InboundEInvoiceReopened e:
                    inbound[e.InboundId] = inbound[e.InboundId] with { Open = inbound[e.InboundId].IssueDate is not null };
                    break;
                case InboundEInvoiceConverted e:
                    inbound[e.InboundId] = inbound[e.InboundId] with { Open = false };
                    break;
            }
        }

        return inbound;
    }

    /// <summary>The warnings the full scan gives for [start, end]: one per open inbound e-invoice issued in it, by inbound id (the kernel's subject order).</summary>
    public static TypedError[] Expected(IEnumerable<OracleInbound> inbound, DateOnly start, DateOnly end) =>
        [.. inbound
            .Where(i => i.Open && i.IssueDate >= start && i.IssueDate <= end)
            .OrderBy(i => i.InboundId.ToString("D"), StringComparer.Ordinal)
            .Select(i => Warning(i.InboundId, i.Number!, i.IssueDate!.Value))];

    /// <summary>The e-invoicing warnings the close slot gives for [start, end] over committed state, in the kernel's order (code, then subject).</summary>
    public static async Task<TypedError[]> SlotAsync(ICommittedReads kernel, CommandContext context, DateOnly start, DateOnly end)
    {
        var blockers = await kernel.ReadCommittedAsync(context, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(context.Company, start, end)), Ct);
        var inbound = blockers.Where(b => b.Error.Code == EInvoiceErrors.NotPosted).OrderBy(b => b.Subject, StringComparer.Ordinal).ToArray();
        Assert.All(inbound, b => Assert.Equal((CloseBlockerSeverity.Warning, b.Error.Args!["inboundId"]), (b.Severity, b.Subject)));
        return [.. inbound.Select(b => b.Error)];
    }

    /// <summary>The e-invoicing warnings a close recorded (null when it recorded none), from its <see cref="PeriodClosed"/>.</summary>
    public static TypedError[]? ClosedWarnings(ExecutionResult result)
    {
        var closed = Assert.Single(result.Events.Select(e => e.Event).OfType<PeriodClosed>());
        var warnings = closed.Warnings?.Where(w => w.Code == EInvoiceErrors.NotPosted).ToArray();
        return warnings is null || warnings.Length == 0 ? null : warnings;
    }

    /// <summary>The distinct streams the plan's steps read.</summary>
    public static HashSet<StreamId> Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream)];

    /// <summary>The distinct names a result's steps touched as the kernel counts them (decision 17, as <c>PlanFootprintScenarios.Names</c>).</summary>
    public static HashSet<StreamId> Names(ExecutionResult result, CompanyId company)
    {
        var names = new HashSet<StreamId>();
        foreach (var step in result.Steps)
        {
            names.UnionWith(step.Reads.Select(r => r.Stream));
            names.UnionWith(step.Events.Select(e => e.Stream));
            names.UnionWith(step.Records.Select(r => r.Record));
            if (step.JournalEntries.Count > 0)
            {
                names.Add(Periods.Calendar(company));
            }
        }

        return names;
    }

    /// <summary>Fails when the result read the stream of any of these inbound e-invoices.</summary>
    public static void AssertNotRead(ExecutionResult result, IEnumerable<Guid> inbound, string why)
    {
        var reads = Reads(result);
        var read = inbound.Where(id => reads.Contains(EInvoicingStreams.Inbound(Company, id))).ToArray();
        Assert.True(read.Length == 0, $"The close read {read.Length} inbound e-invoices that are {why} (#773: it reads the open set, not every inbound e-invoice of the period): {string.Join(", ", read.Take(5))}");
    }

    /// <summary>The open-set rows (key, version, state) in key order, as text.</summary>
    public static string Rows(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .Where(s => s.Key.Category == InboundOpenSet.Category)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    /// <summary>(key, version) of every open-set row (ADR 0045, no key without a change).</summary>
    public static string RowVersions(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .Where(s => s.Key.Category == InboundOpenSet.Category)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version })
        .ToArray());

    /// <summary>Every inbound e-invoice the open-set rows hold, as (inbound, issue date), sorted; fails when one is held twice.</summary>
    public static (Guid InboundId, DateOnly IssueDate)[] OpenSet(IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        var held = streams
            .Where(s => s.Key.Category == InboundOpenSet.Category && s.Value.State is not null)
            .SelectMany(s => Assert.IsType<InboundOpenRow>(s.Value.State).Entries)
            .Select(e => (e.InboundId, e.IssueDate))
            .ToArray();
        var twice = held.GroupBy(e => e.InboundId).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.True(twice.Length == 0, $"An inbound e-invoice is held by more than one open-set row: {string.Join(", ", twice)}");
        return [.. held.OrderBy(e => e.InboundId)];
    }

    /// <summary>The oracle's open inbound e-invoices in the same shape as <see cref="OpenSet"/>.</summary>
    public static (Guid InboundId, DateOnly IssueDate)[] OpenOf(IEnumerable<OracleInbound> inbound) =>
        [.. inbound.Where(i => i.Open).Select(i => (i.InboundId, i.IssueDate!.Value)).OrderBy(e => e.InboundId)];

    /// <summary>The kernel's own inbound states as (inbound, open): open when it has a parsed invoice and is neither converted nor discarded.</summary>
    public static string StatesOpen(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams.Values
        .Select(s => s.State)
        .OfType<InboundEInvoiceState>()
        .Select(s => new { s.InboundId, Open = s.Received.Invoice is not null && s.Status is not (InboundEInvoiceStatus.Converted or InboundEInvoiceStatus.Discarded) })
        .OrderBy(s => s.InboundId));

    /// <summary>The oracle in the shape of <see cref="StatesOpen"/>.</summary>
    public static string OracleOpen(IEnumerable<OracleInbound> inbound) => Json(inbound
        .Select(i => new { i.InboundId, i.Open })
        .OrderBy(s => s.InboundId));

    /// <summary>D1 with another number and issue date (vendor V, 421.60).</summary>
    public static EInvoice Invoice(string number, DateOnly issueDate) => D1(number) with { IssueDate = issueDate };

    /// <summary>A recorded duplicate of <paramref name="invoice"/>, as the worker records it after the refused receive.</summary>
    public static RecordDuplicateEInvoice RecordDuplicate(EInvoice invoice, Guid inboundId, string messageId)
    {
        var receive = Receive(invoice, inboundId, VendorV, messageId: messageId);
        return new RecordDuplicateEInvoice(Id(), receive.InboundId, receive.Channel, receive.MessageId, receive.ContentSha256, receive.Length, receive.Format!, receive.Invoice!, receive.ParseProblems, receive.PdfSha256, receive.VendorId);
    }

    /// <summary>D1's corrected resend: the same number and amounts, another line description, so another file.</summary>
    public static EInvoice Corrected(string number = "A-1001") => D1(number) with { Lines = [D1().Lines[0] with { ItemName = "Paper A4" }, D1().Lines[1]] };
}
