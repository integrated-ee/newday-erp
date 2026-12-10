using System.Text.Json.Nodes;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay;

/// <summary>A realistic tenant set-up of 20 custom fields over four entities, shared by tests and the benchmark.</summary>
public static class Samples
{
    private static FieldOption Opt(string key, string et, string en) => new(key, new Labels(et, en));

    public static IReadOnlyList<AddField> TwentyFields { get; } =
    [
        // customer (8)
        new(Entities.Customer, "region", new("Piirkond", "Region"), FieldType.Option,
            Options: [Opt("north", "Põhi", "North"), Opt("south", "Lõuna", "South"), Opt("east", "Ida", "East"), Opt("west", "Lääs", "West")],
            Placement: new("general", 10), Filterable: true),
        new(Entities.Customer, "credit_limit", new("Krediidilimiit", "Credit limit"), FieldType.Money,
            Constraints: new(Min: 0m, Max: 1_000_000m), Placement: new("finance", 10), Filterable: true),
        new(Entities.Customer, "payment_days", new("Maksetähtaeg (päeva)", "Payment terms (days)"), FieldType.Number,
            Constraints: new(Min: 0m, Max: 365m, Scale: 0), Default: 14, Placement: new("finance", 20)),
        new(Entities.Customer, "industry_code", new("Tegevusala kood", "Industry code"), FieldType.Text,
            Constraints: new(Required: true, MaxLength: 10, Pattern: "^[A-Z][0-9]{2,5}$"), Placement: new("general", 20)),
        new(Entities.Customer, "key_account", new("Võtmeklient", "Key account"), FieldType.YesNo,
            Default: false, Placement: new("general", 30)),
        new(Entities.Customer, "contract_end", new("Lepingu lõpp", "Contract end"), FieldType.Date,
            Placement: new("general", 40), Filterable: true),
        new(Entities.Customer, "parent_customer", new("Emaettevõte", "Parent company"), FieldType.Link,
            LinkTo: Entities.Customer, Placement: new("general", 50)),
        new(Entities.Customer, "notes", new("Märkused", "Notes"), FieldType.Text,
            Constraints: new(MaxLength: 500), Placement: new("other", 10)),
        // sales invoice (6)
        new(Entities.SalesInvoice, "project_code", new("Projekti kood", "Project code"), FieldType.Text,
            Constraints: new(MaxLength: 20), Placement: new("general", 10)),
        new(Entities.SalesInvoice, "delivery_date", new("Tarnekuupäev", "Delivery date"), FieldType.Date, Placement: new("general", 20)),
        new(Entities.SalesInvoice, "po_reference", new("Ostutellimuse viide", "PO reference"), FieldType.Text,
            Constraints: new(MaxLength: 35), Placement: new("general", 30)),
        new(Entities.SalesInvoice, "approved", new("Kinnitatud", "Approved"), FieldType.YesNo, Placement: new("general", 40)),
        new(Entities.SalesInvoice, "discount_reason", new("Allahindluse põhjus", "Discount reason"), FieldType.Option,
            Options: [Opt("volume", "Kogus", "Volume"), Opt("loyalty", "Lojaalsus", "Loyalty"), Opt("damage", "Kahjustus", "Damage")],
            Placement: new("general", 50)),
        new(Entities.SalesInvoice, "freight", new("Veokulu", "Freight"), FieldType.Money,
            Constraints: new(Min: 0m), Placement: new("finance", 10)),
        // sales invoice line (6)
        new(Entities.SalesInvoiceLine, "warranty_months", new("Garantii (kuud)", "Warranty (months)"), FieldType.Number,
            Constraints: new(Min: 0m, Max: 120m, Scale: 0), Placement: new("line", 10)),
        new(Entities.SalesInvoiceLine, "serial_no", new("Seerianumber", "Serial number"), FieldType.Text,
            Constraints: new(MaxLength: 30), Placement: new("line", 20)),
        new(Entities.SalesInvoiceLine, "batch_item", new("Partii artikkel", "Batch item"), FieldType.Link,
            LinkTo: Entities.Item, Placement: new("line", 30)),
        new(Entities.SalesInvoiceLine, "gift", new("Kingitus", "Gift"), FieldType.YesNo, Default: false, Placement: new("line", 40)),
        new(Entities.SalesInvoiceLine, "color", new("Värv", "Colour"), FieldType.Option,
            Options: [Opt("red", "Punane", "Red"), Opt("green", "Roheline", "Green"), Opt("blue", "Sinine", "Blue")],
            Placement: new("line", 50)),
        new(Entities.SalesInvoiceLine, "measured_weight", new("Mõõdetud kaal (kg)", "Measured weight (kg)"), FieldType.Number,
            Constraints: new(Min: 0m, Max: 100_000m, Scale: 3), Placement: new("line", 60)),
    ];

    /// <summary>Runs the add-field commands through the pure decider, one schema version each.</summary>
    public static IReadOnlyList<FieldDefinition> Definitions(IEnumerable<AddField>? commands = null)
    {
        var defs = new List<FieldDefinition>();
        long v = 0;
        foreach (var c in commands ?? TwentyFields)
        {
            var d = SchemaDecider.Decide(c, defs, ++v);
            if (!d.Accepted) throw new InvalidOperationException($"{c.Name}: {string.Join("; ", d.Errors)}");
            defs.Add(d.Definition!);
        }
        return defs;
    }

    public static TenantOverlay Overlay(string tenant = "acme")
    {
        var defs = Definitions();
        return new TenantOverlay(tenant, defs.Count, defs);
    }

    public static CreateCustomer Customer(int i) => new(
        $"C{i:00000}", $"Customer {i}", "EE100000000", "EUR",
        new JsonObject
        {
            ["region"] = (i % 4) switch { 0 => "north", 1 => "south", 2 => "east", _ => "west" },
            ["credit_limit"] = 5000.50m,
            ["industry_code"] = "G4711",
            ["contract_end"] = "2027-12-31",
        });

    /// <summary>A sales invoice with 3 lines; every line and the header carry custom values.</summary>
    public static PostSalesInvoice Invoice() => new(
        "C00001", new DateOnly(2026, 11, 5), "EUR",
        [
            new("ITEM-1", "Bike", 1m, 899.00m, new JsonObject { ["warranty_months"] = 24, ["serial_no"] = "SN-123", ["color"] = "red" }),
            new("ITEM-2", "Helmet", 2m, 49.90m, new JsonObject { ["color"] = "blue", ["measured_weight"] = 0.455m }),
            new("ITEM-3", "Lock", 1m, 25.00m, new JsonObject { ["gift"] = true, ["batch_item"] = "ITEM-3-B7" }),
        ],
        new JsonObject
        {
            ["project_code"] = "P-2026-11",
            ["delivery_date"] = "2026-11-10",
            ["approved"] = true,
            ["discount_reason"] = "loyalty",
            ["freight"] = 12.50m,
        });
}
