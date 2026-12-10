using System.Text.Json;
using System.Text.Json.Serialization;

namespace PluginSpike.Host;

/// <summary>The command a validator plugin receives: sales.post-invoice, about 2 KB as JSON.</summary>
public sealed record SalesInvoice(
    Guid CommandId,
    string Company,
    string CustomerId,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string PaymentTermsCode,
    Address BillTo,
    Address ShipTo,
    IReadOnlyList<SalesInvoiceLine> Lines,
    string? Notes);

public sealed record Address(string Name, string Street, string City, string PostCode, string Country, string? VatNo);

public sealed record SalesInvoiceLine(
    int LineNo,
    string ItemId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountPct,
    decimal Amount,
    string VatCode,
    decimal VatRate,
    IReadOnlyDictionary<string, string> Dimensions);

/// <summary>A party as the host's read model returns it to plugins through <c>read_party</c>.</summary>
public sealed record Party(string Id, string Name, bool Blocked, string Currency, decimal CreditLimit, decimal Balance, long Version);

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

public static class SampleData
{
    public static readonly Party Customer = new("C-1001", "Põhja Puit OÜ", false, "EUR", 20_000m, 1_450m, 7);
    public static readonly Party BlockedCustomer = new("C-2002", "Lõuna Laud AS", true, "EUR", 5_000m, 0m, 3);

    public static InMemoryPartyDirectory Parties() => new([Customer, BlockedCustomer]);

    /// <summary>A valid invoice: 5 lines with dimensions, addresses and notes, about 2 KB of JSON.</summary>
    public static SalesInvoice Invoice(string customerId = "C-1001") => new(
        CommandId: Guid.Parse("6c1f3b5e-0d7a-4b8e-9a51-2f4b9d1e7c30"),
        Company: "ND01",
        CustomerId: customerId,
        InvoiceDate: new DateOnly(2026, 11, 5),
        DueDate: new DateOnly(2026, 12, 5),
        Currency: "EUR",
        PaymentTermsCode: "NET30",
        BillTo: new Address("Põhja Puit OÜ", "Tööstuse 12", "Tallinn", "10416", "EE", "EE102345678"),
        ShipTo: new Address("Põhja Puit OÜ ladu", "Kadaka tee 70", "Tallinn", "12618", "EE", null),
        Lines:
        [
            Line(1, "ITM-100", "Oak board 22x145, planed, kiln dried", 120m, 4.85m, 0m, "construction"),
            Line(2, "ITM-210", "Birch plywood 18 mm, 1220x2440, grade B/BB", 40m, 38.90m, 5m, "construction"),
            Line(3, "ITM-305", "Wood screws 5x70, zinc plated, box of 200", 25m, 12.40m, 0m, "fixings"),
            Line(4, "SRV-010", "Delivery Tallinn, crane truck, flat rate", 1m, 145.00m, 0m, "logistics"),
            Line(5, "ITM-412", "Exterior wood oil, natural, 2.5 l can", 18m, 31.75m, 10m, "finishing"),
            Line(6, "ITM-518", "Pine batten 45x45, pressure treated, 4.2 m", 60m, 6.15m, 2.5m, "construction"),
        ],
        Notes: "Deliver to gate 3 between 08:00 and 16:00. Call the site manager 30 minutes before arrival.");

    public static SalesInvoiceLine Line(int no, string item, string description, decimal qty, decimal price, decimal discountPct, string project) =>
        new(no, item, description, qty, price, discountPct,
            Amount: Math.Round(qty * price * (1 - (discountPct / 100m)), 2, MidpointRounding.AwayFromZero),
            VatCode: "S24", VatRate: 24m,
            Dimensions: new Dictionary<string, string> { ["department"] = "SALES-TLN", ["project"] = project });

    public static string ToJson(SalesInvoice invoice) => JsonSerializer.Serialize(invoice, Json.Options);
}
