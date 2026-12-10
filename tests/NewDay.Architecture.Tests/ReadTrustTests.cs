using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/agent-redaction.md (#576), the architecture tests AR1, AR2a, AR3, AR4, AR5, AR6 and AR8: every read
/// model, event, state and command member that looks like free text or a name is classified <see cref="UntrustedTextAttribute"/>
/// or <see cref="AgentVisibleAttribute"/>; the classes of decisions 5 and 8 are the ones the spec fixes; outside data
/// carries a trust class; untrusted members are never filters, keys or action conditions; and no read code hides a field
/// by hand. The walk is <see cref="PersonalDataInventoryTests"/>' (decision 3), widened to the read types.
/// </summary>
public sealed partial class ReadTrustTests
{
    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    /// <summary>AR2a's name endings.</summary>
    private static readonly string[] Suffixes =
    [
        "Name", "Text", "Description", "Note", "Notes", "Comment", "Remark", "Message", "Detail", "Subject", "Body", "Reason", "Memo",
        "Title", "Label", "Sender", "Recipient", "Seller", "Buyer", "Payer", "Payee", "Party", "Counterparty", "Address", "FileName",
    ];

    /// <summary>AR2a's whole names (PD75's rule).</summary>
    private static readonly string[] ExactNames = ["To", "Cc", "Bcc", "From"];

    // ==== roots ===============================================================================================================

    /// <summary>
    /// The read types: each query's row type (the kernel's too), each record read's view type, each endpoint contract's
    /// response, and the answer records of the hand-mapped module routes.
    /// </summary>
    private static Type[] ReadRoots()
    {
        var c = Catalog.Value;
        return c.Queries.Concat(c.KernelQueries).Select(q => q.RowType)
            .Concat(c.RecordReads.Select(r => r.ViewType))
            .Concat(c.Endpoints.Select(e => e.Contract.Response).OfType<Type>())
            .Concat([typeof(StatementUploadResponse)])
            .Where(t => !IsIdentity(t))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The stored types history and command results serialize: events, states, and the commands approvals store.</summary>
    private static Type[] StoredRoots()
    {
        var c = Catalog.Value;
        return c.Commands.Keys
            .Concat(c.Events.Keys)
            .Concat(c.KernelCommands.Keys)
            .Concat(c.KernelEvents.Keys)
            .Concat(c.Records.Values)
            .Concat(c.Projections.Values)
            .Concat(c.SyncProjections.Values)
            .Where(t => !IsIdentity(t))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    private static Type[] AllRoots() => [.. ReadRoots().Concat(StoredRoots()).Distinct().OrderBy(t => t.FullName, StringComparer.Ordinal)];

    private static bool IsIdentity(Type type) => type.Namespace?.StartsWith("NewDay.Host.Identity", StringComparison.Ordinal) == true;

    // ==== AR1 =================================================================================================================

    /// <summary>Decision 5 and 8: (type, member) that must carry [UntrustedText].</summary>
    public static TheoryData<string, string> UntrustedMembers() => new()
    {
        // Decision 5: the bank.
        { nameof(BankEntryListRow), "CounterpartyName" }, { nameof(BankEntryListRow), "RemittanceText" },
        { nameof(BankProposalListRow), "CounterpartyName" },
        { nameof(BankEntryView), "CounterpartyName" }, { nameof(BankEntryView), "RemittanceText" },
        { nameof(BankStatementLine), "CounterpartyName" }, { nameof(BankStatementLine), "RemittanceText" },
        { nameof(BankEntryImported), "CounterpartyName" }, { nameof(BankEntryImported), "RemittanceText" },
        { nameof(StatementUploadPreviewLine), "CounterpartyName" }, { nameof(StatementUploadPreviewLine), "RemittanceText" },

        // Decision 8: the inbox.
        { nameof(InboxItemRow), "FileName" }, { nameof(InboxItemRow), "Sender" },
        { nameof(InboxItemView), "FileName" }, { nameof(InboxItemView), "Sender" }, { nameof(InboxItemView), "Recipient" }, { nameof(InboxItemView), "MessageId" },
        { nameof(InboxItemReceived), "FileName" }, { nameof(InboxItemState), "FileName" },
        { nameof(InboundProvenance), "Sender" }, { nameof(InboundProvenance), "Recipient" }, { nameof(InboundProvenance), "MessageId" }, { nameof(InboundProvenance), "Unparseable" },

        // Decision 8: e-invoices, stored.
        { nameof(EInvoiceReceived), "MessageId" },
        { nameof(EInvoice), "Notes" }, { nameof(EInvoice), "BuyerReference" }, { nameof(EInvoice), "Buyer" },
        { nameof(EInvoiceParty), "Name" }, { nameof(EInvoiceParty), "Address" },
        { nameof(EInvoiceElectronicAddress), "Value" },
        { nameof(EInvoicePaymentAccount), "AccountName" },
        { nameof(EInvoiceVatBreakdown), "ExemptionReason" },
        { nameof(EInvoiceLine), "ItemName" },
        { nameof(EInvoiceProblem), "Message" },

        // Decision 8: e-invoices, read.
        { nameof(InboundEInvoiceListRow), "Seller" }, { nameof(InboundEInvoiceView), "Seller" },
        { nameof(InboundEInvoiceLineView), "Description" }, { nameof(EInvoiceProblemView), "Message" },

        // Decision 8: remote mail servers and e-invoice operators.
        { nameof(EmailDeliveryStatusRecorded), "Detail" }, { nameof(EmailAddressFlagged), "Detail" }, { nameof(EmailFailed), "Message" },
        { nameof(EInvoiceDeliveryStatusRecorded), "Detail" }, { nameof(EInvoiceSendFailed), "Message" },

        // Decision 8: attachments; decision 6: the kernel's free text.
        { nameof(AttachmentInfo), "FileName" }, { nameof(AttachmentRow), "FileName" },
        { nameof(Provenance), "Reason" }, { nameof(SourceReference), "Label" },
        { "ActivityRow", "Reason" }, { "ActivitySource", "Label" },
    };

    /// <summary>Decision 5 and 8: (type, member) that must carry [AgentVisible] with a reason, on the member.</summary>
    public static TheoryData<string, string> VisibleMembers() => new()
    {
        { nameof(PaymentFileLineView), "RemittanceText" }, { nameof(PaymentFileTransaction), "RemittanceText" },
        { nameof(BankEntryView), "CounterpartyIban" }, { nameof(BankEntryImported), "CounterpartyIban" }, { nameof(BankStatementLine), "CounterpartyIban" },
        { nameof(StatementUploadPreviewLine), "ProposalPartyName" }, { nameof(BankProposalListRow), "PartyName" },
        { nameof(BankEntryView), "ProposalParty" }, { nameof(PaymentFileView), "DebtorName" }, { nameof(PaymentFileLineView), "Vendor" },
        { "UploadedContent", "FileName" },
    };

    [Theory]
    [MemberData(nameof(UntrustedMembers))]
    public void AR1_the_members_the_spec_names_as_outside_text_carry_UntrustedText(string type, string member)
    {
        // [SCENARIO] AR1: decision 5's bank members and decision 8's table, member by member.
        var (owner, property) = Member(type, member);
        var untrusted = Untrusted(owner, property);
        Assert.True(untrusted is not null, $"{owner.FullName}.{member} must carry [UntrustedText] (agent-redaction decisions 5 and 8).");
        Assert.False(string.IsNullOrWhiteSpace(untrusted.Source), $"{owner.FullName}.{member}: [UntrustedText] needs a source.");
        Assert.Null(VisibleOnMember(owner, property));
    }

    [Theory]
    [MemberData(nameof(VisibleMembers))]
    public void AR1_the_members_the_spec_names_as_company_text_carry_AgentVisible_with_a_reason(string type, string member)
    {
        // [SCENARIO] AR1: company-built remittance texts, the validated IBAN, master-data names and the caller's own file name.
        var (owner, property) = Member(type, member);
        Assert.Null(Untrusted(owner, property));
        var visible = VisibleOnMember(owner, property);
        Assert.True(visible is not null, $"{owner.FullName}.{member} must carry [AgentVisible] on the member (agent-redaction decisions 5 and 8).");
        Assert.False(string.IsNullOrWhiteSpace(visible.Reason), $"{owner.FullName}.{member}: [AgentVisible] needs a reason.");
    }

    [Fact]
    public void AR1_the_activity_rows_sources_are_structured_and_the_upload_answer_is_public()
    {
        // [SCENARIO] AR1 with decision 6: ActivityRow.Sources is IReadOnlyList<ActivitySource>(Kind, Id, Label), so the label
        // can be nulled by path; decision 8 / Model: the attachment upload answer UploadedContent is public.
        var (row, sources) = Member("ActivityRow", "Sources");
        var source = Find("ActivitySource");
        Assert.True(typeof(IEnumerable<>).MakeGenericType(source).IsAssignableFrom(sources.PropertyType), $"{row.Name}.Sources must be a list of ActivitySource; it is {sources.PropertyType}.");
        Assert.Equal(["Id", "Kind", "Label"], Properties(source).Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.True(Find("UploadedContent").IsPublic, "UploadedContent must be public (agent-redaction Model, Modules).");
    }

    [Fact]
    public void AR1_visible_members_of_the_bank_are_not_classified_untrusted()
    {
        // [SCENARIO] AR1 / decision 5 "Reference, BankReference, EndToEndId, StatementId ... visible": redacting too much
        // would take what matching needs from agents (decision 11).
        foreach (var type in new[] { typeof(BankEntryView), typeof(BankEntryListRow), typeof(BankEntryImported), typeof(BankStatementLine), typeof(StatementUploadPreviewLine), typeof(BankProposalListRow) })
        {
            foreach (var property in Properties(type).Where(p => p.Name is "Reference" or "BankReference" or "EndToEndId" or "StatementId" or "Amount" or "BookingDate" or "Proposal" or "PartyName" or "ProposalPartyName"))
            {
                Assert.True(Untrusted(type, property) is null, $"{type.Name}.{property.Name} must stay visible to agents (decision 5).");
            }
        }
    }

    // ==== AR2a ================================================================================================================

    [Fact]
    public void AR2a_every_member_that_looks_like_free_text_or_a_name_is_classified()
    {
        // [SCENARIO] AR2a over every read type and every type history, command results and approvals serialize.
        var unclassified = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in AllRoots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (Matched(property) && !Classified(type, property))
                {
                    unclassified.Add($"{path} ({type.FullName}.{property.Name})");
                }
            });
        }

        Assert.True(unclassified.Count == 0, $"Members that look like free text or a name but carry neither [UntrustedText] nor [AgentVisible] ({unclassified.Count}):\n{string.Join("\n", unclassified)}");
    }

    [Fact]
    public void AR2a_the_walk_reaches_the_members_it_must_judge()
    {
        // Guards AR2a against passing on nothing: the walk sees read rows, views, nested lines, events, states, commands and
        // the kernel's activity rows, and matches their text members.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in AllRoots())
        {
            Walk(root, root.Name, [], (type, property, _) =>
            {
                if (Matched(property))
                {
                    seen.Add($"{type.Name}.{property.Name}");
                }
            });
        }

        string[] expected =
        [
            "BankEntryListRow.CounterpartyName", "BankEntryListRow.RemittanceText", "BankEntryView.CounterpartyName", "BankStatementLine.RemittanceText",
            "BankEntryImported.CounterpartyName", "StatementUploadPreviewLine.CounterpartyName", "InboxItemRow.FileName", "InboxItemRow.Sender",
            "InboundEInvoiceLineView.Description", "EInvoiceParty.Name", "EInvoiceLine.ItemName", "EInvoice.Notes", "EmailFailed.Message",
            "ActivityRow.Reason", "CustomerState.Name", "PaymentFileView.DebtorName",
        ];
        Assert.All(expected, e => Assert.Contains(e, seen));
        Assert.Contains(typeof(StatementUploadResponse), ReadRoots());
        Assert.DoesNotContain(AllRoots(), IsIdentity);
    }

    [Theory]
    [InlineData("CounterpartyName", true)]
    [InlineData("RemittanceText", true)]
    [InlineData("FileName", true)]
    [InlineData("Notes", true)]
    [InlineData("To", true)]
    [InlineData("From", true)]
    [InlineData("Detail", true)]
    [InlineData("Seller", true)]
    [InlineData("LinkTo", false)]
    [InlineData("FromDate", false)]
    [InlineData("MessageId", false)]
    [InlineData("Reference", false)]
    public void AR2a_the_name_rule_matches_what_the_spec_lists(string name, bool matched) =>
        Assert.Equal(matched, MatchedName(name));

    // ==== AR3 =================================================================================================================

    [Fact]
    public void AR3_every_stored_unattributed_personal_data_member_carries_a_trust_class()
    {
        // [SCENARIO] AR3, first rule: unattributed personal data arrived from outside before anyone confirmed it.
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        var checkedCount = 0;
        foreach (var root in StoredRoots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (Attributes(type, property).OfType<UnattributedPersonalDataAttribute>().Any())
                {
                    checkedCount++;
                    if (Untrusted(type, property) is null && VisibleOnMember(type, property) is null)
                    {
                        problems.Add($"{path} ({type.FullName}.{property.Name})");
                    }
                }
            });
        }

        Assert.True(checkedCount > 0, "The walk must meet [UnattributedPersonalData] members (BankStatementLine.CounterpartyName).");
        Assert.True(problems.Count == 0, $"[UnattributedPersonalData] members without [UntrustedText] or member-level [AgentVisible] ({problems.Count}):\n{string.Join("\n", problems)}");
    }

    [Fact]
    public void AR3_a_read_member_named_as_a_stored_untrusted_member_of_its_module_is_classified_on_the_member()
    {
        // [SCENARIO] AR3, second rule: a read type that copies an untrusted stored member under the same name carries
        // [UntrustedText] or a member-level [AgentVisible] with a reason (a type-level one does not count).
        var storedUntrusted = new HashSet<(Assembly, string)>();
        foreach (var root in StoredRoots())
        {
            Walk(root, root.Name, [], (type, property, _) =>
            {
                if (Untrusted(type, property) is not null)
                {
                    storedUntrusted.Add((type.Assembly, property.Name));
                }
            });
        }

        Assert.Contains((typeof(BankEntryImported).Assembly, "CounterpartyName"), storedUntrusted);
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in ReadRoots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (storedUntrusted.Contains((type.Assembly, property.Name))
                    && Untrusted(type, property) is null
                    && VisibleOnMember(type, property) is not { Reason.Length: > 0 })
                {
                    problems.Add($"{path} ({type.FullName}.{property.Name})");
                }
            });
        }

        Assert.True(problems.Count == 0, $"Read members named as a stored untrusted member but not classified on the member ({problems.Count}):\n{string.Join("\n", problems)}");
    }

    // ==== AR4 =================================================================================================================

    [Fact]
    public void AR4_untrusted_read_members_are_nullable_and_never_filters_keys_partitions_or_default_sorts()
    {
        // [SCENARIO] AR4.
        var c = Catalog.Value;
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        var nullability = new NullabilityInfoContext();
        foreach (var root in ReadRoots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (Untrusted(type, property) is null)
                {
                    return;
                }

                if (nullability.Create(property).ReadState != NullabilityState.Nullable)
                {
                    problems.Add($"{path}: an [UntrustedText] read member must be nullable (redaction writes null).");
                }

                var attributes = AllAttributes(type, property).ToArray();
                if (attributes.Any(a => a is FilterAttribute or RangeFilterAttribute))
                {
                    problems.Add($"{path}: an [UntrustedText] member may not be a [Filter] or [RangeFilter].");
                }
            });
        }

        foreach (var read in c.RecordReads)
        {
            var untrusted = TopLevelUntrusted(read.ViewType);
            foreach (var (what, field) in new[] { ("NumberField", read.NumberField), ("StatusField", read.StatusField) })
            {
                if (field is not null && untrusted.Contains(field))
                {
                    problems.Add($"record {read.Entity}: {what} {field} is [UntrustedText].");
                }
            }
        }

        foreach (var query in c.Queries.Concat(c.KernelQueries))
        {
            var untrusted = TopLevelUntrusted(query.RowType);
            if (query.OpenField is { } open && untrusted.Contains(open))
            {
                problems.Add($"query {query.Name}: OpenField {open} is [UntrustedText].");
            }

            if (query.DefaultSort is { } sort && untrusted.Contains(sort.Field))
            {
                problems.Add($"query {query.Name}: the default sort {sort.Field} is [UntrustedText] (cursors carry the sort key).");
            }

            // Per query, not the catalog-wide ModuleCatalog.PartitionLabels: that set unions every query's filter, range and
            // sort members, so another query's sort label (the inbox's fileName) would flag a query that has no such
            // partition (attachment.list). This query's own filter and range keys are its partition labels; a sort key may
            // be untrusted (decision 7: a sort label, refused to a redacted reader) unless it is the default sort (above).
            var partitionKeys = new HashSet<string>(query.Filters.Concat(query.Ranges), StringComparer.Ordinal);
            foreach (var member in untrusted.Where(partitionKeys.Contains))
            {
                problems.Add($"query {query.Name}: [UntrustedText] {member} is a list-index partition label (a filter or range of the query).");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AR4_the_inbox_may_sort_and_title_by_its_untrusted_file_name()
    {
        // [SCENARIO] AR4 / decision 7: a sort label and a TitleField may be untrusted (the inbox sorts and titles by file
        // name); this guards against an implementation that "fixes" AR4 by dropping the person's sort.
        var c = Catalog.Value;
        var inbox = Assert.Single(c.Queries, q => q.Name == InboxReadNames.ItemsQuery);
        Assert.Contains("fileName", inbox.Sortable);
        Assert.Contains("fileName", TopLevelUntrusted(inbox.RowType));
        Assert.NotEqual("fileName", inbox.DefaultSort?.Field);
    }

    // ==== AR5 =================================================================================================================

    [Fact]
    public void AR5_untrusted_members_never_drive_an_agents_actions()
    {
        // [SCENARIO] AR5: no condition names an untrusted member at any depth; a prefill that reaches one is PersonOnly.
        var c = Catalog.Value;
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var read in c.RecordReads)
        {
            var paths = UntrustedPaths(read.ViewType);
            foreach (var action in read.Actions.Concat(read.Restore is null ? [] : [read.Restore]))
            {
                foreach (var (what, field) in new[] { ("WhenField", action.WhenField), ("UnlessField", action.UnlessField), ("WhenPresentField", action.WhenPresentField) })
                {
                    if (field is not null && paths.Any(p => Reaches(field, p)))
                    {
                        problems.Add($"record {read.Entity}, action {action.Command}: {what} {field} is [UntrustedText].");
                    }
                }

                foreach (var (target, source) in action.Prefill)
                {
                    if (paths.Any(p => Reaches(source, p)) && !action.PersonOnly)
                    {
                        problems.Add($"record {read.Entity}, action {action.Command}: prefill {target} = {source} reaches untrusted text and the action is not PersonOnly.");
                    }
                }

                if (action.Each is { } each)
                {
                    var rowType = c.Queries.Concat(c.KernelQueries).SingleOrDefault(q => q.Name == each.Query)?.RowType;
                    var rowPaths = rowType is null ? [] : UntrustedPaths(rowType);
                    foreach (var (target, source) in each.RowPrefill)
                    {
                        var reaches = source.StartsWith("$row.", StringComparison.Ordinal)
                            ? rowPaths.Any(p => Reaches(source["$row.".Length..], p))
                            : paths.Any(p => Reaches(source, p));
                        if (reaches && !action.PersonOnly)
                        {
                            problems.Add($"record {read.Entity}, action {action.Command}: row prefill {target} = {source} reaches untrusted text and the action is not PersonOnly.");
                        }
                    }
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AR5_the_inbound_e_invoices_create_purchase_invoice_is_person_only()
    {
        // [SCENARIO] AR5 / AR34 / decision 7: the one action on main whose prefill (lines = lines) reaches
        // lines[].description; its command refuses non-persons already (e-invoice.needs-person).
        var read = Assert.Single(Catalog.Value.RecordReads, r => r.Entity == EInvoicingReadNames.Inbound);
        var create = Assert.Single(read.Actions, a => a.Command == "purchase.post-invoice");
        Assert.True(create.Prefill.Values.Any(v => Reaches(v, "lines[].description")), "The action's prefill must still copy the lines (it is kept for persons).");
        Assert.True(create.PersonOnly, "Create purchase invoice reaches lines[].description and must be PersonOnly.");
        Assert.Contains("lines[].description", UntrustedPaths(read.ViewType));
    }

    [Fact]
    public void AR5_the_untrusted_paths_of_a_view_reach_nested_lines()
    {
        // Guards AR5's own path walk, which the checks above rely on.
        Assert.Equal(["counterpartyName", "remittanceText"], UntrustedPaths(typeof(BankEntryView)).Order(StringComparer.Ordinal));
        Assert.True(Reaches("lines", "lines[].description"));
        Assert.True(Reaches("lines[].description", "lines[].description"));
        Assert.False(Reaches("linesTotal", "lines[].description"));
        Assert.False(Reaches("$self", "counterpartyName"));
    }

    // ==== AR6 =================================================================================================================

    [GeneratedRegex(@"\bSeesUntrustedText\b|\bReader\s*\??\.\s*Kind\b|\bReader\s*is\s*\{\s*Kind\b|\bReader\s*\??\.Kind\s*==|\bIncludeFreeText\s*=\s*.*ActorKind", RegexOptions.CultureInvariant)]
    private static partial Regex ReaderTest();

    [Fact]
    public void AR6_no_module_localization_or_kernel_read_code_reads_the_reader_to_hide_a_field()
    {
        // [SCENARIO] AR6: modules may only call UntrustedContentRefusal, QuotesOutsideText and QueryRequest.Visible;
        // redaction lives in NewDay.Contracts (with ListPaging.Keep and QueryRequest.Visible in Kernel.Abstractions, which
        // declare the flags).
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        var src = Path.Combine(Repo.Root, "src");
        var projects = Directory.GetDirectories(src)
            .Where(d => Path.GetFileName(d) is var n && (n.StartsWith("NewDay.Modules.", StringComparison.Ordinal) || n.StartsWith("NewDay.Localization.", StringComparison.Ordinal) || n.StartsWith("NewDay.Kernel", StringComparison.Ordinal)))
            .ToArray();
        Assert.Contains(projects, p => Path.GetFileName(p) == "NewDay.Kernel");
        foreach (var project in projects)
        {
            foreach (var file in Directory.GetFiles(project, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var relative = Path.GetRelativePath(Repo.Root, file).Replace('\\', '/');
                if (relative is "src/NewDay.Kernel.Abstractions/ReadSurface.cs" or "src/NewDay.Kernel.Abstractions/ListPaging.cs")
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].TrimStart();
                    if (line.StartsWith("///", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (ReaderTest().IsMatch(lines[i]))
                    {
                        problems.Add($"{relative}:{i + 1}: {line}");
                    }
                }
            }
        }

        Assert.True(problems.Count == 0, $"Read code that tests the reader to hide a field (agent-redaction AR6):\n{string.Join("\n", problems)}");
    }

    [Theory]
    [InlineData("if (scope.Reader?.Kind == ActorKind.Person)", true)]
    [InlineData("var show = request.SeesUntrustedText;", true)]
    [InlineData("scope.Reader is { Kind: ActorKind.Person }", true)]
    [InlineData("Search(request.Visible(state.Entry.CounterpartyName))", false)]
    [InlineData("return ContractEndpoints.UntrustedContentRefusal(http, caller, source);", false)]
    public void AR6_the_check_sees_a_reader_test_and_passes_the_helpers(string code, bool flagged) =>
        Assert.Equal(flagged, ReaderTest().IsMatch(code));

    // ==== AR8 =================================================================================================================

    /// <summary>The queries with an untrusted searchable member that the redacted-search tests run (AR8, AR15, AR102).</summary>
    private static readonly string[] SearchCovered = ["bank-entry.list", "bank-proposal.list", InboxReadNames.ItemsQuery, EInvoicingReadNames.InboundList];

    [Fact]
    public void AR8_every_query_with_an_untrusted_searchable_member_is_run_as_a_redacted_reader_by_a_test()
    {
        // [SCENARIO] AR8: the queries whose row type has an [UntrustedText] [Searchable] member are exactly the ones the
        // redacted-search tests run (NewDay.Contracts.Tests AgentRedactionRestTests AR15/AR102, NewDay.Host.Tests
        // AgentRedactionHostTests AR40). A new one must join them.
        var c = Catalog.Value;
        var found = c.Queries.Concat(c.KernelQueries)
            .Where(q => Properties(q.RowType).Any(p => Untrusted(q.RowType, p) is not null && AllAttributes(q.RowType, p).OfType<SearchableAttribute>().Any()))
            .Select(q => q.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(SearchCovered.Order(StringComparer.Ordinal), found);
    }

    // ==== helpers =============================================================================================================

    private static bool MatchedName(string name) =>
        ExactNames.Contains(name, StringComparer.Ordinal) || Suffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal));

    /// <summary>A string member (also as a collection element) whose name AR2a matches.</summary>
    private static bool Matched(PropertyInfo property) => IsText(property.PropertyType) && MatchedName(property.Name);

    private static bool IsText(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string))
        {
            return true;
        }

        if (underlying.IsArray)
        {
            return IsText(underlying.GetElementType()!);
        }

        return underlying.IsGenericType && typeof(IEnumerable).IsAssignableFrom(underlying) && underlying.GetGenericArguments().All(IsText);
    }

    private static bool Classified(Type type, PropertyInfo property) =>
        Untrusted(type, property) is not null || VisibleOnMember(type, property) is not null || type.GetCustomAttribute<AgentVisibleAttribute>(inherit: false) is not null;

    private static UntrustedTextAttribute? Untrusted(Type type, PropertyInfo property) => AllAttributes(type, property).OfType<UntrustedTextAttribute>().FirstOrDefault();

    private static AgentVisibleAttribute? VisibleOnMember(Type type, PropertyInfo property) => AllAttributes(type, property).OfType<AgentVisibleAttribute>().FirstOrDefault();

    /// <summary>The attributes on the property or on the primary-constructor parameter of the same name.</summary>
    private static IEnumerable<Attribute> AllAttributes(Type type, PropertyInfo property) =>
        property.GetCustomAttributes(inherit: false).OfType<Attribute>()
            .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .SelectMany(c => c.GetParameters())
                .Where(p => string.Equals(p.Name, property.Name, StringComparison.Ordinal) && p.ParameterType == property.PropertyType)
                .SelectMany(p => p.GetCustomAttributes(inherit: false).OfType<Attribute>()));

    private static IEnumerable<Attribute> Attributes(Type type, PropertyInfo property) => AllAttributes(type, property);

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static HashSet<string> TopLevelUntrusted(Type type) =>
        [.. Properties(type).Where(p => Untrusted(type, p) is not null).Select(p => Camel(p.Name))];

    /// <summary>The JSON paths of the type's [UntrustedText] members, through nested records and collections (<c>lines[].description</c>).</summary>
    private static List<string> UntrustedPaths(Type type)
    {
        var paths = new List<string>();

        void Visit(Type t, string prefix, HashSet<Type> onPath)
        {
            if (!onPath.Add(t))
            {
                return;
            }

            foreach (var property in Properties(t))
            {
                var name = prefix + Camel(property.Name);
                if (Untrusted(t, property) is not null)
                {
                    paths.Add(name);
                    continue;
                }

                var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                var collection = underlying != typeof(string) && typeof(IEnumerable).IsAssignableFrom(underlying);
                foreach (var inner in Walkable(property.PropertyType))
                {
                    Visit(inner, name + (collection ? "[]." : "."), onPath);
                }
            }

            onPath.Remove(t);
        }

        Visit(type, "", []);
        return paths;
    }

    /// <summary>True when a field or prefill source (<c>lines</c>, <c>lines[].description</c>) reaches the untrusted path.</summary>
    private static bool Reaches(string source, string path)
    {
        var normal = source.Replace("[]", "", StringComparison.Ordinal);
        var target = path.Replace("[]", "", StringComparison.Ordinal);
        return normal == target || target.StartsWith(normal + ".", StringComparison.Ordinal);
    }

    private static Type Find(string name)
    {
        var assemblies = new[]
        {
            typeof(ModuleCatalog).Assembly, typeof(TypedError).Assembly, typeof(BankModule).Assembly, typeof(DocumentsModule).Assembly,
            typeof(EInvoicingModule).Assembly, typeof(global::NewDay.Contracts.ContractSet).Assembly,
        };
        var found = assemblies.SelectMany(a => a.GetTypes()).Where(t => t.Name == name).ToArray();
        Assert.True(found.Length == 1, $"Expected exactly one type named {name} in the kernel, contracts, banking, documents and e-invoicing assemblies; found {found.Length}.");
        return found[0];
    }

    private static (Type Type, PropertyInfo Property) Member(string type, string member)
    {
        var owner = Find(type);
        var property = owner.GetProperty(member, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new Xunit.Sdk.XunitException($"{owner.FullName} has no public member {member}.");
        return (owner, property);
    }

    /// <summary>Calls <paramref name="visit"/> for every public instance property reachable from <paramref name="type"/>.</summary>
    private static void Walk(Type type, string path, HashSet<Type> onPath, Action<Type, PropertyInfo, string> visit)
    {
        if (!onPath.Add(type))
        {
            return;
        }

        foreach (var property in Properties(type))
        {
            var here = $"{path}.{property.Name}";
            visit(type, property, here);
            foreach (var inner in Walkable(property.PropertyType))
            {
                Walk(inner, here, onPath, visit);
            }
        }

        onPath.Remove(type);
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract" && p.DeclaringType != typeof(Command) && p.DeclaringType != typeof(Event));

    /// <summary>The product types inside a member type: unwraps nullables, Optional, arrays, lists and dictionary values.</summary>
    private static IEnumerable<Type> Walkable(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string) || underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(decimal) || underlying == typeof(Guid)
            || underlying == typeof(DateOnly) || underlying == typeof(DateTimeOffset) || underlying == typeof(DateTime) || underlying == typeof(TimeSpan))
        {
            yield break;
        }

        if (underlying.IsArray)
        {
            foreach (var inner in Walkable(underlying.GetElementType()!))
            {
                yield return inner;
            }

            yield break;
        }

        if (underlying.IsGenericType && (typeof(IEnumerable).IsAssignableFrom(underlying) || underlying.Name.StartsWith("Optional", StringComparison.Ordinal)))
        {
            foreach (var inner in underlying.GetGenericArguments().SelectMany(Walkable))
            {
                yield return inner;
            }

            yield break;
        }

        if (underlying.Namespace?.StartsWith("NewDay.", StringComparison.Ordinal) == true && !underlying.IsAbstract)
        {
            yield return underlying;
        }
    }
}
