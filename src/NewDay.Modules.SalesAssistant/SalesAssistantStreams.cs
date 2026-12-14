using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The records and streams of the sales assistant (docs/specs/sales-assistant.md "Records and streams") and the key and
/// follow-up ids ("Key").
/// </summary>
public static class SalesAssistantStreams
{
    /// <summary>The sales account records: <c>sales-assistant.account/{company:D}:{customer:D}</c>.</summary>
    public const string AccountCategory = "sales-assistant.account";

    /// <summary>The settings record: <c>sales-assistant.settings/{company:D}</c>.</summary>
    public const string SettingsCategory = "sales-assistant.settings";

    /// <summary>The last-run record: <c>sales-assistant.run/{company:D}</c>.</summary>
    public const string RunCategory = "sales-assistant.run";

    /// <summary>The follow-up streams: <c>sales-assistant.follow-up/{company}:{id}</c>.</summary>
    public const string FollowUpCategory = "sales-assistant.follow-up";

    /// <summary>The key records: <c>sales-assistant.key/{company}:{keyId}</c>.</summary>
    public const string KeyCategory = "sales-assistant.key";

    /// <summary>The feedback records: <c>sales-assistant.feedback/{company}:{targetId}:{kind}</c>.</summary>
    public const string FeedbackCategory = "sales-assistant.feedback";

    /// <summary>The 16 open-set records of a company: <c>sales-assistant.open/{company}:{bucket}</c>.</summary>
    public const string OpenCategory = "sales-assistant.open";

    /// <summary>The hex digits that name the open-set buckets.</summary>
    public const string Buckets = "0123456789abcdef";

    /// <summary>A customer's sales account record.</summary>
    public static StreamId Account(CompanyId company, Guid customerId) => StreamId.For(AccountCategory, C(company) + ":" + customerId.ToString("D"));

    /// <summary>The company's settings record.</summary>
    public static StreamId Settings(CompanyId company) => StreamId.For(SettingsCategory, C(company));

    /// <summary>The company's last-run record.</summary>
    public static StreamId Run(CompanyId company) => StreamId.For(RunCategory, C(company));

    /// <summary>A follow-up's stream.</summary>
    public static StreamId FollowUp(CompanyId company, Guid followUpId) => StreamId.For(FollowUpCategory, C(company) + ":" + followUpId.ToString("D"));

    /// <summary>A key's record.</summary>
    public static StreamId Key(CompanyId company, Guid keyId) => StreamId.For(KeyCategory, C(company) + ":" + keyId.ToString("D"));

    /// <summary>The feedback record of a target and kind.</summary>
    public static StreamId Feedback(CompanyId company, Guid targetId, FollowUpKind kind) =>
        StreamId.For(FeedbackCategory, C(company) + ":" + targetId.ToString("D") + ":" + Name(kind));

    /// <summary>The open-set record of the key's bucket.</summary>
    public static StreamId Open(CompanyId company, Guid keyId) => OpenBucket(company, Bucket(keyId));

    /// <summary>An open-set record by bucket.</summary>
    public static StreamId OpenBucket(CompanyId company, char bucket) => StreamId.For(OpenCategory, C(company) + ":" + bucket);

    /// <summary>A key's bucket: the first hex digit of its <c>D</c> form.</summary>
    public static char Bucket(Guid keyId) => keyId.ToString("D")[0];

    /// <summary>
    /// <c>keyId = DerivedIds.For(tenant, "follow-up-key", company, target kind, target id, kind, subject)</c>, the kind
    /// and target kind as their contract names and <c>""</c> for no subject.
    /// </summary>
    public static Guid KeyId(TenantId tenant, CompanyId company, FollowUpTarget target, FollowUpKind kind, Guid? subjectId, string? subjectKey)
    {
        ArgumentNullException.ThrowIfNull(target);
        var subject = subjectId?.ToString("D") ?? subjectKey ?? "";
        return DerivedIds.For(tenant, "follow-up-key", C(company), Name(target.Kind), target.Id.ToString("D"), Name(kind), subject);
    }

    /// <summary>A follow-up's id: <c>DerivedIds.For(tenant, "follow-up", company, keyId, episode)</c>.</summary>
    public static Guid FollowUpId(TenantId tenant, CompanyId company, Guid keyId, int episode) =>
        DerivedIds.For(tenant, "follow-up", C(company), keyId.ToString("D"), episode.ToString(CultureInfo.InvariantCulture));

    /// <summary>The contract name of an enum value (kebab case, as its JSON), e.g. <c>quote-follow-up</c>.</summary>
    public static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => KernelJson.Serialize(value).Trim('"');

    /// <summary>The company part of a key: the company id in <c>D</c> form.</summary>
    public static string C(CompanyId company) => company.Value.ToString("D");
}
