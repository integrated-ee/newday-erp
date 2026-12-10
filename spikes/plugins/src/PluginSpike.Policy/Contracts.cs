using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PluginSpike.Policy;

// The commands a policy sees, as C# records. Their JSON Schemas are generated from these records
// (design rule 5: one contract), and both condition languages are checked against those schemas.

public enum ActorKind
{
    User,
    Agent,
    Scheduler,
}

/// <summary>Where an actor sits on the autonomy ladder (design doc, UI and UX).</summary>
public enum Autonomy
{
    SuggestOnly,
    ApprovalRequired,
    AutoRunWithNotice,
    AutoRunSilent,
}

public enum InputSource
{
    Ui,
    Api,
    Document,
}

public sealed record Actor(ActorKind Kind, string Id, Autonomy Autonomy);

/// <summary>Which input a command came from; policies can match on it (consequence classes).</summary>
public sealed record Provenance(InputSource Source, string? DocumentId);

/// <summary>purchase.post-invoice. <c>MaxPriceVariancePct</c> is the largest line deviation from the order price.</summary>
public sealed record PostPurchaseInvoice(
    string VendorId,
    string VendorInvoiceNo,
    DateOnly InvoiceDate,
    string Currency,
    decimal Amount,
    decimal MaxPriceVariancePct);

/// <summary>purchase.create-rfq.</summary>
public sealed record CreateRfq(string ItemId, decimal Quantity, decimal EstimatedAmount, string Currency);

/// <summary>vendor.change-bank-account: a consequence class that never auto-runs from a document.</summary>
public sealed record ChangeVendorBankAccount(string VendorId, string Iban, string? Bic);

/// <summary>What the policy engine evaluates: the command plus who sent it and where it came from.</summary>
public sealed record CommandEnvelope<TPayload>(
    string CommandType,
    string Company,
    Actor Actor,
    Provenance Provenance,
    TPayload Payload);

public static class CommandTypes
{
    public const string PostPurchaseInvoice = "purchase.post-invoice";
    public const string CreateRfq = "purchase.create-rfq";
    public const string ChangeVendorBankAccount = "vendor.change-bank-account";

    /// <summary>The payload record behind each command type.</summary>
    public static readonly IReadOnlyDictionary<string, Type> Envelopes = new Dictionary<string, Type>
    {
        [PostPurchaseInvoice] = typeof(CommandEnvelope<PostPurchaseInvoice>),
        [CreateRfq] = typeof(CommandEnvelope<CreateRfq>),
        [ChangeVendorBankAccount] = typeof(CommandEnvelope<ChangeVendorBankAccount>),
    };
}

public static class ContractJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            // Web defaults read numbers from strings, which turns every number into "string|number" in the schema.
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        o.MakeReadOnly();
        return o;
    }
}
