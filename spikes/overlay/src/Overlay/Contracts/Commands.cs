using System.Text.Json.Nodes;

namespace Overlay.Contracts;

/// <summary>Marks a record as a command and gives it its stable name and description.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CommandAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;
    public string Description { get; } = description;
}

/// <summary>
/// Marks the property that carries an entity's tenant-defined custom fields. The static schema
/// has an empty, closed object here; the tenant overlay fills it in at runtime.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CustomFieldsAttribute(string entity) : Attribute
{
    public string Entity { get; } = entity;
}

/// <summary>The entities that can carry custom fields in this spike.</summary>
public static class Entities
{
    public const string Customer = "customer";
    public const string Item = "item";
    public const string SalesInvoice = "sales-invoice";
    public const string SalesInvoiceLine = "sales-invoice-line";

    public static IReadOnlyList<string> All { get; } = [Customer, Item, SalesInvoice, SalesInvoiceLine];

    /// <summary>The table that stores the entity's <c>custom</c> column, if the spike persists it.</summary>
    public static string? TableOf(string entity) => entity switch
    {
        Customer => "customer",
        _ => null,
    };
}

[Command("customer.create", "Create a customer.")]
public sealed record CreateCustomer(
    string CustomerNo,
    string Name,
    string? VatNo,
    string Currency,
    [property: CustomFields(Entities.Customer)] JsonObject? Custom = null);

[Command("item.create", "Create an item.")]
public sealed record CreateItem(
    string ItemNo,
    string Description,
    string BaseUnit,
    decimal UnitPrice,
    [property: CustomFields(Entities.Item)] JsonObject? Custom = null);

[Command("sales.post-invoice", "Post a sales invoice for a customer.")]
public sealed record PostSalesInvoice(
    string CustomerNo,
    DateOnly PostingDate,
    string Currency,
    IReadOnlyList<SalesInvoiceLine> Lines,
    [property: CustomFields(Entities.SalesInvoice)] JsonObject? Custom = null);

public sealed record SalesInvoiceLine(
    string ItemNo,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    [property: CustomFields(Entities.SalesInvoiceLine)] JsonObject? Custom = null);

/// <summary>A refused command: stable code, the field (JSON path), the rule, and what to do next.</summary>
public sealed record CommandError(string Code, string Field, string Rule, string? SuggestedCommand = null);
