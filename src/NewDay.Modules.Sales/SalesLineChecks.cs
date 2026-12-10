using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// The checks and calculation of one line of <c>sales.post-invoice</c>: its sales account from the posting setup
/// (<see cref="PostingSetup.SalesAccount"/>), its amount at the currency's precision, its tax category (the line's own,
/// else its product group's default for the customer, spec vat-from-item), its tax and its dimensions. Kept in one place
/// so that a document that becomes an invoice (a CRM quote, crm spec R28a–R28d, #230) refuses exactly what the invoice
/// would, with the same codes on the same fields. Pure and read-only: it reads setup through the context and writes
/// nothing.
/// </summary>
public static class SalesLineChecks
{
    /// <summary>
    /// Checks and calculates line <paramref name="index"/>. A line whose tax category cannot be resolved reports only
    /// that error (nothing else on the line can be judged without it); otherwise the sales account, tax and dimension
    /// errors together, each on the line's own field (<c>lines[i].productGroup</c>, <c>lines[i].taxCategory</c>,
    /// <c>lines[i].dimensions…</c>).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="customer">The customer the document is to: its posting group and its tax view.</param>
    /// <param name="line">The line; its own fields (quantity, price, description) are already checked.</param>
    /// <param name="index">The line's index in the document, for the error fields.</param>
    /// <param name="currency">The document currency: the amount is rounded half away from zero to its decimals.</param>
    /// <param name="facts">The tax point facts of the document.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="rateDate">The date whose tax rate applies when it is not the tax date (a standalone credit memo's original invoice date); null uses the tax date.</param>
    /// <param name="creditMemo">True for a line of a credit memo (the reporting-date slot keeps its own date, spec slice-3/tax-returns K29, K32).</param>
    public static SalesLineCheck Check(
        CompanyId company, CustomerState customer, SalesLine line, int index, Currency currency, TaxPointFacts facts, IReadContext reads, DateOnly? rateDate = null, bool creditMemo = false)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(reads);
        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");
        var sales = PostingSetup.SalesAccount(company, customer.PostingGroup, line.ProductGroup, at + ".productGroup", reads);
        var amount = decimal.Round(line.Quantity * line.UnitPrice, currency.Decimals, MidpointRounding.AwayFromZero);

        // The line's own category, else its product group's default switched by the customer's VAT treatment (spec vat-from-item).
        var category = TaxCategoryDefaults.Resolve(
            company, line.TaxCategory, line.ProductGroup, customer.TaxParty(), TaxDirection.Sales, at + ".taxCategory", at + ".productGroup", reads);
        if (category.Error is { } categoryError)
        {
            return new SalesLineCheck(amount, null, category, null, null, [categoryError]);
        }

        var tax = TaxEngine.Calculate(new TaxLineRequest(company, category.Category!, TaxDirection.Sales, amount, currency, facts, at + ".taxCategory", rateDate, creditMemo), reads);
        var dimensions = DimensionSets.Resolve(company, line.Dimensions ?? [], at + ".dimensions", reads);
        TypedError[] errors = [.. new[] { sales.Error }.OfType<TypedError>(), .. tax.Errors, .. dimensions.Errors];
        return new SalesLineCheck(amount, sales.Account, category, tax.Calculation, dimensions, errors);
    }
}

/// <summary>One sales line checked and calculated by <see cref="SalesLineChecks.Check"/>.</summary>
/// <param name="Amount">Quantity times unit price at the currency's precision.</param>
/// <param name="SalesAccount">The revenue account from the posting setup; null when it has an error.</param>
/// <param name="Category">How the line's tax category was resolved.</param>
/// <param name="Calculation">The line's tax; null when the category or the tax has an error.</param>
/// <param name="Dimensions">The resolved dimensions; null when the category has an error.</param>
/// <param name="Errors">Every error of the line; empty when it can be posted.</param>
public sealed record SalesLineCheck(
    decimal Amount,
    string? SalesAccount,
    TaxCategoryResolution Category,
    TaxCalculation? Calculation,
    DimensionResolution? Dimensions,
    IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the line has no error.</summary>
    public bool Succeeded => Errors.Count == 0;
}
