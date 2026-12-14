using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// Sales accounts and settings (docs/specs/sales-assistant.md sections 1 and 2, decisions 2 and 17), and the restore
/// guard of the module's records (SA5, SA13). Pure.
/// </summary>
internal static class AccountHandlers
{
    /// <summary>The scope that sees and acts on every salesperson's follow-ups (decision 4).</summary>
    public const string ManageScope = "crm.manage";

    /// <summary>The company's settings, or the built-in defaults while it has none.</summary>
    public static FollowUpSettings SettingsOf(IReadContext reads) =>
        reads.Get<FollowUpSettings>(SalesAssistantStreams.Settings(reads.Context.Company)) ?? FollowUpDefaults.Settings;

    /// <summary>True when <paramref name="person"/> is an active member of the context's company (slot <c>company.member</c>).</summary>
    public static bool IsMember(string person, IReadContext reads) =>
        !string.IsNullOrWhiteSpace(person)
        && reads.Provide(KernelSlots.CompanyMember, new CompanyMemberRequest(reads.Context.Company, person)) is { Status: MembershipStatus.Active };

    /// <summary>The refusal for an owner who is not a member.</summary>
    public static TypedError OwnerNotMember(string code, string field) => new(
        code,
        "The salesperson is not a member of this company.",
        field,
        "owner-is-member",
        new SuggestedCommand("sales-account.set", "Choose a person who is a member of the company."));

    /// <summary><c>sales-account.set</c> (SA1–SA4): null keeps a value, <c>clearOwner</c> removes the owner; nothing changed saves nothing.</summary>
    public static Decision Set(SetSalesAccount c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (reads.Get<CustomerState>(SalesStreams.Customer(company, c.CustomerId)) is null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CustomerNotFound,
                $"Customer {c.CustomerId:D} does not exist.",
                "customerId",
                "customer-exists",
                new SuggestedCommand("customer.create", "Create the customer first.")));
        }

        if (!c.ClearOwner && c.OwnerId is { } owner && !IsMember(owner, reads))
        {
            return Decision.Refuse(OwnerNotMember(FollowUpErrors.AccountOwnerNotMember, "ownerId"));
        }

        var stream = SalesAssistantStreams.Account(company, c.CustomerId);
        var current = reads.Get<SalesAccountState>(stream);
        var next = new SalesAccountState(c.ClearOwner ? null : c.OwnerId ?? current?.OwnerId, c.Key ?? current?.Key ?? false);
        return current == next ? Decision.None : Decision.Save(stream, next);
    }

    /// <summary><c>follow-up.set-settings</c> (SA8–SA11): the whole settings, checked; the settings in effect again save nothing.</summary>
    public static Decision SetSettings(SetFollowUpSettings c, IReadContext reads)
    {
        var errors = SettingsRules.Check(c.Settings);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = SalesAssistantStreams.Settings(reads.Context.Company);
        var current = reads.Get<FollowUpSettings>(stream);
        return current is not null && KernelJson.Canonical(current) == KernelJson.Canonical(c.Settings) ? Decision.None : Decision.Save(stream, c.Settings);
    }

    /// <summary>The refusal of <see cref="SetFollowUpSettings"/> for an agent or a plugin (SA9).</summary>
    public static TypedError PersonOnly() => new(
        FollowUpErrors.PersonOnly,
        "Only a signed-in person saves the sales assistant settings; an agent may simulate them.",
        rule: "person-required");

    /// <summary>
    /// <c>record.restore-version</c> on the module's records (SA5, SA13): a sales account is checked like a set (its owner
    /// must still be a member); the settings, last-run, key, feedback and open-set records are never restored.
    /// </summary>
    internal sealed class RestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        private static readonly HashSet<string> Bookkeeping = new(StringComparer.Ordinal)
        {
            SalesAssistantStreams.SettingsCategory,
            SalesAssistantStreams.RunCategory,
            SalesAssistantStreams.KeyCategory,
            SalesAssistantStreams.FeedbackCategory,
            SalesAssistantStreams.OpenCategory,
        };

        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            var slash = command.Record?.IndexOf('/', StringComparison.Ordinal) ?? -1;
            if (slash <= 0)
            {
                return [];
            }

            var record = StreamId.Parse(command.Record!);
            if (Bookkeeping.Contains(record.Category))
            {
                return
                [
                    new TypedError(
                        FollowUpErrors.RestoreNotAllowed,
                        "This sales assistant record is not set back to an earlier version.",
                        "record",
                        "bookkeeping-not-restored",
                        new SuggestedCommand("follow-up.set-settings", "Save the settings again, or act on the follow-ups with their own commands.")),
                ];
            }

            if (record.Category == SalesAssistantStreams.AccountCategory
                && reads.GetVersion<SalesAccountState>(record, command.Version) is { OwnerId: { } owner }
                && !IsMember(owner, reads))
            {
                return [OwnerNotMember(FollowUpErrors.AccountOwnerNotMember, "ownerId")];
            }

            return [];
        }
    }
}
